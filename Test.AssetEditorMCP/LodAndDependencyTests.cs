using System.IO;
using System.Text.Json;
using GameWorld.Core.Rendering;
using GameWorld.Core.WpfWindow;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Events;
using Shared.Core.ToolCreation;
using Shared.GameFormats.RigidModel;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void GenerateLevelsAndRestoreAuthoredMeshes(bool single)
    {
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        var packId = NewPack();
        var path = $"source-{single}.rigid_model_v2";
        var source = Directory.EnumerateFiles(Path.Combine(Root, "TheAssetEditor", "Data"),
            "att_celts_large_curved_flat_boss_for_medium_shield.rigid_model_v2", SearchOption.AllDirectories).Single();
        var bytes = File.ReadAllBytes(source);
        if (single)
        {
            var factory = ModelFactory.Create();
            var rmv = factory.Load(bytes);
            var header = rmv.Header;
            header.LodCount = 1;
            rmv.Header = header;
            rmv.LodHeaders = [rmv.LodHeaders[0]];
            rmv.ModelList = [rmv.ModelList[0]];
            rmv.RecalculateOffsets();
            bytes = factory.Save(rmv);
        }
        File.WriteAllBytes(Path.Combine(exchange, path), bytes);
        client.Call("ae_import_asset", new { packId, path, fileName = path });
        var tabId = client.Call("ae_open_asset", new { packId, path, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
        JsonElement Scene() => client.Call("ae_kitbash_scene", new { tabId });
        try
        {
            var before = Scene();
            var ids = before.GetProperty("items").EnumerateArray().Where(n => n.TryGetProperty("mesh", out _))
                .OrderBy(n => n.GetProperty("mesh").GetProperty("lod").GetInt32()).Select(n => n.GetProperty("nodeId").GetString()).ToArray();
            Assert.That(ids, Has.Length.EqualTo(single ? 1 : 4));
            var nodeIds = ids[..1];
            const string tool = "ae_kitbash_generate_lods";
            foreach (var ratios in new[] { new[] { 0.4, 0.7, 0.1 }, new[] { 0.9, 0.4, 0 }, new[] { 1.1, 0.4, 0.2 }, Array.Empty<double>() })
                client.Reject(tool, new { tabId, nodeIds, ratios, rebuild = true, confirm = true });
            client.Reject("ae_kitbash_preview", new { tabId, lod = 7 });
            if (!single)
            {
                client.Reject(tool, new { tabId, nodeIds = ids[1..2], confirm = true });
                client.Reject(tool, new { tabId, nodeIds, ratios = new[] { 0.6 }, rebuild = true, confirm = true });
                Assert.That(client.Reject(tool, new { tabId, nodeIds, confirm = true }), Does.Contain("duplicate"));
            }
            var plan = client.Call(tool, new { tabId, nodeIds, rebuild = true });
            Assert.That(plan.GetProperty("ratioSource").GetString(), Is.EqualTo("aeDefaults"));
            Assert.That(Scene().GetRawText(), Is.EqualTo(before.GetRawText()));
            var edit = client.Call(tool, new { tabId, nodeIds, rebuild = true, ratios = new[] { 0.8, 0.55, 0.3 }, confirm = true });
            Assert.That(edit.GetProperty("ratioSource").GetString(), Is.EqualTo("explicit"));
            Assert.That(edit.GetProperty("levels").GetArrayLength(), Is.EqualTo(3));
            var after = Scene();
            Assert.That(after.GetProperty("items").EnumerateArray().Count(n => n.TryGetProperty("mesh", out _)), Is.EqualTo(4));
            foreach (var id in ids.Skip(1))
                Assert.That(after.GetRawText(), Does.Not.Contain(id));
            var destination = $"lod-test-{single}.rigid_model_v2";
            var save = client.Call("ae_kitbash_save_model", new { tabId, packId, path = destination });
            client.Call("ae_kitbash_save_model", new { tabId, packId, path = destination, confirm = true,
                expectedSha256 = save.GetProperty("planSha256").GetString() });
            var result = client.Call("ae_inspect_asset", new { packId, path = destination });
            var levels = result.GetProperty("lods").EnumerateArray().ToArray();
            Assert.That(levels.Select(l => l.GetProperty("lodCameraDistance").GetSingle()), Is.EqualTo(new[] { 100, 200, 400, 500 }));
            Assert.That(levels.Select(l => l.GetProperty("totalLodIndexSize").GetInt32()), Is.Ordered.Descending);
            Assert.That(levels[^1].GetProperty("totalLodIndexSize").GetInt32(), Is.LessThan(levels[0].GetProperty("totalLodIndexSize").GetInt32()));
            var undoId = edit.GetProperty("undoId").GetString();
            client.Call("ae_kitbash_undo", new { tabId, undoId });
            Assert.That(Scene().GetRawText(), Is.EqualTo(before.GetRawText()));
            ui.Invoke(() =>
            {
                var manager = host.GetRequiredService<IEditorManager>();
                var tab = manager.GetAllEditors()[manager.GetCurrentEditor()];
                var history = host.GetRequiredService<IScopeRepository>().GetRequiredService<CommandManager>(tab);
                Assert.That(history.TryRedo(), Is.True);
            });
            Assert.That(Scene().GetRawText(), Is.EqualTo(after.GetRawText()));
            client.Call("ae_kitbash_undo", new { tabId, undoId });
            Assert.That(Scene().GetRawText(), Is.EqualTo(before.GetRawText()));
        }
        finally { CloseFixtureModel(); }
    }

    [Test]
    public void DependencyGuardDistinguishesMissingIgnoredExternalAndShadowedFiles()
    {
        const string name = "dep-black.dds";
        const string external = "dependency/external.dds";
        const string material = "dependency/test.xml.material";
        const string fileName = "checked-deps.pack";
        const string tool = "ae_check_model_dependencies";
        var dds = Directory.EnumerateFiles(Path.Combine(Root, "TheAssetEditor", "Data"), "default_black.dds", SearchOption.AllDirectories).First();
        File.Copy(dds, Path.Combine(exchange, name));
        var other = NewPack();
        client.Call("ae_import_asset", new { packId = other, path = external, fileName = name });
        var packId = NewPack();
        void Write(string path, string text) => client.Call("ae_write_text", new { packId, path, text });
        void Import(string path) => client.Call("ae_import_asset", new { packId, path, fileName = name });
        Write(material, "<material><textures><texture><slot>t_xml_diffuse_base</slot>" +
            "<source>dependency/one.dds;dependency/external.dds;dependency/two.dds</source></texture></textures></material>");
        Import("dependency/one.dds");
        var initial = client.Call(tool, new { packId, path = material, issuesOnly = true, limit = 1 });
        var summary = initial.GetProperty("summary");
        Assert.That(summary.GetProperty("ready").GetBoolean(), Is.False);
        Assert.That(summary.GetProperty("counts").GetProperty("external").GetInt32(), Is.EqualTo(1));
        Assert.That(summary.GetProperty("counts").GetProperty("missing").GetInt32(), Is.EqualTo(1));
        Assert.That(initial.GetProperty("items")[0].GetProperty("packId").GetString(), Is.EqualTo(other));
        var next = client.Call(tool, new { packId, path = material, issuesOnly = true, offset = initial.GetProperty("nextOffset").GetInt32() });
        Assert.That(next.GetProperty("items")[0].GetProperty("status").GetString(), Is.EqualTo("missing"));
        var save = new { packId, fileName, confirm = true, modelPaths = new[] { material } };
        Assert.That(client.Reject("ae_save_pack", save), Does.Contain("blocked"));
        Assert.That(File.Exists(Path.Combine(exchange, fileName)), Is.False);
        Import("dependency/two.dds");
        Import(external);
        var absentRoot = client.Call(tool, new { packId = other, path = material });
        Assert.That(absentRoot.GetProperty("items")[0].GetProperty("status").GetString(), Is.EqualTo("missing"));
        ui.Invoke(() => Packs.GetEditablePack()!.PackFileSettings.IgnoredFilesWhenSerializing.Add("Dependency/one.dds"));
        Assert.That(client.Reject("ae_save_pack", save), Does.Contain("ignored"));
        ui.Invoke(() => Packs.GetEditablePack()!.PackFileSettings.IgnoredFilesWhenSerializing.Clear());
        var ready = client.Call(tool, new { packId, path = material });
        Assert.That(ready.GetProperty("summary").GetProperty("ready").GetBoolean(), Is.True);
        client.Call("ae_save_pack", save);
        Assert.That(File.Exists(Path.Combine(exchange, fileName)), Is.True);
        var overlay = NewPack();
        client.Call("ae_import_asset", new { packId = overlay, path = external, fileName = name });
        var masked = client.Call(tool, new { packId, path = material, issuesOnly = true });
        Assert.That(masked.GetProperty("items")[0].GetProperty("status").GetString(), Is.EqualTo("shadowed"));
    }

    [Test]
    public void BadDependenciesAndPartialModelBindings()
    {
        var packId = NewPack();
        const string tool = "ae_check_model_dependencies";
        void Write(string path, string text) => client.Call("ae_write_text", new { packId, path, text });
        Write("bad.xml.material", "<material><textures><texture><slot>t_xml_mask</slot><source>../bad.dds</source></texture></textures></material>");
        Write("incomplete.wsmodel", "<model><geometry>absent.rigid_model_v2</geometry><materials>" +
            "<material lod_index=\"0\" part_index=\"0\">bad.xml.material</material>" +
            "<material lod_index=\"0\" part_index=\"0\">absent.xml.material</material></materials></model>");
        var broken = client.Call(tool, new { packId, path = "incomplete.wsmodel", issuesOnly = true });
        var issues = broken.GetProperty("items").EnumerateArray().ToArray();
        Assert.That(issues.Select(i => i.GetProperty("kind").GetString()), Is.EquivalentTo(new[] { "geometry", "material", "binding", "texture" }));
        Assert.That(issues.Count(i => i.GetProperty("status").GetString() == "invalid"), Is.EqualTo(2));
        Write("malformed.xml.material", "<material>");
        var malformed = client.Call(tool, new { packId, path = "malformed.xml.material" });
        Assert.That(malformed.GetProperty("summary").GetProperty("ready").GetBoolean(), Is.False);
        client.Reject(tool, new { packId, path = "bad.xml.material", limit = 999 });
        client.Reject(tool, new { packId, path = "bad.xml.material", offset = -1 });
        client.Reject(tool, new { packId, path = "../outside.wsmodel" });
        client.Reject(tool, new { packId, path = "bad.txt" });
    }
}
