using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Threading;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [Test]
    public void IdleTransportPeerDoesNotBlockIndependentStdioClient()
    {
        using var account = WindowsIdentity.GetCurrent();
        using var idle = new NamedPipeClientStream(".", $"AssetEditorMCP.v1.{account.User!.Value}.{Environment.ProcessId}");
        idle.Connect(3000);
        var status = client.Call("ae_status");
        Assert.That(status.GetProperty("processId").GetInt32(), Is.EqualTo(Environment.ProcessId));
        var transport = client.Call("ae_get_capabilities").GetProperty("transport");
        Assert.That(transport.GetProperty("connectionSlots").GetInt32(), Is.EqualTo(4));
        Assert.That(transport.GetProperty("serializedEditorCalls").GetBoolean(), Is.True);
        Assert.That(transport.GetProperty("maxFrameBytes").GetInt32(), Is.EqualTo(2 * 1024 * 1024));
    }

    [Test]
    public async Task DisconnectedQueuedWriterNeverChangesThePack()
    {
        var packId = NewPack();
        const string path = "queued/test.txt";
        var hash = client.Call("ae_write_text", new { packId, path, text = "original" }).GetProperty("sha256").GetString();
        using var account = WindowsIdentity.GetCurrent();
        using var release = new ManualResetEventSlim();
        var queued = new TaskCompletionSource<DispatcherOperation>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Posted(object? sender, DispatcherHookEventArgs args)
        {
            if (args.Operation.Priority == DispatcherPriority.Background)
                queued.TrySetResult(args.Operation);
        }
        // Stall only the isolated test dispatcher. Observe the operation before dropping its pipe.
        var blocker = ui.InvokeAsync(() => release.Wait(TimeSpan.FromSeconds(15)), DispatcherPriority.Send);
        ui.Hooks.OperationPosted += Posted;
        try
        {
            DispatcherOperation pending;
            using (var pipe = new NamedPipeClientStream(".", $"AssetEditorMCP.v1.{account.User!.Value}.{Environment.ProcessId}"))
            {
                pipe.Connect(3000);
                var payload = JsonSerializer.SerializeToUtf8Bytes(new { tool = "write", packId, path,
                    text = "cancelled", expectedSha256 = hash, sessionId = Guid.NewGuid() });
                pipe.Write(BitConverter.GetBytes(payload.Length));
                pipe.Write(payload);
                pipe.Flush();
                pending = await queued.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.That(pending.Status, Is.EqualTo(DispatcherOperationStatus.Pending));
            }
            Assert.That(SpinWait.SpinUntil(() => pending.Status == DispatcherOperationStatus.Aborted, 5000), Is.True);
        }
        finally
        {
            ui.Hooks.OperationPosted -= Posted;
            release.Set();
            await blocker.Task;
        }
        var read = client.Call("ae_read_text", new { packId, path });
        Assert.That(read.GetProperty("text").GetString(), Is.EqualTo("original"));
    }

    [Test]
    public async Task FourClientsKeepSeparateGrantsAndSerializeCompetingWrites()
    {
        var packId = NewPack();
        const string path = "concurrent/shared.txt";
        var baseline = client.Call("ae_write_text", new { packId, path, text = "before" }).GetProperty("sha256").GetString();
        var keys = Enumerable.Range(0, 4).Select(_ => NewClientKey()).ToArray();
        var peers = new List<StdioClient>();
        try
        {
            SetClients(keys.Select((key, i) => Profile($"peer{i}", key, write: i != 0)).ToArray());
            foreach (var key in keys)
            {
                var peer = new StdioClient(Plugin, key: key);
                peers.Add(peer);
                peer.Call("ae_status");
            }
            var startCalls = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var results = peers.Select(async (peer, i) =>
            {
                await startCalls.Task;
                var name = $"peer{i}";
                var attempt = peer.Send("tools/call", new
                {
                    name = "ae_write_text", arguments = new { packId, path, text = name, expectedSha256 = baseline }
                });
                var won = !attempt.TryGetProperty("isError", out var error) || !error.GetBoolean();
                if (i == 0)
                {
                    Assert.That(won, Is.False);
                    Assert.That(attempt.GetProperty("content")[0].GetProperty("text").GetString(), Does.Contain("Read-only"));
                }
                var times = new List<double>();
                for (var round = 0; round < 16; ++round)
                {
                    var t = Stopwatch.GetTimestamp();
                    var status = peer.Call("ae_status");
                    times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                    Assert.That(status.GetProperty("clientName").GetString(), Is.EqualTo(name));
                    Assert.That(status.GetProperty("allowWrite").GetBoolean(), Is.EqualTo(i != 0));
                    var dest = $"concurrent/{i}-{round}.txt";
                    var text = $"客户端 {name} 第 {round} 轮";
                    if (i == 0)
                        Assert.That(peer.Reject("ae_write_text", new { packId, path = dest, text }), Does.Contain("Read-only"));
                    else
                    {
                        peer.Call("ae_write_text", new { packId, path = dest, text });
                        var read = peer.Call("ae_read_text", new { packId, path = dest });
                        Assert.That(read.GetProperty("text").GetString(), Is.EqualTo(text));
                    }
                }
                return (name, won, times);
            }).ToArray();
            startCalls.SetResult();
            var completed = await Task.WhenAll(results);
            var winner = completed.Single(result => result.won);
            var final = peers[0].Call("ae_read_text", new { packId, path });
            Assert.That(final.GetProperty("text").GetString(), Is.EqualTo(winner.name));
            var sorted = completed.SelectMany(result => result.times).Order().ToArray();
            double Percentile(double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
            TestContext.Out.WriteLine($"Four clients, {sorted.Length} warm status calls under mixed load: " +
                $"p50={Percentile(.5):F2} ms, p95={Percentile(.95):F2} ms, max={sorted[^1]:F2} ms.");
        }
        finally
        {
            SetClients([], enabled: false, require: false);
            foreach (var peer in peers)
                peer.Dispose();
        }
    }
}
