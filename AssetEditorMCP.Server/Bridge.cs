using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace AssetEditorMCP;

internal static class Bridge
{
    private static readonly SemaphoreSlim Queue = new(1, 1);
    // A stdio process owns only the tabs it creates. Never accept a session ID from tool arguments.
    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly string? ClientKey = Environment.GetEnvironmentVariable(ClientConfiguration.KeyVariable);

    private static string Endpoint()
    {
        var prefix = Protocol.Prefix;
        var target = Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_PID");
        if (!string.IsNullOrEmpty(target))
        {
            if (!int.TryParse(target, out var id) || id <= 0)
                throw new InvalidDataException("ASSETEDITOR_MCP_PID must be a positive process ID.");
            return prefix + id;
        }

        var names = Directory.EnumerateFiles(@"\\.\pipe\")
            .Select(Path.GetFileName)
            .Where(name => name!.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(name[prefix.Length..], out _))
            .ToArray();
        return names.Length switch
        {
            0 => throw new IOException("Start AssetEditor with AssetEditorMCP enabled under this Windows account."),
            1 => names[0]!,
            _ => throw new IOException("Multiple instances. Set ASSETEDITOR_MCP_PID on the MCP server to one of: " +
                string.Join(", ", names.Select(n => n![prefix.Length..])))
        };
    }

    internal static async Task<CallToolResult> Call(Request request, CancellationToken token)
    {
        await Queue.WaitAsync(token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(request.IsBulk ? TimeSpan.FromMinutes(16) : TimeSpan.FromSeconds(60));
            await using var pipe = new NamedPipeClientStream(".", Endpoint(), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(3000, timeout.Token);
            await Protocol.SendAsync(pipe, request with { SessionId = SessionId, ClientKey = ClientKey }, timeout.Token);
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
        finally
        {
            Queue.Release();
        }
    }

    private static CallToolResult Failure(string message) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = message }] };
}
