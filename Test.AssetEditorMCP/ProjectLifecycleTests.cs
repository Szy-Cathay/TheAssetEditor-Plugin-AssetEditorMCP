using System.IO;
using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private JsonElement ApplyProject(string tool, object request)
    {
        var plan = client.Call(tool,request);
        Assert.That(plan.GetProperty("applied").GetBoolean(),Is.False);
        var args = JsonSerializer.Deserialize<Dictionary<string,object>>(JsonSerializer.Serialize(request))!;
        args["confirm"] = true;
        args["expectedSha256"] = plan.GetProperty("planSha256").GetString()!;
        return client.Call(tool,args);
    }

    [Test,Order(1)]
    public void OpenProjectFromDiskWithoutAnExistingPackId()
    {
        const string open = "ae_open_project", project = "ae_project_action";
        var path = Path.Combine(exchange,"工程 空格");
        Directory.CreateDirectory(path);
        string meta = Path.Combine(path,"aeproject.json");
        client.Reject(open,new {path});
        Assert.That(File.Exists(meta),Is.False);
        client.Reject(open,new {path="relative"});
        client.Reject(open,new {path=@"\\example.invalid\share"});
        File.WriteAllText(meta,"{}");
        File.WriteAllText(Path.Combine(path,"before.txt"),"disk contents");
        var fixture = ui.Invoke(() => !Packs.GetActiveGamePackFileContainers().Any(x => x.IsCaPackFile));
        if (fixture)
        {
            Assert.That(client.Reject(open,new {path}), Does.Contain("game directory"));
            Assert.That(File.ReadAllText(meta), Is.EqualTo("{}"));
        }
        EnsureGameFixture();
        try
        {
            var stale = client.Call(open,new {path}).GetProperty("planSha256").GetString();
            Assert.That(File.ReadAllText(meta), Is.EqualTo("{}"));
            File.WriteAllText(meta,"{ }");
            Assert.That(client.Reject(open,new {path,confirm=true,expectedSha256=stale}), Does.Contain("stale"));
            var result = ApplyProject(open,new {path});
            var packId = result.GetProperty("packId").GetString()!;
            Assert.That(result.GetProperty("selected").GetBoolean(),Is.True);
            Assert.That(client.Call("ae_status").GetProperty("editablePackId").GetString(),Is.EqualTo(packId));
            Assert.That(ApplyProject(open,new {path=path+"\\"}).GetProperty("packId").GetString(),Is.EqualTo(packId));
            Assert.That(client.Call("ae_read_text",new {packId,path="before.txt"}).GetProperty("text").GetString(),Is.EqualTo("disk contents"));
            client.Call("ae_write_text",new {packId,path="probe/new.txt",text="saved"});
            Assert.That(File.ReadAllText(Path.Combine(path,"probe/new.txt")),Is.EqualTo("saved"));
            ApplyProject(project,new {action="configure",packId,corruptionDetection=false,outputPath=path+".pack"});
            Assert.That(client.Call(project,new {action="settings",packId}).GetProperty("enablePackFileCorruptionDetection").GetBoolean(),Is.False);
            ApplyProject(project,new {action="build",packId});
            Assert.That(File.Exists(path+".pack"),Is.True);
            var original = File.ReadAllBytes(path+".pack");
            ApplyProject(project,new {action="build",packId,backupFileName="original-build.bak"});
            Assert.That(File.ReadAllBytes(Path.Combine(exchange,"original-build.bak")),Is.EqualTo(original));
            var output = client.Call("ae_save_pack",new {packId,fileName="from-project.pack",confirm=true}).GetProperty("output").GetString()!;
            void Unload(string id) => ApplyProject("ae_pack_action",new {action="unload",packId=id});
            ApplyProject("ae_pack_action",new {action="renameFolder",packId,path="probe",targetPath="renamed"});
            Assert.That(File.Exists(Path.Combine(path,"renamed/new.txt")),Is.True);
            ApplyProject("ae_pack_action",new {action="removeFolder",packId,path="renamed",backupFileName="removed.zip"});
            using (var backup = System.IO.Compression.ZipFile.OpenRead(Path.Combine(exchange,"removed.zip")))
                Assert.That(backup.Entries.Single().FullName,Is.EqualTo("renamed/new.txt"));
            Assert.That(Directory.Exists(Path.Combine(path,"renamed")),Is.False);
            var refresh = ApplyProject("ae_pack_action",new {action="reload",packId}).GetProperty("packId").GetString()!;
            Assert.That(refresh,Is.Not.EqualTo(packId));
            Unload(refresh);
            var again = ApplyProject(open,new {path,activate=false});
            Assert.That(again.GetProperty("selected").GetBoolean(),Is.False);
            Unload(again.GetProperty("packId").GetString()!);
            client.Reject(project,new {action="importPack",sourcePackPath=output,path});
            var dest = Path.Combine(exchange,"imported");
            var imported = ApplyProject(project,new {action="importPack",sourcePackPath=output,path=dest});
            Assert.That(File.ReadAllText(Path.Combine(dest,"probe/new.txt")),Is.EqualTo("saved"));
            Unload(imported.GetProperty("packId").GetString()!);
            foreach (var action in new[]{"reference","openPack"})
            {
                var loaded = ApplyProject(project,new {action,path=output});
                Assert.That(loaded.GetProperty("isReadOnly").GetBoolean(),Is.EqualTo(action=="reference"));
                Unload(loaded.GetProperty("packId").GetString()!);
            }
            var folder = Path.Combine(exchange,"new project");
            var created = ApplyProject(project,new {action="create",path=folder});
            Assert.That(File.Exists(Path.Combine(folder,"aeproject.json")),Is.True);
            Unload(created.GetProperty("packId").GetString()!);
        }
        finally
        {
            if (fixture) ui.Invoke(() => Packs.UnloadPackContainer(Packs.GetActiveGamePackFileContainers().Single(p => p.IsCaPackFile)));
        }
    }

    [Test]
    public void MountToolExposesItsNestedMethodBindings()
    {
        var tabId = client.Call("ae_open_editor",new {editorId="MountTool_Editor"}).GetProperty("tabId").GetString();
        try
        {
            foreach (var (path,names) in new[] {
                ("/AttachPoint", "BrowseAttachSkeleton"),
                ("/AttachedMountChange", "RefitSet SaveSlot"),
                ("/AttachedRiders", "ConvertRiderToAttached ConvertRiderToSynchronized ConvertSetToAttached ConvertSetToSynchronized SaveConvertedAnimation")
            })
            {
                var commands = client.Call("ae_native_commands",new {tabId,path}).GetProperty("items").EnumerateArray().ToArray();
                foreach (var name in names.Split(' '))
                {
                    var id = commands.Single(c => c.GetProperty("name").GetString()==name).GetProperty("id").GetString();
                    var preview = client.Call("ae_native_call",new {tabId,path,id});
                    Assert.That(preview.GetProperty("plan").GetProperty("requiresInteractive").GetBoolean(),Is.True);
                    Assert.That(preview.GetProperty("applied").GetBoolean(),Is.False);
                }
            }
        }
        finally
        {
            var state = client.Call("ae_editor_state",new {tabId});
            client.Call("ae_close_tab",new {tabId,confirm=true,allowUntracked=state.GetProperty("canCloseUntracked").GetBoolean()});
        }
    }

    [Test]
    public void NativeCommandsUseRealRegistrationsAndRejectUnlistedTargets()
    {
        var commands = client.Call("ae_native_commands",new {limit=100});
        var items = commands.GetProperty("items").EnumerateArray().ToArray();
        Assert.That(items.Any(x => x.GetProperty("kind").GetString()=="menu"),Is.True);
        Assert.That(items.Any(x => x.GetProperty("id").GetString()=="campaign/generate"),Is.True);
        Assert.That(items.Any(x => x.GetProperty("kind").GetString()=="tree"),Is.True);
        var id = items.First(x => x.GetProperty("kind").GetString()=="menu").GetProperty("id").GetString();
        var plan = client.Call("ae_native_call",new {id});
        Assert.That(client.Reject("ae_native_call",new {id,confirm=true,expectedSha256=plan.GetProperty("planSha256").GetString()}),
            Does.Contain("interactive=true"));
        client.Reject("ae_native_call",new {id="System.Diagnostics.Process.Start"});
        client.Reject("ae_native_call",new {id,arguments=new {unspecified=true}});
    }
}
