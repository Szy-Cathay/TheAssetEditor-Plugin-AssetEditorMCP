using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetEditorMCP;

// Publish a complete snapshot, never a partially rebuilt list. In-flight handlers keep their snapshot.
internal static class ToolCatalog
{
    private sealed record Snapshot(Dictionary<string, McpServerTool> Tools, string Version,
        Guid Build, AssemblyLoadContext? Context);
    private static readonly Assembly Original = typeof(Tools).Assembly;
    private static readonly string PathOnDisk = Original.Location;
    private static readonly SemaphoreSlim Updating = new(1, 1);
    private static volatile Snapshot current = Build(Original, null);
    private static McpServer? server;
    private static string? lastError;
    private static (DateTime Time, long Size) seen = FileStamp();

    private static Snapshot Build(Assembly source, AssemblyLoadContext? context)
    {
        var type = source.GetType(typeof(Tools).FullName!, true)!;
        if (context != null)
        {
            // Session operations, routing, client credentials and lifetime remain in the original server.
            var bridge = source.GetType(typeof(Bridge).FullName!, true)!;
            var forward = bridge.GetProperty(nameof(Bridge.Forward), BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidDataException("Updated bridge requires a client reconnect.");
            forward.SetValue(null, Bridge.Router);
        }
        var tools = new Dictionary<string, McpServerTool>(StringComparer.Ordinal);
        foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (!m.IsDefined(typeof(McpServerToolAttribute))) continue;
            var method = m.Name == nameof(Tools.Session) ? typeof(Tools).GetMethod(nameof(Tools.Session))! : m;
            var tool = McpServerTool.Create(method, target: null);
            tools.Add(tool.ProtocolTool.Name, tool);
        }
        foreach (var name in new[] { "ae_session", "ae_status", "ae_get_capabilities" })
            if (!tools.ContainsKey(name)) throw new InvalidDataException("Incompatible catalog. Reconnect.");
        return new(tools, source.GetName().Version!.ToString(3), source.ManifestModule.ModuleVersionId, context);
    }

    internal static ValueTask<ListToolsResult> List(RequestContext<ListToolsRequestParams> _, CancellationToken token) =>
        ValueTask.FromResult(new ListToolsResult { Tools = current.Tools.Values.Select(t => t.ProtocolTool).ToArray() });

    internal static ValueTask<CallToolResult> Invoke(RequestContext<CallToolRequestParams> request, CancellationToken token)
    {
        if (request.Params?.Name is not { } name || !current.Tools.TryGetValue(name, out var tool))
            return ValueTask.FromResult(new CallToolResult { IsError = true,
                Content = [new TextContentBlock { Text = "Unknown AE tool. Refresh tools/list." }] });
        request.MatchedPrimitive = tool;
        return tool.InvokeAsync(request, token);
    }

    private static (DateTime, long) FileStamp()
    {
        var f = new FileInfo(PathOnDisk);
        return f.Exists ? (f.LastWriteTimeUtc, f.Length) : default;
    }

    private static Snapshot ReadUpdate()
    {
        var location = new FileInfo(PathOnDisk);
        if (location.LinkTarget != null) throw new IOException("Linked server file. Reconnect.");
        var image = File.ReadAllBytes(PathOnDisk);
        using var reader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image));
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);
        if (metadata.GetGuid(metadata.GetModuleDefinition().Mvid) == current.Build) return current;
        var definition = metadata.GetAssemblyDefinition();
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "plugin.json")));
        var root = manifest.RootElement;
        if (metadata.GetString(definition.Name) != Original.GetName().Name ||
            root.GetProperty("id").GetString() != "asset-editor-mcp" ||
            definition.Version.ToString(3) != root.GetProperty("version").GetString())
            throw new InvalidDataException("Wait for installation to complete, then refresh.");
        var context = new AssemblyLoadContext("AE MCP tools", isCollectible: true);
        try
        {
            return Build(context.LoadFromStream(new MemoryStream(image)), context);
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    internal static async Task<object> Refresh(CancellationToken token, bool manual = true)
    {
        await Updating.WaitAsync(token);
        try
        {
            var stamp = FileStamp();
            var previous = current;
            var next = ReadUpdate();
            var changed = next != previous;
            if (changed)
            {
                current = next;
                previous.Context?.Unload();
            }
            seen = stamp;
            lastError = null;
            if ((changed || manual) && server?.ClientInfo != null)
                await server.SendNotificationAsync(NotificationMethods.ToolListChangedNotification, token);
            return new { changed, catalogVersion = next.Version, toolCount = next.Tools.Count,
                notification = "notifications/tools/list_changed", hint = "If the client keeps its previous list, reconnect it." };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            lastError = e.GetType().Name + ": incompatible or incomplete install. Retry refresh or reconnect.";
            return new { changed = false, error = lastError, catalogVersion = current.Version, toolCount = current.Tools.Count };
        }
        finally { Updating.Release(); }
    }

    internal static object Describe() => new { version = current.Version, count = current.Tools.Count, lastError };

    internal static async Task Watch(McpServer host, CancellationToken token)
    {
        server = host;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    if (FileStamp() != seen && host.ClientInfo != null) await Refresh(token, manual: false);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
