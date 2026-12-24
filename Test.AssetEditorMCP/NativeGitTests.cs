using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Games;
using Shared.Core.PackFiles.Models.Containers;
using Shared.Core.PackFiles.Utility;
using Shared.Core.Services;
using Shared.Core.Plugins;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [Test, Explicit("Requires an isolated Git Manager peer and Git for Windows")]
    public void NativeGitUnknownVersion()
    {
        var peer=host.GetRequiredService<PluginCatalog>().Plugins.Single(p=>p.Id=="git-manager");
        var version=typeof(PluginRecord).GetProperty(nameof(PluginRecord.Version))!;
        var original=peer.Version;
        // Simulate a future manifest in the isolated host without changing the installed plugin or files.
        var before=client.Call("ae_git_action",new { action="actions" });
        try
        {
            const string future="42.123.0-preview.8";
            version.SetValue(peer,future);
            var after=client.Call("ae_git_action",new { action="actions" });
            Assert.That(after.GetProperty("version").GetString(),Is.EqualTo(future));
            foreach(var key in new[]{"reads","writes","supportsPackExclusions"})
                Assert.That(after.GetProperty(key).GetRawText(),Is.EqualTo(before.GetProperty(key).GetRawText()));
            var folder=Directory.CreateDirectory(Path.Combine(exchange,"future-"+Guid.NewGuid().ToString("N")));
            var plan=client.Call("ae_git_action",new {action="init",repository=folder.Name});
            client.Call("ae_git_action",new {action="init",repository=folder.Name,confirm=true,
                expectedSha256=plan.GetProperty("planSha256").GetString()});
            Assert.That(Directory.Exists(Path.Combine(folder.FullName,".git")),Is.True);
            NativeGitProjectScopeAndDraft();
        }
        finally { version.SetValue(peer,original); }
    }

    [Test, Explicit("Requires AE_MCP_PEER_PLUGINS containing a compatible Git Manager and Git for Windows")]
    public void NativeGitProjectScopeAndDraft()
    {
        EnsureGameFixture();
        var temp=Directory.CreateTempSubdirectory("mcp_git_").FullName;
        var project=Directory.CreateDirectory(Path.Combine(temp,"nested")).FullName;
        string Attach(string folder)
        {
            return ApplyProject("ae_project_action",new {action="create",path=folder}).GetProperty("packId").GetString()!;
        }
        const string tool="ae_git_action";
        JsonElement Apply(object options)
        {
            var plan=client.Call(tool,options);
            Assert.That(plan.GetProperty("applied").GetBoolean(),Is.False);
            var args=JsonSerializer.Deserialize<Dictionary<string,object>>(JsonSerializer.Serialize(options))!;
            args["confirm"]=true;
            args["expectedSha256"]=plan.GetProperty("planSha256").GetString()!;
            var result=client.Call(tool,args);
            Assert.That(result.GetProperty("panelSynchronized").GetBoolean(),Is.True);
            return result;
        }
        var api=client.Call(tool,new {action="actions"});
        if (api.GetProperty("supportsPackExclusions").GetBoolean())
        {
            var check=Directory.CreateTempSubdirectory("mcp_git_pack_").FullName;
            var meta=Path.Combine(check,"aeproject.json");
            File.WriteAllText(meta,"{}");
            File.WriteAllText(Path.Combine(check,".gitattributes"),"*.dds filter=lfs");
            File.WriteAllText(Path.Combine(check,"unit.lua"),"return 1");
            var id=ApplyProject("ae_open_project",new{path=check}).GetProperty("packId").GetString()!;
            var build=new{action="build",packId=id,outputPath=check+".pack"};
            Assert.That(client.Reject("ae_project_action",build),Does.Contain("Exclude"));
            var exclude=new{action="exclude",packId=id,path=".gitattributes"};
            var old=client.Call("ae_pack_action",exclude).GetProperty("planSha256").GetString();
            File.AppendAllText(meta,"\n");
            client.Reject("ae_pack_action",new{action="exclude",packId=id,path=".gitattributes",confirm=true,expectedSha256=old});
            ApplyProject("ae_pack_action",exclude);
            Assert.That(File.ReadAllText(meta), Does.Contain(".gitattributes"));
            Assert.That(File.ReadAllText(Path.Combine(check,".gitattributes")),Is.EqualTo("*.dds filter=lfs"));
            ApplyProject("ae_project_action",build);
            var saved=System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(check+".pack"));
            Assert.That(saved,Does.Contain("unit.lua").And.Not.Contain(".gitattributes"));
            ApplyProject("ae_pack_action",new{action="unload",packId=id});
        }
        Assert.That(api.GetProperty("reads").GetArrayLength(),Is.EqualTo(13));
        Assert.That(api.GetProperty("writes").GetArrayLength(),Is.EqualTo(28));
        var rootId=Attach(temp);
        Apply(new {action="init",packId=rootId});
        Assert.That(Directory.Exists(Path.Combine(temp,".git")),Is.True);
        var packId=Attach(project);
        var outside=Path.Combine(temp,"outside.txt");
        File.WriteAllText(outside,"original");
        Apply(new {action="stageVisible",packId});
        var review=client.Call(tool,new {action="review",packId});
        Assert.That(review.GetProperty("items").EnumerateArray().Select(x=>x.GetProperty("path").GetString()),
            Is.EquivalentTo(new[]{"nested/aeproject.json"}));
        client.Reject(tool,new {action="stage",packId,paths=new[]{"outside.txt"}});
        Apply(new {action="setScope",packId,entire=true});
        var pending=client.Call(tool,new {action="stage",packId,paths=new[]{"outside.txt"}});
        File.WriteAllText(outside,"changed");
        var stale=pending.GetProperty("planSha256").GetString();
        Assert.That(client.Reject(tool,new {action="stage",packId,paths=new[]{"outside.txt"},confirm=true,expectedSha256=stale}),
            Does.Contain("stale"));
        Apply(new {action="stageVisible",packId});
        Apply(new {action="setScope",packId,entire=false});
        Apply(new {action="setMessage",packId,message="keep draft"});
        review=client.Call(tool,new {action="review",packId});
        Assert.That(review.GetProperty("items").EnumerateArray().Count(x=>x.GetProperty("outside").GetBoolean()),Is.EqualTo(2));
        Apply(new {action="commit",packId,message="another message",authorName="MCP Test",authorEmail="test@localhost.invalid"});
        Assert.That(client.Call(tool,new {action="review",packId}).GetProperty("message").GetString(),Is.EqualTo("keep draft"));
        Assert.That(client.Call(tool,new {action="history",packId}).GetProperty("items")[0].GetProperty("subject").GetString(),
            Is.EqualTo("another message"));
    }
}
