using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Shared.GameFormats.Bmd;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string BmdRead = "ae_bmd_inspect", BmdMove = "ae_bmd_move", CscRead = "ae_csc_inspect", CscEdit = "ae_csc_edit";

    private byte[] CscFixture() => ui.Invoke(() =>
    {
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a =>
            a.GetType("Editors.CscEditor.Data.CscScene")).First(t => t != null)!;
        return (byte[])type.GetMethod("CreateEmpty")!.Invoke(null, [123u])!;
    });

    private static void CheckGameScenes(Func<string, object, JsonElement> call, string packId, string targetPackId)
    {
        foreach (var (path, targetPath, info, edit) in new[]
        {
            ("prefabs/bloodfall_01.bmd", "prefabs/mcp.bmd", BmdRead, BmdMove),
            ("composite_scene/campaign_advice_settlement_marker.csc", "scenes/mcp.csc", CscRead, CscEdit)
        })
        {
            var csc = info == CscRead;
            if (csc)
            {
                var key = call("ae_data_inspect", new { packId, path, pointer = "/Elements/0" });
                TestContext.Out.WriteLine($"CSC fields {key.GetProperty("items")}");
                var channel = call("ae_data_inspect", new { packId, path, pointer = "/Elements/0/Position/0/Keys" });
                var pointer = channel.GetProperty("total").GetInt32() > 0 ? "/Elements/0/Position/0/Keys/0/Value" : "/Elements/0/Position/0/Header";
                TestContext.Out.WriteLine($"Editing {pointer}");
                var changes = new[] { new { pointer = "/Elements/0/End", value = 4.5 }, new { pointer, value = .125 } };
                var draft = call("ae_data_edit", new { packId, path, sourceSha256 = key.GetProperty("sourceSha256"),
                    changes, targetPackId, targetPath = "scenes/timing.csc" });
                call("ae_data_edit", new { packId, path, sourceSha256 = key.GetProperty("sourceSha256"),
                    changes, targetPackId, targetPath = "scenes/timing.csc", confirm = true, expectedSha256 = PlanHash(draft) });
            }
            var scene = call(info, new { packId, path, limit = 10 });
            Assert.That(scene.GetProperty("total").GetInt32(), Is.Positive);
            var sourceSha256 = scene.GetProperty("sourceSha256").GetString();
            var first = scene.GetProperty("items")[0];
            var args = new Dictionary<string, object?> { ["packId"] = packId, ["path"] = path,
                ["targetPackId"] = targetPackId, ["targetPath"] = targetPath, ["sourceSha256"] = sourceSha256 };
            var position = (csc ? scene.GetProperty("focusPoint") : first.GetProperty("position")).Deserialize<float[]>()!;
            position[0] += .25f;
            args[csc ? "focusPoint" : "position"] = position;
            if (!csc)
            {
                args["kind"] = first.GetProperty("kind");
                args["index"] = first.GetProperty("index");
            }
            TestContext.Out.WriteLine($"Scene {path} v{scene.GetProperty("version")}, {scene.GetProperty("total")} items. {first}");
            var plan = call(edit, args);
            args["confirm"] = true;
            args["expectedSha256"] = PlanHash(plan);
            var stored = call(edit, args);
            var changed = call(info, new { packId = targetPackId, path = targetPath });
            Assert.That(changed.GetProperty("sourceSha256").GetString(), Is.EqualTo(stored.GetProperty("written").GetProperty("sha256").GetString()));
            Assert.That((csc ? changed.GetProperty("focusPoint") : changed.GetProperty("items")[0].GetProperty("position")).Deserialize<float[]>(), Is.EqualTo(position));

        }
    }

    // Build a mixed prefab from the same public defaults as AE's Add menu. No game assets needed.
    private byte[] SceneFixture(bool includeAll = false) => ui.Invoke(() =>
    {
        var factory = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("Editors.BmdEditor.Services.BmdElementFactory")).First(t => t != null)!;
        T Create<T>(string method, params object[] args) => (T)factory.GetMethod(method)!.Invoke(null, args)!;
        var scene = Create<BmdFile>("CreateEmptyPrefab");
        var transform = Matrix.CreateRotationY(.4f) * Matrix.CreateTranslation(2, 3, -4);
        var prop = Create<PropInfo>("CreateProp", "assets/test.rigid_model_v2", false);
        prop.Transform = transform;
        scene.PropInfos.Add(prop);
        scene.VfxInfos.Add(Create<VfxInfo>("CreateVfx", "vfx/mist.xml"));
        scene.CscInfos.Add(Create<CscInfo>("CreateCsc", "scenes/test.csc"));
        scene.PointLights.Add(Create<PointLightInfo>("CreatePointLight"));
        scene.Sounds.Add(Create<SoundInfo>("CreateSound", "scene_ambience"));
        if (includeAll)
        {
            scene.BmdInfos.Add(new BmdInfo { Version = 1, BmdString = "prefabs/child.bmd", Transform = transform });
            scene.SpotLights.Add(Create<SpotLightInfo>("CreateSpotLight"));
        }
        var bytes = BmdWriter.Write(scene);
        var restored = BmdParser.Parse(bytes);
        Assert.That(restored.Header.FastBinVersion, Is.EqualTo(27));
        Assert.That(restored.PropInfos.Single().Transform, Is.EqualTo(transform));
        Assert.That(restored.VfxInfos.Single().VfxString, Is.EqualTo("vfx/mist.xml"));
        Assert.That(restored.CscInfos.Single().SceneFile, Is.EqualTo("scenes/test.csc"));
        Assert.That(restored.PointLights, Has.Count.EqualTo(1));
        Assert.That(restored.Sounds, Has.Count.EqualTo(1));
        Assert.That(BmdWriter.Write(restored), Is.EqualTo(bytes));
        return bytes;
    });

    [Test]
    public void BattleMapNamesNestedPrefabsAndSpotlights()
    {
        var packId = NewPack();
        const string path = "terrain/tiles/battle/map_bmd.bin";
        var bytes = SceneFixture(includeAll: true);
        ImportFixture(packId, path, bytes);
        var info = client.Call(BmdRead, new { packId, path });
        var sourceSha256 = info.GetProperty("sourceSha256");
        Assert.That(info.GetProperty("total").GetInt32(), Is.EqualTo(7));
        var position = new[] { 8.25f, 2, -3 };
        foreach (var kind in new[] { "prefab", "spotLight" })
        {
            var targetPath = $"terrain/tiles/battle/{kind}_bmd.bin";
            client.Reject(BmdMove, new { packId, path, kind, position, sourceSha256, index = 0,
                targetPackId = packId, targetPath = "other.bin" });
            CommitNew(BmdMove, new { packId, path, kind, position, sourceSha256, index = 0, targetPackId = packId, targetPath });
            var row = client.Call(BmdRead, new { packId, path = targetPath, kind }).GetProperty("items")[0];
            Assert.That(row.GetProperty("position").Deserialize<float[]>(), Is.EqualTo(position));
            if (kind == "prefab") Assert.That(row.GetProperty("reference").GetString(), Is.EqualTo("prefabs/child.bmd"));
        }
        bytes[8] = 4;
        ImportFixture(packId, "prefabs/legacy.bmd", bytes);
        client.Reject(BmdRead, new { packId, path = "prefabs/legacy.bmd" });
    }

    [Test]
    public void BmdMovePreservesTransformAndOtherObjects()
    {
        var packId = NewPack();
        const string path = "prefabs/a.bmd", targetPath = "prefabs/b.bmd";
        var bytes = SceneFixture();
        ImportFixture(packId, path, bytes);
        var summary = client.Call(BmdRead, new { packId, path, limit = 2 });
        Assert.That(summary.GetProperty("total").GetInt32(), Is.EqualTo(5));
        Assert.That(summary.GetProperty("nextOffset").GetInt32(), Is.EqualTo(2));
        var sourceSha256 = summary.GetProperty("sourceSha256").GetString();
        var position = new[] { 0f, 1.25f, -2 };
        foreach (var kind in new[] { "sound", "bad" })
            client.Reject(BmdMove, new { packId, path, kind, index = 0, position, sourceSha256, targetPackId = packId, targetPath });
        client.Reject(BmdMove, new { packId, path, kind = "prop", index = 0, position, sourceSha256 = "stale", targetPackId = packId, targetPath });
        client.Reject(BmdMove, new { packId, path, kind = "prop", index = 0, position = new[] { 1f }, sourceSha256, targetPackId = packId, targetPath });
        client.Reject(BmdMove, new { packId, path, kind = "prop", index = 1, position, sourceSha256, targetPackId = packId, targetPath });
        foreach (var kind in new[] { "prop", "vfx", "csc", "pointLight" })
        {
            var copy = $"prefabs/{kind}.bmd";
            CommitNew(BmdMove, new { packId, path, kind, index = 0, position, sourceSha256, targetPackId = packId, targetPath = copy });
            var result = client.Call(BmdRead, new { packId, path = copy, kind });
            Assert.That(result.GetProperty("items")[0].GetProperty("position").Deserialize<float[]>(), Is.EqualTo(position));
            if (kind != "prop") continue;
            const string fileName = "moved.bmd";
            client.Call("ae_export_asset", new { packId, path = copy, fileName });
            var saved = BmdParser.Parse(File.ReadAllBytes(Path.Combine(exchange, fileName)));
            Assert.That(saved.PropInfos.Single().Transform, Is.EqualTo(Matrix.CreateRotationY(.4f) * Matrix.CreateTranslation(0, 1.25f, -2)));
            saved.PropInfos.Single().Transform = BmdParser.Parse(bytes).PropInfos.Single().Transform;
            Assert.That(BmdWriter.Write(saved), Is.EqualTo(bytes));
        }
        Assert.That(client.Call(BmdRead, new { packId, path }).GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
    }

    [Test]
    public void CscPatchPreservesTablesAndChecksSource()
    {
        var packId = NewPack();
        const string path = "scenes/start.csc", targetPath = "scenes/end.csc";
        var original = CscFixture();
        ImportFixture(packId, path, original);
        var tree = client.Call("ae_data_inspect", new { packId, path, pointer = "/Elements" });
        Assert.That(tree.GetProperty("total").GetInt32(), Is.GreaterThanOrEqualTo(0));
        var scene = client.Call(CscRead, new { packId, path });
        var sourceSha256 = scene.GetProperty("sourceSha256").GetString();
        client.Reject(CscEdit, new { packId, path, duration = -1, sourceSha256, targetPackId = packId, targetPath });
        client.Reject(CscEdit, new { packId, path, duration = 7, sourceSha256 = "old", targetPackId = packId, targetPath });
        var focusPoint = new[] { 7f, -1, 3 };
        CommitNew(CscEdit, new { packId, path, duration = 7, focusPoint, sourceSha256, targetPackId = packId, targetPath });
        var edited = client.Call(CscRead, new { packId, path = targetPath });
        Assert.That(edited.GetProperty("duration").GetSingle(), Is.EqualTo(7));
        Assert.That(edited.GetProperty("focusPoint").Deserialize<float[]>(), Is.EqualTo(focusPoint));
        var reverted = CommitNew(CscEdit, new { packId, path = targetPath, targetPackId = packId, targetPath = "scenes/reverted.csc",
            duration = scene.GetProperty("duration"), focusPoint = scene.GetProperty("focusPoint"), sourceSha256 = edited.GetProperty("sourceSha256") });
        Assert.That(reverted.GetProperty("written").GetProperty("sha256").GetString(), Is.EqualTo(sourceSha256));
        BitConverter.GetBytes(int.MaxValue).CopyTo(original, 12);
        ImportFixture(packId, "scenes/bad.csc", original);
        client.Reject(CscRead, new { packId, path = "scenes/bad.csc" });
    }

    [Test]
    public void PackCopyPreservesMixedSceneBytesAndEditorRegistration()
    {
        var packId = NewPack();
        const string path = "prefabs/fixture.bmd", targetPath = "prefabs/second.bmd";
        var original = SceneFixture();
        ImportFixture(packId, path, original);
        var ids = client.Call("ae_asset_info", new { packId, path }).GetProperty("editorIds");
        Assert.That(ids.EnumerateArray().Select(id => id.GetString()), Does.Contain("BMD_Editor"));
        var files = new[] { new { packId, path, targetPath } };
        var draft = client.Call(CopyBatch, new { targetPackId = packId, files });
        var saved = client.Call(CopyBatch, new { targetPackId = packId, files, confirm = true, expectedSha256 = PlanHash(draft) });
        var receipt = saved.GetProperty("receipt");
        Assert.That(client.Call(VerifyBatch, new { packId, receipt }).GetProperty("complete").GetBoolean(), Is.True);
        const string fileName = "check-scene.bmd";
        client.Call("ae_export_asset", new { packId, path = targetPath, fileName });
        var actual = File.ReadAllBytes(Path.Combine(exchange, fileName));
        Assert.That(actual, Is.EqualTo(original));
        TestContext.Out.WriteLine($"Scene baseline: {actual.Length} bytes, v27 mixed prefab roundtrip exact.");
    }
}
