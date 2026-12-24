using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [Test]
    public void PackActionsRejectStaleMovesAndVerifyDuplicateContent()
    {
        var packId = NewPack();
        const string path = "a/first.txt";
        const string dest = "b/first.txt";
        const string tool = "ae_pack_action";
        var original = client.Call("ae_write_text",new {packId,path,text = "first"});
        var stale = PlanHash(client.Call(tool,new {packId,path,action = "move",targetPath = dest}));
        client.Call("ae_write_text",new {packId,path,text = "changed",expectedSha256 = original.GetProperty("sha256")});
        client.Reject(tool,new {packId,path,action = "move",targetPath = dest,expectedSha256 = stale,confirm = true});
        client.Reject(tool,new {packId,path,action = "remove",confirm = true});
        client.Reject(tool,new {packId,path,action = "rename",targetPath = "../new.txt"});
        client.Reject(tool,new {packId,action = "unload",confirm = true});
        var digest = PlanHash(client.Call(tool,new {packId,path,action = "duplicate",targetPath = dest}));
        client.Call(tool,new {packId,path,action = "duplicate",targetPath = dest,confirm = true,expectedSha256 = digest});
        client.Reject(tool,new {packId,path,action = "move",targetPath = dest});
        Assert.That(client.Call("ae_read_text",new {packId,path = dest}).GetProperty("text").GetString(),Is.EqualTo("changed"));
    }

    [Test]
    public void ControlsAreSessionBoundAndSnapshotPreservesOriginal()
    {
        var packId = NewPack();
        const string path = "controls/source.txt";
        client.Call("ae_write_text", new { packId, path, text = "before" });
        var tabId = client.Call("ae_open_asset",new { packId,path,editorId = "XML_Editor" }).GetProperty("tabId").GetString();
        var list = client.Call("ae_editor_controls",new { tabId });
        Assert.That(list.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("path").GetString() == "/Text"), Is.True);
        using var other = new StdioClient(Plugin);
        other.Reject("ae_editor_control",new { tabId,action = "set",path = "/Text",value = "changed" });
        client.Reject("ae_editor_control",new { tabId,action = "set",path = "/HasUnsavedChanges",value = false });
        client.Reject("ae_editor_control",new { tabId,action = "invoke",path = "/SaveCommand" });
        client.Reject("ae_editor_control",new { tabId,action = "invoke",path = "/@Close" });
        client.Reject("ae_editor_controls",new { tabId,path = "/_converter" });
        string Plan(string value) => PlanHash(client.Call("ae_editor_control",new { tabId,action = "set",path = "/Text",value }));
        void Set(string value) => client.Call("ae_editor_control",new { tabId,action = "set",path = "/Text",value,
            expectedSha256 = Plan(value), confirm = true });
        var stale = Plan("third");
        Set("modified");
        client.Reject("ae_editor_control",new { tabId,action = "set",path = "/Text",value = "third",confirm = true,expectedSha256 = stale });
        const string targetPath = "controls/copy.txt";
        CommitNew("ae_editor_snapshot", new { tabId,targetPackId = packId,targetPath });
        Assert.That(client.Call("ae_read_text",new { packId,path = targetPath }).GetProperty("text").GetString(),Is.EqualTo("modified"));
        Assert.That(client.Call("ae_read_text",new { packId,path }).GetProperty("text").GetString(),Is.EqualTo("before"));
        client.Reject("ae_close_tab",new { tabId,confirm = true });
        Set("before");
        client.Call("ae_close_tab",new { tabId,confirm = true });
    }

    [TestCase("ui/button.twui.xml","<layout version=\"1\"/>","/attributes/version","2")]
    [TestCase("vfx/parts.xml","<vfx id=\"a\"/><vfx_references/>","/children/0/attributes/id","b")]
    public void StructuredControlsPreserveSiblingElements(string path, string source, string pointer, string next)
    {
        var packId = NewPack();
        var original = client.Call("ae_write_text", new { packId,path,text=source });
        var changes = new[] { new { pointer,value=next } };
        var targetPath = "copy/"+path;
        CommitNew("ae_data_edit",new {packId,path,sourceSha256=original.GetProperty("sha256"),targetPackId=packId,targetPath,changes});
        Assert.That(client.Call("ae_data_inspect",new {packId,path=targetPath,pointer}).GetProperty("value").GetString(),Is.EqualTo(next));
        Assert.That(client.Call("ae_read_text",new {packId,path}).GetProperty("text").GetString(),Is.EqualTo(source));
    }
}
