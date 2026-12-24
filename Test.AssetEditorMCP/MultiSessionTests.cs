using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string SessionTool = "ae_session";

    [Test]
    public void CatalogRefreshNotifiesAndPreservesSelection()
    {
        using var peer = new StdioClient(Plugin);
        Assert.That(peer.Hello.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean(), Is.True);
        peer.Call("ae_status");
        var before = peer.Call(SessionTool).GetProperty("boundId").GetString();
        var info = peer.Call(SessionTool, new { action = "refresh" });
        Assert.That(info.GetProperty("changed").GetBoolean(), Is.False);
        var tools = peer.Send("tools/list", new { }).GetProperty("tools");
        Assert.That(peer.ListChanges, Is.EqualTo(1));
        Assert.That(tools.GetArrayLength(), Is.EqualTo(129));
        Assert.That(peer.Call(SessionTool).GetProperty("boundId").GetString(), Is.EqualTo(before));
    }

    [Test]
    public void SessionSelectionIsExplicitAndPidPinIsImmutable()
    {
        using var auto = new StdioClient(Plugin, pin: false);
        var list = auto.Call(SessionTool);
        Assert.That(list.TryGetProperty("boundId", out _), Is.False);
        var target = list.GetProperty("instances").EnumerateArray().Single(i => i.GetProperty("processId").GetInt32() == Environment.ProcessId);
        var instanceId = target.GetProperty("instanceId").GetString();
        Assert.That(auto.Call(SessionTool, new { action = "select", instanceId }).GetProperty("applied").GetBoolean(), Is.False);
        Assert.That(auto.Call(SessionTool).TryGetProperty("boundId", out _), Is.False);
        Assert.That(auto.Call(SessionTool, new { action = "select", instanceId, confirm = true }).GetProperty("applied").GetBoolean(), Is.True);
        Assert.That(auto.Reject(SessionTool, new { action = "select", instanceId = instanceId + "x", confirm = true }), Does.Contain("stale"));
        Assert.That(auto.Call(SessionTool).GetProperty("boundId").GetString(), Is.EqualTo(instanceId));
        Assert.That(client.Reject(SessionTool, new { action = "select", instanceId, confirm = true }), Does.Contain("pinned"));
        Assert.That(auto.Call("ae_status").GetProperty("processId").GetInt32(), Is.EqualTo(Environment.ProcessId));
    }

    [Test]
    public void SessionReservationsBlockForeignWritesButNotReadsAndExpireOnExit()
    {
        var packId = NewPack();
        using var observer = new StdioClient(Plugin);
        const string path = "session/check.txt";
        var first = client.Call("ae_write_text", new { packId, path, text = "initial" });
        var replacement = new { packId, path, text = "next", expectedSha256 = first.GetProperty("sha256").GetString() };
        static object Reserve(string packId) => new { action = "reserve", packId, confirm = true };
        using (var writer = new StdioClient(Plugin))
        {
            Assert.That(writer.Reject(SessionTool, new { action = "reserve", seconds = 0, confirm = true }), Does.Contain("15-600"));
            Assert.That(writer.Call(SessionTool, new { action = "reserve", packId }).GetProperty("applied").GetBoolean(), Is.False);
            Assert.That(observer.Call(SessionTool, new { action = "locks" }).GetProperty("reservations").GetArrayLength(), Is.Zero);
            writer.Call(SessionTool, Reserve(packId));
            writer.Call(SessionTool, Reserve(packId));
            Assert.That(observer.Call(SessionTool, new { action = "locks" }).GetProperty("reservations").GetArrayLength(), Is.EqualTo(1));
            Assert.That(observer.Reject(SessionTool, Reserve(packId)), Does.Contain("reserved"));
            Assert.That(observer.Reject(SessionTool, new { action = "release", packId, confirm = true }), Does.Contain("owned"));
            Assert.That(observer.Reject("ae_write_text", replacement), Does.Contain("reserved"));
            Assert.That(observer.Call("ae_read_text", new { packId, path }).GetProperty("text").GetString(), Is.EqualTo("initial"));
            writer.Call(SessionTool, new { action = "release", packId, confirm = true });
            writer.Call(SessionTool, new { action = "reserve", confirm = true });
            Assert.That(observer.Reject("ae_write_text", replacement), Does.Contain("reserved"));
        }
        observer.Call("ae_write_text", replacement);
        Assert.That(client.Call("ae_read_text", new { packId, path }).GetProperty("text").GetString(), Is.EqualTo("next"));
    }

    [Test]
    public void SessionProtectsLiveTabOwner()
    {
        using var peer = new StdioClient(Plugin);
        var tabId = client.Call("ae_open_editor", new { editorId = "XML_Editor" }).GetProperty("tabId").GetString();
        try
        {
            Assert.That(peer.Reject(SessionTool, new { action = "reserve", tabId, confirm = true }), Does.Contain("another active"));
            client.Call(SessionTool, new { action = "reserve", tabId, confirm = true });
            Assert.That(peer.Reject("ae_select_tab", new { tabId }), Does.Contain("reserved"));
            Assert.That(peer.Call("ae_editor_state", new { tabId }).GetProperty("ownedBySession").GetBoolean(), Is.False);
            client.Call(SessionTool, new { action = "release", tabId, confirm = true });
        }
        finally { client.Call("ae_close_tab", new { tabId, confirm = true }); }
    }
}
