using System.IO;
using GameWorld.Core.WpfWindow;
using GameWorld.Core.Rendering;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.ToolCreation;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Games;
using Shared.Core.PackFiles.Models.Containers;
using Shared.Core.PackFiles.Utility;
using Shared.GameFormats.AnimationMeta.Definitions;
using Shared.GameFormats.AnimationMeta.Parsing;
using Vector3 = Microsoft.Xna.Framework.Vector3;
using Shared.Core.Services;
using Shared.GameFormats.RigidModel;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [Test]
    public void CopyAndVerifyLargeSelectionsArePagedWithoutTruncatingWrites()
    {
        var source = NewPack();
        client.Call("ae_write_text", new { packId = source, path = "a.txt", text = "source" });
        var target = NewPack();
        var files = Enumerable.Range(0, 170).Select(i => new { packId = source, path = "a.txt", targetPath = $"part/{i}.txt" }).ToArray();
        var p = client.Call("ae_project_copy", new { targetPackId = target, files, limit = 100 });
        var p2 = client.Call("ae_project_copy", new { targetPackId = target, files, offset = 100 });
        Assert.That(PlanHash(p2), Is.EqualTo(PlanHash(p)));
        var receipt = p.GetProperty("receipt").EnumerateArray().Concat(p2.GetProperty("receipt").EnumerateArray()).ToArray();
        Assert.That(receipt, Has.Length.EqualTo(170));
        var done = client.Call("ae_project_copy", new { targetPackId = target, files, confirm = true, expectedSha256 = PlanHash(p) });
        Assert.That(done.GetProperty("completedCount").GetInt32(), Is.EqualTo(170));
        var read = client.Call("ae_project_verify", new { packId = target, receipt, offset = 160 });
        Assert.That(read.GetProperty("items").GetArrayLength(), Is.EqualTo(10));
        Assert.That(read.GetProperty("matching").GetInt32(), Is.EqualTo(170));
    }

    [Test]
    public void MetaTimelineEditsCopiesAndPreservesUnknownRecords()
    {
        var packId = NewPack();
        const string path = "tags.anm.meta";
        var parser = new MetaDataFileParser(new MetaDataDatabase());
        var bytes = parser.GenerateBytes(2, new ParsedMetadataFile { Version = 2, Attributes = [
            new ImpactPosition_v10 { Name = "IMPACT_POS", Version = 10, StartTime = .25f, EndTime = 1, Position = Vector3.UnitY },
            new ParsedUnknownMetadataAttribute { Name = "UNRECOGNIZED_TAG", Version = 10, Data = [10,0,0,0,4,2,9,0] }
        ] });
        ImportFixture(packId, path, bytes);
        var meta = client.Call("ae_meta_inspect", new { packId, path });
        Assert.That(meta.GetProperty("unknown").GetInt32(), Is.EqualTo(1));
        var sourceSha256 = meta.GetProperty("sourceSha256");
        var targetPath = "timeline.anm.meta";
        var changes = new object[] {
            new { action = "set", index = 0, fields = new { StartTime = .5f } },
            new { action = "duplicate", index = 0, fields = new { EndTime = 2 } },
            new { action = "add", tag = "IMPACT_POS", version = 10, fields = new { StartTime = .125, EndTime = 2 } },
            new { action = "move", index = 3, toIndex = 0 },
            new { action = "remove", index = 2 }
        };
        CommitNew("ae_meta_edit", new { packId, path, targetPackId = packId, targetPath, sourceSha256, changes });
        var stored = client.Call("ae_meta_inspect", new { packId, path = targetPath });
        Assert.That(stored.GetProperty("unknown").GetInt32(), Is.EqualTo(1));
        var rows = stored.GetProperty("items");
        Assert.That(rows[0].GetProperty("fields").GetProperty("StartTime").GetSingle(), Is.EqualTo(.125f));
        Assert.That(rows[1].GetProperty("fields").GetProperty("StartTime").GetSingle(), Is.EqualTo(.5f));
        Assert.That(client.Call("ae_meta_inspect", new { packId, path }).GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256.GetString()));
    }

    [Test]
    public void LargeWorkflowHashesFullInventoryAndChecksStaleManifest()
    {
        EnsureGameFixture();
        var dir = Directory.CreateDirectory(Path.Combine(exchange, "paged")).FullName;
        for (var i = 0; i < 2411; ++i) File.WriteAllText(Path.Combine(dir, $"row_{i}.txt"), i.ToString());
        ui.Invoke(() =>
        {
            var project = new SystemFolderContainer(dir, Game.Warhammer3, host.GetRequiredService<IFileSystemAccess>());
            Packs.AddContainer(project);
            Packs.SetEditablePack(project);
        });
        var packId = client.Call("ae_status").GetProperty("editablePackId").GetString();
        const string fileName = "paged.pack";
        var p = client.Call(Inventory, new { packId, limit = 4 });
        Assert.That(p.GetProperty("total").GetInt32(), Is.EqualTo(2411));
        var manifestSha256 = p.GetProperty("manifestSha256").GetString();
        Assert.That(client.Call(Inventory, new { packId, offset = 2410, snapshot = p.GetProperty("snapshot") }).GetProperty("files").GetArrayLength(), Is.EqualTo(1));
        client.Reject(Inventory, new { packId, offset = 2410, snapshot = "stale" });
        client.Reject(BuildMod, new { packId, fileName, receipt = p.GetProperty("receipt") });
        client.Call("ae_write_text", new { packId, path = "zzz.txt", text = "changed" });
        client.Reject(BuildMod, new { packId, fileName, manifestSha256 });
        manifestSha256 = client.Call(Inventory, new { packId }).GetProperty("manifestSha256").GetString();
        var plan = client.Call(BuildMod, new { packId, fileName, manifestSha256 });
        var saved = client.Call(BuildMod, new { packId, fileName, manifestSha256, confirm = true, expectedSha256 = PlanHash(plan) });
        Assert.That(saved.GetProperty("verified").GetInt32(), Is.EqualTo(2412));
    }

    private void CheckProductionAssets(string game, string target, string geometry)
    {
        var packId = client.Call("ae_resolve_asset", new { path = GeneralIdle }).GetProperty("packId").GetString();
        var src = client.Call(SampleTool, new { packId, path = GeneralIdle, frame = 0 });
        var keyPath = @"mcp-tests\keys.anim";
        var keys = new[] { new { bone = 0, frame = 0, translation = new[] { 0f, 0f, 0f } },
            new { bone = 0, frame = 4, translation = new[] { 0.1f, 0f, 0f } } };
        CommitNew("ae_animation_keyframes", new { packId, path = GeneralIdle, sourceSha256 = src.GetProperty("sourceSha256"),
            targetPackId = target, targetPath = keyPath, keys, interpolate = true });
        var mid = client.Call(SampleTool, new { packId = target, path = keyPath, frame = 2 });
        Assert.That(mid.GetProperty("bones")[0].GetProperty("translation")[0].GetDouble(), Is.EqualTo(0.05).Within(1e-4));
        var files = new[] { new { packId = target, path = keyPath, fileName = "keys.anim" },
            new { packId = packId!, path = GeneralIdle, fileName = "original.anim" } };
        var batch = client.Call("ae_animation_batch_export", new { files });
        client.Call("ae_animation_batch_export", new { files, confirm = true, expectedSha256 = PlanHash(batch) });
        var games = client.Call("ae_search_assets", new { packId = game, query = "animpack", extension = ".animpack", limit = 200 });
        int large = 0;
        foreach (var item in games.GetProperty("items").EnumerateArray().Where(x => x.GetProperty("bytes").GetInt64() > 64*1024*1024))
        {
            var path = item.GetProperty("path").GetString();
            var index = client.Call(IndexTool, new { packId = game, path, limit = 1 });
            Assert.That(index.GetProperty("entryCount").GetInt32(), Is.Positive);
            ++large;
        }
        TestContext.Out.WriteLine($"Large animation packs indexed: {large}.");
        var hash = client.Call("ae_asset_info", new { packId = game, path = geometry }).GetProperty("sha256");
        var rig = @"animations\skeletons\humanoid01e.anim";
        var bones = client.Call(RigTool, new { packId = game, path = rig, limit = 3 }).GetProperty("bones");
        var rigHash = client.Call(RigTool, new { packId = game, path = rig }).GetProperty("sourceSha256");
        var spec = new object[] { new { name = "root", parentId = -1, sourceId = 0 },
            new { name = "tip", parentId = 0, sourceId = 2 }, new { name = "extension", parentId = 1, translation = new[] { 0, 1, 0 } } };
        var rebuild = new { packId = game, path = rig, sourceSha256 = rigHash, bones = spec, targetPackId = target, targetPath = "animations/skeletons/mcp_ext.anim" };
        var draft = client.Call("ae_skeleton_rebuild", rebuild);
        client.Call("ae_skeleton_rebuild", new { rebuild.packId, rebuild.path, rebuild.bones, rebuild.sourceSha256, rebuild.targetPackId,
            rebuild.targetPath, confirm = true, expectedSha256 = PlanHash(draft) });
        var rigResult = client.Call(RigTool, new { packId = target, path = rebuild.targetPath });
        Assert.That(rigResult.GetProperty("boneCount").GetInt32(), Is.EqualTo(3));
        var links = new[] { new { source = bones[1].GetProperty("name").GetString(), target = bones[2].GetProperty("name").GetString() } };
        CommitNew("ae_model_rerig", new { packId = game, path = geometry, sourceSha256 = hash, skeletonPackId = game,
            skeletonPath = rig, links, targetPackId = target, targetPath = "mcp-tests/remap.rigid_model_v2" });
    }

    private void CheckWeightTools(string tabId, string nodeId, string donor)
    {
        var sourceSha256 = client.Call(SkinTool, new { tabId, nodeId }).GetProperty("sourceSha256").GetString();
        void CheckSurface(object edit)
        {
            var p = client.Call("ae_kitbash_surface", new { tabId, nodeId, sourceSha256, edit });
            var c = client.Call("ae_kitbash_surface", new { tabId, nodeId, sourceSha256, edit, confirm = true, expectedSha256 = PlanHash(p) });
            client.Call("ae_kitbash_undo", new { tabId, undoId = EditId(c) });
        }
        CheckSurface(new { rows = new[] { new { vertexId = 0, uv = new[] { .25, .75 } } }, normals = true, tangents = true });
        CheckSurface(new { fitTo = new[] { donor }, offset = 0.001, blend = 0.1, vertexIds = new[] { 0 } });
        var packId = client.Call("ae_resolve_asset", new { path = GeneralIdle }).GetProperty("packId");
        const string timeline = "ae_kitbash_animation";
        client.Call(timeline, new { tabId, action = "load", packId, path = GeneralIdle });
        client.Call(timeline, new { tabId, action = "play" });
        var paused = client.Call(timeline, new { tabId, action = "seek", frame = 12 });
        Assert.That(paused.GetProperty("frame").GetInt32(), Is.EqualTo(12));
        client.Call("ae_kitbash_preview", new { tabId, size = 256 });
        client.Call(timeline, new { tabId, action = "stop" });
        foreach (var action in new[] { "pivot", "group", "plane", "box", "sphere", "delete" })
        {
            var added = client.Call("ae_kitbash_objects", new { tabId, nodeIds = new[] { nodeId }, action,
                confirm = true, pivot = new[] { 1, 2, 3 } });
            client.Call("ae_kitbash_undo", new { tabId, undoId = EditId(added) });
        }
        var pinPlan = client.Call("ae_kitbash_pin", new { tabId, nodeId, sourceSha256, fromNodeId = donor, vertexId = 0 });
        var pin = client.Call("ae_kitbash_pin", new { tabId, nodeId, sourceSha256, fromNodeId = donor, vertexId = 0,
            confirm = true, expectedSha256 = PlanHash(pinPlan) });
        client.Call("ae_kitbash_undo", new { tabId, undoId = EditId(pin) });
        var rows = new[] {
            new { vertexId = 0, boneIndices = new[]{1}, weights = new[]{1f} },
            new { vertexId = 1, boneIndices = new[]{2}, weights = new[]{1f} }
        };
        var plan = client.Call("ae_kitbash_weight_rows", new { tabId, nodeId, sourceSha256, rows });
        var change = client.Call("ae_kitbash_weight_rows", new { tabId, nodeId, sourceSha256, rows, confirm = true, expectedSha256 = PlanHash(plan) });
        var read = client.Call(GeometryTool, new { tabId, nodeId, limit = 2 });
        Assert.That(read.GetProperty("items")[1].GetProperty("boneIndices")[0].GetInt32(), Is.EqualTo(2));
        var fromNodeIds = new[] { donor };
        var sha = read.GetProperty("sourceSha256");
        var wrap = client.Call("ae_kitbash_skin_wrap", new { tabId, nodeId, sourceSha256 = sha, fromNodeIds });
        var result = client.Call("ae_kitbash_skin_wrap", new { tabId, nodeId, sourceSha256 = sha, fromNodeIds, confirm = true, expectedSha256 = PlanHash(wrap) });
        var painted = client.Call(GeometryTool, new { tabId, nodeId, limit = 2 });
        foreach (var field in new[] { "position", "uv", "normal" })
            Assert.That(JsonElement.DeepEquals(read.GetProperty("items")[0].GetProperty(field), painted.GetProperty("items")[0].GetProperty(field)), Is.True);
        foreach (var step in new[] { result, change }) client.Call("ae_kitbash_undo", new { tabId, undoId = EditId(step) });
        Assert.That(client.Call(SkinTool, new { tabId, nodeId }).GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
    }

    [Test, Explicit("Needs WH3 and an isolated copy under .local, never a personal project.")]
    public void LargeProjectCopyAndLods()
    {
        var dir = Path.Combine(Root, ".local", "v210", "fixture-source");
        Assert.That(Directory.Exists(dir) && !Directory.Exists(Path.Combine(dir, ".git")), Is.True);
        var data = Environment.GetEnvironmentVariable("AE_MCP_WH3_DATA")!;
        ui.Invoke(() =>
        {
            Settings.GameDirectories = [new(Game.Warhammer3, data)];
            Settings.EnableDirectPackEditing = false;
            var game = host.GetRequiredService<IPackFileContainerLoader>().CreateFromGame(PackFileContainerType.Database);
            Assert.That(Packs.AddContainer(game!), Is.Not.Null);
            var project = new SystemFolderContainer(dir, Game.Warhammer3, host.GetRequiredService<IFileSystemAccess>());
            Packs.AddContainer(project);
            Packs.SetEditablePack(project);
            var gfx = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(gfx.GraphicsDevice, gfx.Content);
        });
        var packId = client.Call("ae_status").GetProperty("editablePackId").GetString();
        var review = client.Call(Inventory, new { packId, limit = 1 });
        var total = review.GetProperty("total").GetInt32();
        Assert.That(total, Is.GreaterThan(128));
        Assert.That(review.GetProperty("bytes").GetInt64(), Is.GreaterThan(128L*1024*1024));
        Assert.That(review.GetProperty("modelCount").GetInt32(), Is.GreaterThan(16));
        TestContext.Out.WriteLine($"Large project review: {review}");
        var fileName = "full.pack";
        var manifestSha256 = review.GetProperty("manifestSha256").GetString();
        var allowDependencyIssues = !review.GetProperty("ready").GetBoolean();
        {
            var plan = client.Call(BuildMod, new { packId, fileName, manifestSha256, allowDependencyIssues });
            var saved = client.Call(BuildMod, new { packId, fileName, manifestSha256, allowDependencyIssues, confirm = true, expectedSha256 = PlanHash(plan) });
            Assert.That(saved.GetProperty("verified").GetInt32(), Is.EqualTo(total));
            TestContext.Out.WriteLine($"Reopened {total} assets, {saved.GetProperty("bytes")} bytes, {saved.GetProperty("sha256")}.");
        }
        foreach (var suffix in new[] { ".anm.meta", ".snd.meta" })
        {
            var item = client.Call("ae_search_assets", new { packId, extension = suffix, limit = 1 }).GetProperty("items")[0];
            var tags = client.Call("ae_meta_inspect", new { packId, path = item.GetProperty("path") });
            TestContext.Out.WriteLine($"META {suffix} with {tags.GetProperty("total")} events, {tags.GetProperty("unknown")} opaque.");
            Assert.That(tags.GetProperty("total").GetInt32(), Is.Positive);
        }
        var output = Directory.CreateDirectory(Path.Combine(exchange, "new-models")).FullName;
        ui.Invoke(() =>
        {
            var dest = new SystemFolderContainer(output, Game.Warhammer3, host.GetRequiredService<IFileSystemAccess>());
            Packs.AddContainer(dest);
            Packs.SetEditablePack(dest);
        });
        var target = client.Call("ae_status").GetProperty("editablePackId").GetString();
        foreach (var (path, generate) in new[] { (@"@szy\gi1b_yj\gi1b_yj.rigid_model_v2", false), (@"@szy\cth_yangjian\cth_yj_human.rigid_model_v2", true) })
        {
            var tabId = client.Call("ae_open_asset", new { packId, path, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
            try
            {
                var scene = client.Call("ae_kitbash_scene", new { tabId, limit = 200 });
                if (generate)
                {
                    var nodeIds = MeshIds(scene, false);
                    var levels = client.Call("ae_kitbash_generate_lods", new { tabId, nodeIds, confirm = true });
                    Assert.That(levels.GetProperty("levels").GetArrayLength(), Is.EqualTo(3));
                }
                var destination = "export/" + Path.ChangeExtension(Path.GetFileName(path), ".wsmodel");
                var plan = client.Call("ae_kitbash_save_model", new { tabId, packId = target, path = destination });
                var result = client.Call("ae_kitbash_save_model", new { tabId, packId = target, path = destination, confirm = true, expectedSha256 = PlanHash(plan) });
                var copy = ModelFactory.Create().Load(File.ReadAllBytes(Path.Combine(output, Path.ChangeExtension(destination, ".rigid_model_v2"))));
                Assert.That(copy.ModelList.Length, Is.EqualTo(4));
                long vertices = copy.ModelList.SelectMany(l => l).Sum(m => (long)m.Mesh.VertexList.Length);
                if (!generate) Assert.That(vertices, Is.GreaterThan(500000));
                TestContext.Out.WriteLine($"Verified four LODs, {vertices} vertices: {path}.");
            }
            finally { CloseFixtureModel(); }
        }
    }

    [TestCase("prefabs/scene.bmd", "/VfxInfos/0/VfxString", "vfx/changed.xml")]
    [TestCase("music/campaign_music.dat", "/StringConstants/0", "music_b_test_v2")]
    [TestCase("campaign/sets.bin", "/SkeletonName", "humanoid01e")]
    [TestCase("audio/music.mproj", "/Music/Title", "Theme B")]
    [TestCase("audio/events.aproj", "/SoundBanks/0/Event", "Play_B")]
    [TestCase("vfx/test.xml", "/children/0/attributes/curve", "spline")]
    [TestCase("variant/material.xml.material", "/children/0/children/0/text", "new")]
    public void StructuredRoundTrips(string path, string pointer, string value)
    {
        var packId = NewPack();
        var bytes = Path.GetExtension(path) switch
        {
            ".bmd" => SceneFixture(),
            ".dat" => Shared.GameFormats.MusicDat.MusicDatParser.Write(new() { Version = 1, StringConstants = ["music_b_test"] }),
            ".bin" => Shared.GameFormats.AnimationPack.CampaignAnimationBinLoader.Write(new() { Version = 3, SkeletonName = "humanoid01" }, "sets.bin"),
            ".mproj" => """{"Music":{"Title":"Theme A"}}"""u8.ToArray(),
            ".aproj" => """{"SoundBanks":[{"Event":"Play_A"}]}"""u8.ToArray(),
            ".xml" => """<effect><key curve="linear"/></effect>"""u8.ToArray(),
            _ => "<material><shader>old</shader></material>"u8.ToArray()
        };
        ImportFixture(packId, path, bytes);
        var src = client.Call("ae_data_inspect", new { packId, path, pointer });
        var targetPath = "edited/" + path;
        var changes = new[] { new { pointer, value } };
        CommitNew("ae_data_edit", new { packId, path, targetPackId = packId, targetPath,
            sourceSha256 = src.GetProperty("sourceSha256"), changes });
        var dst = client.Call("ae_data_inspect", new { packId, path = targetPath, pointer });
        Assert.That(dst.GetProperty("value").GetString(), Is.EqualTo(value));
    }

    [Test]
    public void LocalGitRequiresGitManager()
    {
        if (client.Call("ae_list_plugins").GetProperty("plugins").EnumerateArray()
            .Any(p => p.GetProperty("id").GetString()=="git-manager" && p.GetProperty("status").GetString()=="Loaded"))
            Assert.Ignore("This check requires a host without Git Manager.");
        var folder = Directory.CreateDirectory(Path.Combine(exchange,"without-git-manager"));
        Assert.That(client.Reject("ae_git_action", new { action="init", repository=folder.Name }),
            Does.Contain("Git Manager"));
        Assert.That(Directory.Exists(Path.Combine(folder.FullName,".git")), Is.False);
        Assert.That(client.Reject("ae_git_status", new {}), Does.Contain("Git Manager"));
    }

    [Test, Explicit("Use isolated copies of BetterUI, BlenderControls and GitManager")]
    public void PeerPlugins()
    {
        var uiPlan = client.Call("ae_plugin_configure", new { pluginId = "better-ui", values = new { FontScale = 115 } });
        Assert.That(uiPlan.GetProperty("plan").GetProperty("after").GetProperty("FontScale").GetString(), Is.EqualTo("115"));
        var model = client.Call("ae_plugin_configure", new { pluginId = "blender-controls", values = new { EnableNavigation = false } });
        Assert.That(model.GetProperty("plan").GetProperty("after").GetProperty("EnableNavigation").GetString(), Is.EqualTo("False"));
        client.Reject("ae_plugin_configure", new { pluginId = "asset-editor-mcp", enabled = false });
        var git = client.Call("ae_git_status");
        Assert.That(git.TryGetProperty("Ready", out _) || git.TryGetProperty("ready", out _), Is.True);
    }

    [Test]
    public void PackReportScansDecodedAssets()
    {
        var packId = NewPack();
        ImportFixture(packId, "text/one.txt", "matrix test"u8.ToArray());
        ImportFixture(packId, "text/two.txt", System.Text.Encoding.Unicode.GetBytes("matrix test"));
        var result = client.Call("ae_pack_report", new { packId, text = "matrix", extension = ".txt", limit = 1 });
        Assert.That(result.GetProperty("matches").GetInt32(), Is.EqualTo(2));
        Assert.That(result.GetProperty("nextOffset").GetInt32(), Is.EqualTo(1));
    }

    [Test]
    public void CscChannelKey()
    {
        var packId = NewPack();
        const string path = "scenes/animated.csc";
        var empty = CscFixture();
        var data = ui.Invoke(() =>
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetType("Editors.CscEditor.Data.CscScene") != null);
            Type T(string n) => asm.GetType("Editors.CscEditor.Data." + n)!;
            var scene = T("CscScene").GetMethod("Load")!.Invoke(null, [empty])!;
            var model = T("CscElementFactory").GetMethod("Create")!.Invoke(null,
                [scene, Enum.Parse(T("CscElementKind"), "Model"), "test.rigid_model_v2"])!;
            var group = model.GetType().GetProperty("Position")!.GetValue(model)!;
            var channels = (System.Collections.IList)group.GetType().GetProperty("Channels")!.GetValue(group)!;
            var ch = channels[0]!;
            var add = ch.GetType().GetMethod("AddKeyframe")!;
            add.Invoke(ch, [0f, 0f]);
            add.Invoke(ch, [1f, 1f]);
            T("CscScene").GetMethod("AddElement")!.Invoke(scene, [model, null]);
            return (byte[])T("CscSceneWriter").GetMethod("Write")!.Invoke(null, [scene])!;
        });
        ImportFixture(packId, path, data);
        const string pointer = "/Elements/0/Position/0/Keys/1/Value";
        var item = client.Call("ae_data_inspect", new { packId, path, pointer });
        var changes = new[] { new { pointer, value = .25 } };
        var targetPath = "scenes/changed.csc";
        CommitNew("ae_data_edit", new { packId, path, sourceSha256 = item.GetProperty("sourceSha256"), changes, targetPackId = packId, targetPath });
        var changed = client.Call("ae_data_inspect", new { packId, path = targetPath, pointer });
        Assert.That(changed.GetProperty("value").GetSingle(), Is.EqualTo(.25f));
    }

    [Test, Explicit("Run in a host launched with AE_MCP_TEST_NO_EXCHANGE=1")]
    public void IsolatedExchangeFolder()
    {
        Assert.That(Environment.GetEnvironmentVariable("AE_MCP_TEST_NO_EXCHANGE"), Is.EqualTo("1"));
        Assert.That(client.Reject("ae_plugin_configure", new { pluginId = "asset-editor-mcp", isolated = true }),
            Does.Contain("ae_exchange_prepare"));
        var plan = client.Call("ae_exchange_prepare");
        Assert.That(plan.GetProperty("configured").GetBoolean(), Is.False);
        var done = client.Call("ae_exchange_prepare", new { confirm = true });
        Assert.That(done.GetProperty("created").GetBoolean(), Is.True);
        var path = done.GetProperty("path").GetString();
        Assert.That(Directory.Exists(path), Is.True);
        Assert.That(client.Call("ae_status").GetProperty("exchangeFolder").GetString(), Is.EqualTo(path));
        var isolated = client.Call("ae_plugin_configure", new { pluginId = "asset-editor-mcp", isolated = true });
        Assert.That(isolated.GetProperty("plan").GetProperty("isolated").GetBoolean(), Is.True);
        using var other = new StdioClient(Plugin);
        Assert.That(other.Call("ae_exchange_prepare").GetProperty("configured").GetBoolean(), Is.False);
    }

    [Test]
    public void WorkflowManyDataSteps()
    {
        var packId = NewPack();
        const string path = "audio/example.mproj";
        ImportFixture(packId, path, """{"Music":{"Title":"First"}}"""u8.ToArray());
        var sourceSha256 = client.Call("ae_asset_info", new { packId, path }).GetProperty("sha256");
        var steps = Enumerable.Range(0, 140).Select(i => new { tool = "ae_data_edit", packId, path, sourceSha256,
            targetPath = $"music/copy{i:D3}.mproj", options = new { changes = new[] { new { pointer = "/Music/Title", value = $"New {i}" } } } }).ToArray();
        var draft = client.Call(Workflow, new { targetPackId = packId, steps });
        Assert.That(draft.GetProperty("nextOffset").GetInt32(), Is.EqualTo(128));
        var done = client.Call(Workflow, new { targetPackId = packId, steps, offset = 128, confirm = true, expectedSha256 = PlanHash(draft) });
        Assert.That(done.GetProperty("completedCount").GetInt32(), Is.EqualTo(140));
        Assert.That(done.GetProperty("steps").GetArrayLength(), Is.EqualTo(12));
    }
}
