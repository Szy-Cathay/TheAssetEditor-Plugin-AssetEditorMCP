using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Plugins;
using Shared.CoreLog;

[assembly: AssetEditorPlugin(typeof(AssetEditorMCP.Plugin))]

namespace AssetEditorMCP;

public sealed class Plugin : AssetEditorPlugin
{
    public override PluginInfo Info => new("asset-editor-mcp", "AssetEditorMCP");

    public override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<EditorTools>();
        services.AddSingleton<CallHistory>();
        services.AddSingleton<Listener>();
    }

    public override void Register(IPluginRegistrar registrar)
    {
        registrar.AddSettings<McpSettings, McpSettingsView>();
        registrar.AddStartupTask<StartMcp>();
    }
}

internal sealed class StartMcp(Listener listener) : IStartupTask
{
    public void Run() => listener.Start(Dispatcher.CurrentDispatcher);
}

internal sealed class Listener(EditorTools tools) : IDisposable
{
    internal const int Slots = 4;
    private readonly CancellationTokenSource shutdown = new();
    private readonly SemaphoreSlim editor = new(1, 1);
    private Task? loop;
    private EventWaitHandle? roleMarker;
    internal static readonly string Role = Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_ROLE") switch
    {
        "work" => "work",
        null or "" when Protocol.StandardPlugin(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASSETEDITOR_PLUGIN_PATHS")) => "work",
        _ => "test"
    };

    internal void Start(Dispatcher dispatcher)
    {
        if (loop != null)
            return;
        var pipes = new List<NamedPipeServerStream>(Slots);
        var endpoint = Protocol.Prefix + Environment.ProcessId;
        try
        {
            for (int i = 0; i < Slots; ++i)
                pipes.Add(new NamedPipeServerStream(endpoint, PipeDirection.InOut,
                    Slots, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly));
        }
        catch
        {
            foreach (var pipe in pipes)
                pipe.Dispose();
            throw;
        }
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        roleMarker = new(true, EventResetMode.ManualReset,
            Protocol.RoleMarker(process.Id, process.StartTime.ToUniversalTime().Ticks, Role));
        var token = shutdown.Token;
        loop = Task.WhenAll(pipes.Select(pipe => Task.Run(() => ListenAsync(pipe, dispatcher, token))));
    }

    private async Task<Reply> DispatchAsync(Request request, Dispatcher dispatcher, CancellationToken token)
    {
        // A modal host dialog can pump nested dispatcher work. Keep the entire editor call
        // (including enumeration of deferred results) isolated until its snapshot is complete.
        await editor.WaitAsync(token);
        try
        {
            return await dispatcher.InvokeAsync(async () =>
            {
                token.ThrowIfCancellationRequested();
                var result = await tools.ExecuteAsync(request, token);
                return result is Reply reply ? reply : new Reply(JsonSerializer.SerializeToElement(result, Protocol.Json));
            }, DispatcherPriority.Background, token).Task.Unwrap();
        }
        finally
        {
            editor.Release();
        }
    }

    private async Task ListenAsync(NamedPipeServerStream pipe, Dispatcher dispatcher, CancellationToken token)
    {
        using (pipe)
        {
            while (!token.IsCancellationRequested)
            {
                var connected = false;
                try
                {
                    await pipe.WaitForConnectionAsync(token);
                    connected = true;
                    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
                    lifetime.CancelAfter(TimeSpan.FromSeconds(5));
                    var request = await Protocol.ReceiveAsync<Request>(pipe, lifetime.Token);
                    lifetime.CancelAfter(request.IsBulk ? TimeSpan.FromMinutes(15) : TimeSpan.FromSeconds(55));
                    // Cancel queued dispatcher work on disconnect. Never interrupt a save in progress.
                    var closed = WatchDisconnectAsync(pipe, lifetime);
                    try
                    {
                        Reply response;
                        try
                        {
                            response = await DispatchAsync(request, dispatcher, lifetime.Token);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // The exception, request and asset arguments can all contain private data.
                            Logging.Create<Listener>().Warning("AssetEditorMCP tool {Tool} failed ({Error})",
                                EditorTools.PublicName(request.Tool), ex.GetType().Name);
                            response = new(Error: ex.Message);
                        }
                        try
                        {
                            await Protocol.SendAsync(pipe, response, lifetime.Token);
                        }
                        catch (InvalidDataException ex)
                        {
                            await Protocol.SendAsync(pipe, new Reply(Error: ex.Message), lifetime.Token);
                        }
                        // Wait until Windows has delivered the reply before disconnecting.
                        await closed;
                    }
                    finally
                    {
                        lifetime.Cancel();
                        await closed;
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    // Parse errors can quote arbitrary client input, including a key.
                    Logging.Create<Listener>().Warning("AssetEditorMCP connection failed ({Error})", ex.GetType().Name);
                }
                finally
                {
                    if (connected)
                    {
                        try { pipe.Disconnect(); }
                        catch (IOException) when (!pipe.IsConnected) { }
                    }
                }
            }
        }
    }

    private static async Task WatchDisconnectAsync(Stream pipe, CancellationTokenSource lifetime)
    {
        try { await pipe.ReadExactlyAsync(new byte[1], lifetime.Token); }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
        finally { lifetime.Cancel(); }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        roleMarker?.Dispose();
        void Release()
        {
            shutdown.Dispose();
            editor.Dispose();
        }
        if (loop == null)
            Release();
        else
            _ = loop.ContinueWith(_ => Release(), TaskScheduler.Default);
    }
}
