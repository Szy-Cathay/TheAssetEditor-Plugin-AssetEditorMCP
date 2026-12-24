using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Games;
using Shared.Core.PackFiles.Models.Containers;
using Shared.Core.PackFiles.Utility;
using Shared.Core.Services;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [Test, Explicit("Requires AE_MCP_PEER_PLUGINS containing Git Manager 0.3.5 and Git for Windows")]
    public void NativeGitProjectScopeAndDraft()
    {
        EnsureGameFixture();
        var temp=Directory.CreateTempSubdirectory("mcp_git_").FullName;
        var project=Directory.CreateDirectory(Path.Combine(temp,"nested")).FullName;
        string Attach(string folder)
        {
            ui.Invoke(() =>
            {
                var container=new SystemFolderContainer(folder,Game.Warhammer3,host.GetRequiredService<IFileSystemAccess>());
                Assert.That(Packs.AddContainer(container),Is.Not.Null);
                Packs.SetEditablePack(container);
            });
            return client.Call("ae_status").GetProperty("editablePackId").GetString()!;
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
