using System.IO;
using System.Text.Json;
using GameWorld.Core.Rendering;
using GameWorld.Core.WpfWindow;
using Microsoft.Extensions.DependencyInjection;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string ModelPath = @"variantmeshes\wh_variantmodels\mcp_test\general.wsmodel";
    private sealed record ModelCopy(JsonElement Plan, JsonElement Preview, string Texture, bool Alpha, int Part,
        JsonElement[] DistantViews, string VariantSha256, OutfitCopy Outfit);

    private static JsonElement[] DistantViews(Func<string, object, JsonElement> call, string? tabId, bool bodyOnly = false)
    {
        var views = Enumerable.Range(1, 3).Select(lod => call("ae_kitbash_preview",
            new { tabId, lod, size = 512, center = new[] { 0, 1.03f, 0 }, distance = 3 })).ToArray();
        Assert.That(views.Select(x => x.GetProperty("triangles").GetInt32()), Is.Ordered.Descending);
        Assert.That(views.Select(x => x.GetProperty("visibleMeshes").GetInt32()),
            Is.EqualTo(bodyOnly ? new[] { 2, 1, 1 } : new[] { 4, 3, 3 }));
        TestContext.Out.WriteLine($"Distant triangles: {string.Join(", ", views.Select(x => x.GetProperty("triangles").GetInt32()))}");
        return views;
    }

    private ModelCopy CheckMaterialExport(Func<string, object, JsonElement> call, string tabId, string packId,
        JsonElement baseline, JsonElement reset, Func<JsonElement> view)
    {
        JsonElement Inspect(string id) => call("ae_kitbash_material", new { tabId, nodeId = id });
        var parts = MeshIds(baseline, false);
        var part = Enumerable.Range(0, parts.Length).MaxBy(i => baseline.GetProperty("items").EnumerateArray()
            .Single(n => n.GetProperty("nodeId").GetString() == parts[i]).GetProperty("mesh").GetProperty("vertices").GetInt32());
        var nodeIds = new[] { parts[part] };
        var head = MeshIds(baseline, true)[0];
        var original = Inspect(parts[part]);
        var beforeSync = DistantViews(call, tabId);
        var reference = Inspect(head);
        Assert.That(reference.GetProperty("reference").GetBoolean(), Is.True);
        var texture = reference.GetProperty("textures").GetProperty("BaseColour").GetProperty("path").GetString()!;
        TestContext.Out.WriteLine($"Editing body part {part}, {original.GetProperty("source")}, texture {texture}");
        var useAlpha = !original.GetProperty("useAlpha").GetBoolean();
        client.Reject("ae_kitbash_set_material", new { tabId, nodeIds, useAlpha, textures = new { BaseColour = "missing.dds" } });
        client.Reject("ae_kitbash_set_material", new { tabId, nodeIds, useAlpha, textures = new { BaseColour = "../bad.dds" } });
        Assert.That(Inspect(parts[part]).GetRawText(), Is.EqualTo(original.GetRawText()));
        var edit = call("ae_kitbash_set_material", new { tabId, nodeIds, useAlpha, textures = new { BaseColour = texture } });
        Assert.That(Inspect(parts[part]).GetProperty("useAlpha").GetBoolean(), Is.EqualTo(useAlpha));
        Assert.That(DifferentPixels(reset, view()), Is.GreaterThan(1000));
        call("ae_kitbash_undo", new { tabId, undoId = edit.GetProperty("undoId").GetString() });
        var baseColour = original.GetProperty("textures").GetProperty("BaseColour").GetProperty("path").GetString()!;
        var game = call("ae_resolve_asset", new { path = baseColour }).GetProperty("packId").GetString();
        CheckGameTexture(call, game!, baseColour, packId);
        texture = @"variantmeshes\wh_variantmodels\mcp_test\body.dds";
        call("ae_copy_asset", new { packId = game, path = baseColour, targetPackId = packId, targetPath = texture });
        useAlpha = original.GetProperty("useAlpha").GetBoolean();
        edit = call("ae_kitbash_set_material", new { tabId, nodeIds, textures = new { BaseColour = texture } });
        var sourceNodeId = parts[part];
        var slots = new[] { "BaseColour" };
        var syncPlan = call("ae_kitbash_sync_material", new { tabId, sourceNodeId, slots });
        var matches = syncPlan.GetProperty("items").EnumerateArray().ToArray();
        Assert.That(matches.Select(m => m.GetProperty("match").GetString()), Is.EqualTo(new[] { "material", "material", "material" }));
        Assert.That(matches.Select(m => m.GetProperty("lod").GetInt32()), Is.EqualTo(new[] { 1, 2, 3 }));
        client.Reject("ae_kitbash_sync_material", new { tabId, sourceNodeId, slots, confirm = true, expectedSha256 = "stale" });
        var sync = call("ae_kitbash_sync_material", new { tabId, sourceNodeId, slots, confirm = true,
            expectedSha256 = syncPlan.GetProperty("planSha256").GetString() });
        foreach (var match in matches)
            Assert.That(Inspect(match.GetProperty("nodeId").GetString()!).GetProperty("textures").GetProperty("BaseColour")
                .GetProperty("path").GetString()!.Replace('/', '\\'), Is.EqualTo(texture).IgnoreCase);
        var rendered = view();
        var distant = DistantViews(call, tabId);
        TestContext.Out.WriteLine("Original DDS vs. local copy, LOD 0 to 3:");
        Assert.That(DifferentPixels(reset, rendered), Is.LessThan(500));
        for (var i = 0; i < distant.Length; i++)
            Assert.That(DifferentPixels(beforeSync[i], distant[i]), Is.LessThan(500));
        var path = ModelPath;
        client.Reject("ae_kitbash_save_model", new { tabId, packId, path = "general.rigid_model_v2" });
        var plan = call("ae_kitbash_save_model", new { tabId, packId, path });
        TestContext.Out.WriteLine($"Preflight dependencies: {plan.GetProperty("dependencies")}");
        Assert.That(plan.GetProperty("dependencies").GetProperty("ready").GetBoolean(), Is.True);
        var expectedSha256 = plan.GetProperty("planSha256").GetString();
        var outputs = plan.GetProperty("files").EnumerateArray().ToArray();
        Assert.That(outputs, Has.Length.EqualTo(6));
        Assert.That(plan.GetProperty("reusedMaterials").GetArrayLength(), Is.Positive);
        client.Reject("ae_kitbash_save_model", new { tabId, packId, path, confirm = true });
        foreach (var item in outputs)
            Assert.That(File.Exists(Path.Combine(exchange, "wh3-project", item.GetProperty("path").GetString()!)), Is.False);
        var saved = call("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 });
        Assert.That(saved.GetProperty("savedToFolder").GetBoolean(), Is.True);
        Assert.That(saved.GetProperty("sourceTabModified").GetBoolean(), Is.True);
        CheckInstalledGlb(call, packId, path);
        client.Reject("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 });
        Assert.That(DifferentPixels(rendered, view()), Is.LessThan(500));
        var variantSha256 = SaveInstalledVariant(call, packId, tabId);
        var outfit = CheckInstalledNestedChoices(call, tabId, packId);
        const string fileName = "wh3-mcp-model.pack";
        client.Reject("ae_save_pack", new { packId, fileName, confirm = true });
        var check = call("ae_check_model_dependencies", new { packId, path, issuesOnly = true });
        Assert.That(check.GetProperty("items").GetArrayLength(), Is.Zero, check.GetRawText());
        var archive = call("ae_save_pack", new { packId, fileName, confirm = true, packFilesOnly = true, modelPaths = new[] { path, VariantPath, OutfitPath } });
        Assert.That(archive.GetProperty("checkedModels").GetArrayLength(), Is.EqualTo(3));
        Assert.That(archive.GetProperty("excludedUnsavedTabs").GetBoolean(), Is.True);
        call("ae_kitbash_undo", new { tabId, undoId = sync.GetProperty("undoId").GetString() });
        call("ae_kitbash_undo", new { tabId, undoId = edit.GetProperty("undoId").GetString() });
        Assert.That(Inspect(parts[part]).GetRawText(), Is.EqualTo(original.GetRawText()));
        Assert.That(Inspect(head).GetRawText(), Is.EqualTo(reference.GetRawText()));
        Assert.That(DifferentPixels(reset, view()), Is.LessThan(500));
        return new(plan, rendered, texture, useAlpha, part, distant, variantSha256, outfit);
    }

    private void CheckPackedModel(Func<string, object, JsonElement> call, ModelCopy copy, JsonElement source)
    {
        var pack = call("ae_load_pack", new { fileName = "wh3-mcp-model.pack" });
        var packId = pack.GetProperty("packId").GetString()!;
        Assert.That(pack.GetProperty("isReadOnly").GetBoolean(), Is.True);
        CheckPackedVariant(call, packId, copy.VariantSha256);
        Assert.That(call("ae_resolve_asset", new { path = copy.Texture }).GetProperty("packId").GetString(), Is.EqualTo(packId));
        foreach (var entry in copy.Plan.GetProperty("files").EnumerateArray())
        {
            var path = entry.GetProperty("path").GetString();
            var info = call("ae_asset_info", new { packId, path });
            Assert.That(info.GetProperty("sha256").GetString(), Is.EqualTo(entry.GetProperty("sha256").GetString()));
        }
        var model = call("ae_inspect_asset", new { packId, path = ModelPath });
        var scan = call("ae_check_model_dependencies", new { packId, path = ModelPath });
        Assert.That(scan.GetProperty("summary").GetProperty("ready").GetBoolean(), Is.True, scan.GetRawText());
        TestContext.Out.WriteLine($"Pack dependencies: {scan.GetProperty("summary")}");
        var rmv = call("ae_inspect_asset", new { packId, path = model.GetProperty("geometryPath").GetString() });
        var lods = rmv.GetProperty("lods").EnumerateArray().ToArray();
        var original = source.GetProperty("lods").EnumerateArray().ToArray();
        Assert.That(lods.Length, Is.EqualTo(original.Length));
        Assert.That(rmv.GetProperty("skeletonName").GetString(), Is.EqualTo(source.GetProperty("skeletonName").GetString()));
        Assert.That(rmv.GetProperty("version").GetString(), Is.EqualTo(source.GetProperty("version").GetString()));
        for (var i = 0; i < lods.Length; i++)
        {
            Assert.That(lods[i].GetProperty("meshCount").GetInt32(), Is.EqualTo(original[i].GetProperty("meshCount").GetInt32() + 2));
            foreach (var field in new[] { "lodCameraDistance", "qualityLvl" })
                Assert.That(lods[i].GetProperty(field).GetRawText(), Is.EqualTo(original[i].GetProperty(field).GetRawText()));
        }
        Assert.That(model.GetProperty("materialList").GetArrayLength(), Is.EqualTo(lods.Sum(l => l.GetProperty("meshCount").GetInt32())));
        var tabId = call("ae_open_asset", new { packId, path = ModelPath, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
        try
        {
            var scene = call("ae_kitbash_scene", new { tabId });
            Assert.That(MeshIds(scene, true), Is.Empty);
            CheckPackedOutfit(call, packId, tabId!, copy.Outfit);
            var variant = call("ae_vmd_preview", new { packId, tabId, path = VariantPath, size = 640, animationPath = GeneralIdle });
            TestContext.Out.WriteLine($"Reopened VMD preview: {variant.GetProperty("composition")}");
            Assert.That(variant.GetProperty("composition").GetProperty("rendered").GetArrayLength(), Is.EqualTo(2));
            var farVariant = call("ae_vmd_preview", new { packId, tabId, path = VariantPath, size = 640, lod = 3, animationPath = GeneralIdle,
                center = variant.GetProperty("center").Deserialize<float[]>(), distance = variant.GetProperty("distance").GetSingle() });
            Assert.That(farVariant.GetProperty("triangles").GetInt32(), Is.LessThan(variant.GetProperty("triangles").GetInt32()));
            var levels = scene.GetProperty("items").EnumerateArray().Where(n => n.TryGetProperty("mesh", out _))
                .GroupBy(n => n.GetProperty("mesh").GetProperty("lod").GetInt32()).ToArray();
            Assert.That(levels, Has.Length.EqualTo(4));
            foreach (var level in levels)
            {
                var nodeId = level.ElementAt(copy.Part).GetProperty("nodeId").GetString();
                var material = call("ae_kitbash_material", new { tabId, nodeId });
                Assert.That(material.GetProperty("useAlpha").GetBoolean(), Is.EqualTo(copy.Alpha));
                var color = material.GetProperty("textures").GetProperty("BaseColour");
                Assert.That(color.GetProperty("resolved").GetBoolean(), Is.True);
                Assert.That(color.GetProperty("path").GetString()!.Replace('/', '\\'), Is.EqualTo(copy.Texture.Replace('/', '\\')).IgnoreCase);
            }
            var preview = call("ae_kitbash_preview", new { tabId, size = 640, center = new[] { 0, 1.03f, 0 }, distance = 3, lod = 0 });
            Assert.That(DifferentPixels(copy.Preview, preview), Is.LessThan(1000));
            var views = DistantViews(call, tabId);
            for (var i = 0; i < views.Length; i++)
            {
                Assert.That(views[i].GetProperty("triangles").GetInt32(), Is.EqualTo(copy.DistantViews[i].GetProperty("triangles").GetInt32()));
                Assert.That(DifferentPixels(copy.DistantViews[i], views[i]), Is.LessThan(1000));
            }
            TestContext.Out.WriteLine($"Reopened WSModel from pack, meshes per LOD {copy.Plan.GetProperty("meshesPerLod")}, texture and alpha verified.");
        }
        finally { CloseFixtureModel(); }
    }

    [Test]
    public void EmissiveMaterialRoundTripAndSidecarCollision()
    {
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        var packId = NewPack();
        const string geometry = "glow.rigid_model_v2";
        const string path = "export/glow.wsmodel";
        var source = Directory.EnumerateFiles(Path.Combine(Root, "TheAssetEditor", "Data"),
            "att_celts_large_curved_flat_boss_for_medium_shield.rigid_model_v2", SearchOption.AllDirectories).Single();
        File.Copy(source, Path.Combine(exchange, geometry));
        client.Call("ae_import_asset", new { packId, path = geometry, fileName = geometry });
        void Write(string file, string text) => client.Call("ae_write_text", new { packId, path = file, text });
        Write("glow.xml.material", "<material><name>glow_rigid_alpha_off.xml</name><shader>shaders/rigid_character_emissive.xml.shader</shader></material>");
        Write("glow.wsmodel", "<model version=\"1\"><geometry>glow.rigid_model_v2</geometry><materials>" +
            string.Concat(Enumerable.Range(0, 4).Select(i => $"<material lod_index=\"{i}\" part_index=\"0\">glow.xml.material</material>")) +
            "</materials></model>");
        Write("bad.dds", "not a DDS");
        string Open(string file) => client.Call("ae_open_asset", new { packId, path = file, editorId = "Kitbash_Editor" })
            .GetProperty("tabId").GetString()!;
        var tabId = Open("glow.wsmodel");
        string[] Ids() => client.Call("ae_kitbash_scene", new { tabId }).GetProperty("items").EnumerateArray()
            .Where(n => n.TryGetProperty("mesh", out _)).OrderBy(n => n.GetProperty("mesh").GetProperty("lod").GetInt32())
            .Select(n => n.GetProperty("nodeId").GetString()!).ToArray();
        const float emissiveStrength = 2.25f;
        var emissiveTint = new[] { 0.25f, 0.5f, 1f };
        try
        {
            var nodeIds = Ids()[..2];
            var extra = client.Call("ae_kitbash_copy", new { tabId, nodeIds = nodeIds[..1], lod = 1 });
            Assert.That(client.Reject("ae_kitbash_sync_material", new { tabId, sourceNodeId = nodeIds[0], slots = Array.Empty<string>(),
                includeAlpha = true }), Does.Contain("No unique material match in LOD 1"));
            client.Call("ae_kitbash_undo", new { tabId, undoId = extra.GetProperty("undoId").GetString() });
            var initial = client.Call("ae_check_model_dependencies", new { packId, path = "glow.wsmodel" });
            Assert.That(initial.GetProperty("items").EnumerateArray().Count(x => x.GetProperty("kind").GetString() == "material"), Is.EqualTo(4));
            Write("unbound.wsmodel", "<model><geometry>glow.rigid_model_v2</geometry><materials/></model>");
            var unbound = client.Call("ae_check_model_dependencies", new { packId, path = "unbound.wsmodel", issuesOnly = true });
            Assert.That(unbound.GetProperty("items").EnumerateArray().Count(x => x.GetProperty("kind").GetString() == "binding"), Is.EqualTo(4));
            var raw = client.Call("ae_check_model_dependencies", new { packId, path = geometry, issuesOnly = true });
            Assert.That(raw.GetProperty("items").EnumerateArray().Any(x => x.GetProperty("kind").GetString() == "texture"), Is.True);
            client.Reject("ae_kitbash_set_material", new { tabId, nodeIds, emissiveStrength = -1 });
            client.Reject("ae_kitbash_set_material", new { tabId, nodeIds, textures = new { Emissive = "bad.dds" } });
            client.Call("ae_kitbash_set_material", new { tabId, nodeIds, emissiveStrength, emissiveTint });
            const string blocked = "blocked/glow.wsmodel";
            var first = client.Call("ae_kitbash_save_model", new { tabId, packId, path = blocked });
            Assert.That(first.GetProperty("files").GetArrayLength(), Is.EqualTo(4));
            Assert.That(first.GetProperty("reusedMaterials").GetArrayLength(), Is.EqualTo(1));
            var material = first.GetProperty("files").EnumerateArray().Select(x => x.GetProperty("path").GetString()!)
                .Single(n => n.Contains("_lod0_part0_") && n.EndsWith(".xml.material", StringComparison.OrdinalIgnoreCase));
            TestContext.Out.WriteLine($"Emissive export {first.GetProperty("meshesPerLod")}, {first.GetProperty("files").GetArrayLength()} files and {first.GetProperty("reusedMaterials").GetArrayLength()} original materials.");
            Write(material, "reserved");
            client.Reject("ae_kitbash_save_model", new { tabId, packId, path = blocked, confirm = true,
                expectedSha256 = first.GetProperty("planSha256").GetString() });
            client.Reject("ae_asset_info", new { packId, path = "blocked/glow.rigid_model_v2" });
            client.Reject("ae_asset_info", new { packId, path = blocked });
            Assert.That(client.Call("ae_read_text", new { packId, path = material }).GetProperty("text").GetString(), Is.EqualTo("reserved"));
            var plan = client.Call("ae_kitbash_save_model", new { tabId, packId, path });
            client.Call("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 = plan.GetProperty("planSha256").GetString() });
        }
        finally { CloseFixtureModel(); }
        Write("missing-map.xml.material", "<material><textures><texture><slot>t_xml_material_map</slot>" +
            "<source>missing-map.dds</source></texture></textures></material>");
        Write("missing-map.wsmodel", "<model><geometry>glow.rigid_model_v2</geometry><materials>" +
            string.Concat(Enumerable.Range(0, 4).Select(i => $"<material lod_index=\"{i}\" part_index=\"0\">missing-map.xml.material</material>")) +
            "</materials></model>");
        const string missing = "missing-map.variantmeshdefinition";
        Write(missing, "<VARIANT_MESH><SLOT name=\"body\"><VARIANT_MESH model=\"missing-map.wsmodel\"/></SLOT></VARIANT_MESH>");
        var issues = client.Call("ae_check_model_dependencies", new { packId, path = missing, issuesOnly = true });
        Assert.That(issues.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("path").GetString() == "missing-map.dds"
            && i.GetProperty("status").GetString() == "missing"), Is.True);
        Assert.That(client.Reject("ae_save_pack", new { packId, fileName = "missing-map.pack", confirm = true, modelPaths = new[] { missing } }),
            Does.Contain("missing-map.dds"));
        tabId = Open(path);
        try
        {
            var nodes = Ids();
            Assert.That(nodes, Has.Length.EqualTo(4));
            for (var i = 0; i < nodes.Length; i++)
            {
                var saved = client.Call("ae_kitbash_material", new { tabId, nodeId = nodes[i] });
                Assert.That(saved.GetProperty("emissiveStrength").GetSingle(), Is.EqualTo(i < 2 ? emissiveStrength : 1f));
                Assert.That(saved.GetProperty("emissiveTint").Deserialize<float[]>(), Is.EqualTo(i < 2 ? emissiveTint : new float[3]));
            }
            const string tool = "ae_kitbash_sync_material";
            var sourceNodeId = nodes[0];
            var targetNodeIds = nodes[2..];
            var slots = Array.Empty<string>();
            client.Reject(tool, new { tabId, sourceNodeId, targetNodeIds, slots });
            client.Reject(tool, new { tabId, sourceNodeId, targetNodeIds, slots = new[] { "unknown" } });
            client.Reject(tool, new { tabId, sourceNodeId, targetNodeIds = nodes[..2], slots, includeAlpha = true });
            client.Reject(tool, new { tabId, sourceNodeId = nodes[1], targetNodeIds, slots, includeAlpha = true });
            var plan = client.Call(tool, new { tabId, sourceNodeId, targetNodeIds, slots, includeEmissive = true });
            var expectedSha256 = plan.GetProperty("planSha256").GetString();
            Assert.That(plan.GetProperty("items").EnumerateArray().All(i => i.GetProperty("match").GetString() == "explicit"), Is.True);
            var confirm = new { tabId, sourceNodeId, targetNodeIds, slots, includeEmissive = true, confirm = true, expectedSha256 };
            var change = client.Call("ae_kitbash_set_material", new { tabId, nodeIds = targetNodeIds, emissiveStrength = 0.5f });
            Assert.That(client.Reject(tool, confirm), Does.Contain("stale"));
            client.Call("ae_kitbash_undo", new { tabId, undoId = change.GetProperty("undoId").GetString() });
            var sync = client.Call(tool, confirm);
            Assert.That(sync.GetProperty("changeCount").GetInt32(), Is.EqualTo(2));
            var repeat = client.Call(tool, new { tabId, sourceNodeId, targetNodeIds, slots, includeEmissive = true });
            Assert.That(repeat.GetProperty("changeCount").GetInt32(), Is.EqualTo(0));
            var noOp = client.Call(tool, new { tabId, sourceNodeId, targetNodeIds, slots, includeEmissive = true,
                confirm = true, expectedSha256 = repeat.GetProperty("planSha256").GetString() });
            Assert.That(noOp.GetProperty("applied").GetBoolean(), Is.False);
            Assert.That(noOp.TryGetProperty("undoId", out _), Is.False);
            foreach (var nodeId in targetNodeIds)
            {
                var result = client.Call("ae_kitbash_material", new { tabId, nodeId });
                Assert.That(result.GetProperty("emissiveStrength").GetSingle(), Is.EqualTo(emissiveStrength));
                Assert.That(result.GetProperty("emissiveTint").Deserialize<float[]>(), Is.EqualTo(emissiveTint));
            }
            client.Call("ae_kitbash_undo", new { tabId, undoId = sync.GetProperty("undoId").GetString() });
            foreach (var nodeId in targetNodeIds)
                Assert.That(client.Call("ae_kitbash_material", new { tabId, nodeId }).GetProperty("emissiveStrength").GetSingle(), Is.EqualTo(1f));
        }
        finally { CloseFixtureModel(); }
    }

    private void CheckModelCopy(string tabId, string packId, string source, JsonElement scene)
    {
        var nodeId = MeshIds(scene, false)[0];
        var nodeIds = new[] { nodeId };
        var reference = MeshIds(scene, true)[0];
        const string path = "mcp/copy.rigid_model_v2";
        JsonElement Inspect() => client.Call("ae_kitbash_material", new { tabId, nodeId });
        JsonElement Plan() => client.Call("ae_kitbash_save_model", new { tabId, packId, path });
        var original = Inspect();
        var useAlpha = !original.GetProperty("useAlpha").GetBoolean();
        var originalHash = client.Call("ae_asset_info", new { packId, path = source }).GetProperty("sha256").GetString();
        client.Reject("ae_kitbash_set_material", new { tabId, nodeIds });
        client.Reject("ae_kitbash_set_material", new { tabId, nodeIds = new[] { nodeId, reference }, useAlpha });
        client.Reject("ae_kitbash_set_material", new { tabId, nodeIds, textures = new { BadSlot = "x.dds" } });
        client.Reject("ae_kitbash_set_material", new { tabId, nodeIds, emissiveTint = new[] { 1, -1, 2 } });
        client.Reject("ae_kitbash_save_model", new { tabId, packId, path = source });
        client.Reject("ae_kitbash_save_model", new { tabId, packId, path = "../bad.wsmodel" });
        var before = Plan();
        Assert.That(before.GetProperty("written").GetBoolean(), Is.False);
        client.Reject("ae_asset_info", new { packId, path });
        var far = client.Call("ae_kitbash_transform", new { tabId, nodeIds, translation = new[] { 100000, 0, 0 } });
        Assert.That(client.Reject("ae_kitbash_save_model", new { tabId, packId, path }), Does.Contain("position range"));
        client.Call("ae_kitbash_undo", new { tabId, undoId = far.GetProperty("undoId").GetString() });
        var edit = client.Call("ae_kitbash_set_material", new { tabId, nodeIds, useAlpha });
        Assert.That(Inspect().GetProperty("useAlpha").GetBoolean(), Is.EqualTo(useAlpha));
        var stale = before.GetProperty("planSha256").GetString();
        Assert.That(client.Reject("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 = stale }),
            Does.Contain("stale"));
        var plan = Plan();
        var expectedSha256 = plan.GetProperty("planSha256").GetString();
        Assert.That(expectedSha256, Is.Not.EqualTo(stale));
        var output = client.Call("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 });
        Assert.That(output.GetProperty("needsPackSave").GetBoolean(), Is.True);
        Assert.That(output.GetProperty("sourceTabModified").GetBoolean(), Is.True);
        client.Reject("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 });
        var exported = client.Call("ae_inspect_asset", new { packId, path });
        var input = client.Call("ae_inspect_asset", new { packId, path = source });
        Assert.That(exported.GetProperty("version").GetString(), Is.EqualTo(input.GetProperty("version").GetString()));
        Assert.That(exported.GetProperty("lods").GetRawText(), Is.EqualTo(input.GetProperty("lods").GetRawText()));
        Assert.That(client.Call("ae_asset_info", new { packId, path = source }).GetProperty("sha256").GetString(), Is.EqualTo(originalHash));
        client.Call("ae_kitbash_undo", new { tabId, undoId = edit.GetProperty("undoId").GetString() });
        Assert.That(Inspect().GetRawText(), Is.EqualTo(original.GetRawText()));
        TestContext.Out.WriteLine($"RMV copy validated {output.GetProperty("version")}, {output.GetProperty("meshesPerLod")}.");
    }
}
