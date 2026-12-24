using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace AssetEditorMCP;

internal static class Bridge
{
    private static readonly SemaphoreSlim Queue = new(1, 1);
    // A stdio process owns only the tabs it creates. Never accept a session ID from tool arguments.
    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly string? ClientKey = Environment.GetEnvironmentVariable(ClientConfiguration.KeyVariable);

    private static readonly EventWaitHandle Lifetime = new(true, EventResetMode.ManualReset, Protocol.ClientMarker(SessionId));
    private static Instance? bound;

    // A refreshed set of tool methods routes through the original connection and session.
    internal static Func<JsonElement, bool, CancellationToken, Task<CallToolResult>>? Forward { get; set; }
    internal static Task<CallToolResult> Call(Request request, CancellationToken token) =>
        (Forward ?? Route)(JsonSerializer.SerializeToElement(request, Protocol.Json), request.IsBulk, token);

    internal static Func<JsonElement, bool, CancellationToken, Task<CallToolResult>> Router => Route;

    private static async Task<CallToolResult> Route(JsonElement request, bool bulk, CancellationToken token)
    {
        await Queue.WaitAsync(token);
        try
        {
            // Even a timeout may follow a completed write. Never fail over on the next request.
            bound ??= Instance.Resolve();
            return await Send(bound, request, bulk, token);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Failure(e.Message);
        }
        finally { Queue.Release(); }
    }

    private static CallToolResult Success(object result)
    {
        var data = JsonSerializer.SerializeToElement(result, Protocol.Json);
        return new() { StructuredContent = data, Content = [new TextContentBlock { Text = data.GetRawText() }] };
    }

    internal static async Task<CallToolResult> Manage(string action, string? instanceId, bool confirm, CancellationToken token)
    {
        if (action == "refresh")
            return Success(await ToolCatalog.Refresh(token));
        await Queue.WaitAsync(token);
        try
        {
            if (action == "list")
            {
                var all = Instance.Discover();
                return Success(new
                {
                    catalog = ToolCatalog.Describe(), boundId = bound?.Id, configuredPid = Instance.Pin,
                    target = Instance.Pin == null ? Instance.DefaultRole : "pinned",
                    alive = bound != null && all.Any(i => i.Id == bound.Id),
                    instances = all.Select(i => new { i.ProcessId, instanceId = i.Id, i.Role, sameInstallation = i.Local,
                        selected = i.Id == bound?.Id })
                });
            }
            if (action != "select") return Failure("Use list, select, refresh, locks, reserve or release.");
            if (Instance.Pin != null) return Failure("ASSETEDITOR_MCP_PID is pinned. Reconnect to change it.");
            var next = Instance.Discover().SingleOrDefault(i => i.Id == instanceId);
            if (next == null) return Failure("Missing or stale instanceId. Run ae_session list.");
            if (!confirm) return Success(new { applied = false, next.ProcessId, next.Role, instanceId = next.Id });
            // Only commit the switch after authenticating with the destination.
            var result = await Send(next, JsonSerializer.SerializeToElement(new Request("status"), Protocol.Json), false, token);
            if (result.IsError == true) return result;
            bound = next;
            return Success(new { applied = true, next.ProcessId, next.Role, instanceId = next.Id,
                refresh = "Call ae_status, ae_get_capabilities and ae_list_packs. Discard old pack and tab IDs." });
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Failure(e.Message);
        }
        finally { Queue.Release(); }
    }

    private static async Task<CallToolResult> Send(Instance target, JsonElement request, bool bulk, CancellationToken token)
    {
        try
        {
            target.Check();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(bulk ? TimeSpan.FromMinutes(16) : TimeSpan.FromSeconds(60));
            await using var pipe = new NamedPipeClientStream(".", target.Pipe, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(3000, timeout.Token);
            target.Check();
            var payload = JsonSerializer.Deserialize<JsonObject>(request)!;
            payload["sessionId"] = SessionId;
            if (ClientKey != null) payload["clientKey"] = ClientKey;
            await Protocol.SendAsync(pipe, payload, timeout.Token);
            var result = await Protocol.ReceiveAsync<Reply>(pipe, timeout.Token);
            if (result.Error != null && result.Data == null)
                return Failure(result.Error);
            if (result.Data is not { } data)
                return Failure("Missing AssetEditor response.");
            List<ContentBlock> content = [new TextContentBlock { Text = data.GetRawText() }];
            if (result.Png is { } png)
                content.Add(ImageContentBlock.FromBytes(png, "image/png"));
            return new CallToolResult
            {
                IsError = result.Error != null,
                Content = content,
                StructuredContent = data
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Failure("AssetEditor timed out. An operation already running may finish. Check state before retrying.");
        }
        catch (TimeoutException)
        {
            return Failure("Could not connect. Check AssetEditor, the plugin, selected PID and any open dialogs.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Failure(e.Message + " Check AssetEditor state before retrying.");
        }
        finally { GC.KeepAlive(Lifetime); }
    }

    private static CallToolResult Failure(string message) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = message }] };
}
