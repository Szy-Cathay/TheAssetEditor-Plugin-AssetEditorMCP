using System.Text.Json;
using System.Xml.Linq;
using GameWorld.Core.Rendering;
using GameWorld.Core.Services;
using GameWorld.Core.WpfWindow;
using Microsoft.Extensions.DependencyInjection;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string OriginalVariant = @"variantmeshes\variantmeshdefinitions\cth_celestial_general.variantmeshdefinition";
    private const string VariantPath = @"variantmeshes\variantmeshdefinitions\mcp_general.variantmeshdefinition";
    private const string GeneralIdle = @"animations\battle\humanoid01e\celestial_general\campaign\cam_hu1e_celestial_general_stand_idle_01.anim";

    private const string OutfitPath = @"variantmeshes\variantmeshdefinitions\mcp_outfit.variantmeshdefinition";
    private sealed record OutfitCopy(JsonElement Files, JsonElement Preview);

    private OutfitCopy CheckInstalledNestedChoices(Func<string, object, JsonElement> call, string tabId, string packId)
    {
        const string path = @"variantmeshes\variantmeshdefinitions\mcp_nested.variantmeshdefinition";
        const string inner = @"variantmeshes\variantmeshdefinitions\mcp_inner.variantmeshdefinition";
        const string missing = @"variantmeshes\missing\cth_celestial_general_body_01.wsmodel";
        var scene = call("ae_kitbash_scene", new { tabId });
        var text = $"<VARIANT_MESH><SLOT name=\"appearance\"><VARIANT_MESH model=\"{missing}\"/>" +
            $"<VARIANT_MESH_REFERENCE definition=\"{OriginalVariant}\"/></SLOT></VARIANT_MESH>";
        var written = call("ae_write_text", new { packId, path = inner, text });
        call("ae_write_text", new { packId, path, text = $"<VARIANT_MESH model=\"{inner}\"/>" });
        var original = call("ae_vmd_composition", new { packId, path });
        var rows = original.GetProperty("items").EnumerateArray().ToArray();
        JsonElement Slot(string name) => rows.Single(i => i.TryGetProperty("slot", out var s) && s.GetString() == name);
        object Second(string name) => new { slotKey = Slot(name).GetProperty("slotKey").GetString(),
            candidateNodeId = Slot(name).GetProperty("candidateNodeIds")[1].GetInt32() };
        var choices = new[] { Second("body"), Second("head") };
        Assert.That(Slot("appearance").GetProperty("status").GetString(), Is.EqualTo("fallback"));
        Assert.That(Slot("body").GetProperty("nodePath").GetArrayLength(), Is.EqualTo(3));
        var result = call("ae_vmd_composition", new { packId, path, choices });
        Assert.That(result.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("status").GetString() == "explicit"), Is.EqualTo(2));
        var issues = call("ae_vmd_issues", new { packId, path, choices, findMatches = true });
        TestContext.Out.WriteLine($"Nested VMD issues: {issues}");
        Assert.That(issues.GetProperty("total").GetInt32(), Is.EqualTo(1));
        var issue = issues.GetProperty("items")[0];
        Assert.That(issue.GetProperty("trace").Deserialize<string[]>(), Is.EqualTo(new[] { path, inner, missing }));
        Assert.That(issue.GetProperty("selected").GetBoolean(), Is.False);
        var match = issue.GetProperty("sameName").GetProperty("items").EnumerateArray()
            .Single(m => m.GetProperty("path").GetString() == Slot("body").GetProperty("reference").GetProperty("path").GetString());
        Assert.That(match.GetProperty("game").GetBoolean(), Is.True);
        var preview = call("ae_vmd_preview", new { packId, path, tabId, choices, size = 640, animationPath = GeneralIdle });
        var meta = preview.GetProperty("composition");
        foreach (var name in new[] { "body", "head" })
        {
            var slot = Slot(name);
            var rendered = meta.GetProperty("rendered").EnumerateArray().Single(m =>
                m.TryGetProperty("slotKey", out var key) && key.GetString() == slot.GetProperty("slotKey").GetString());
            Assert.That(rendered.GetProperty("nodePath").GetRawText(), Is.EqualTo(slot.GetProperty("nodePath").GetRawText()));
            Assert.That(rendered.GetProperty("selectedNodeId").GetInt32(), Is.EqualTo(slot.GetProperty("candidateNodeIds")[1].GetInt32()));
        }
        Assert.That(meta.GetProperty("issueCount").GetInt32(), Is.EqualTo(1));
        Assert.That(meta.GetProperty("firstIssues")[0].GetProperty("slotKey").GetString(), Is.EqualTo(issue.GetProperty("slotKey").GetString()));
        var definition = Slot("body").GetProperty("definition");
        var direct = call("ae_vmd_preview", new { packId = definition.GetProperty("packId").GetString(), path = OriginalVariant,
            tabId, size = 640, animationPath = GeneralIdle, sourceSha256 = definition.GetProperty("sourceSha256").GetString(),
            candidateNodeIds = new[] { "body", "head" }.Select(s => Slot(s).GetProperty("candidateNodeIds")[1].GetInt32()).ToArray() });
        TestContext.Out.WriteLine("Nested vs. direct candidate selection:");
        Assert.That(DifferentPixels(direct, preview), Is.LessThan(500));
        Assert.That(call("ae_kitbash_scene", new { tabId }).GetRawText(), Is.EqualTo(scene.GetRawText()));

        var sourceSha256 = original.GetProperty("sourceSha256").GetString();
        const string tool = "ae_vmd_save_composition", targetPath = OutfitPath;
        var targetPackId = packId;
        var plan = call(tool, new { packId, path, targetPackId, targetPath, sourceSha256, choices });
        TestContext.Out.WriteLine($"Nested save preflight: {plan}");
        Assert.That(plan.GetProperty("written").GetBoolean(), Is.False);
        Assert.That(plan.GetProperty("files").GetArrayLength(), Is.EqualTo(3));
        Assert.That(plan.GetProperty("sourceIssueCount").GetInt32(), Is.EqualTo(1));
        Assert.That(plan.GetProperty("fallbacks").GetInt32(), Is.EqualTo(1));
        Assert.That(plan.GetProperty("dependencies").GetProperty("ready").GetBoolean(), Is.True, plan.GetRawText());
        var expectedSha256 = plan.GetProperty("planSha256").GetString();
        var saved = call(tool, new { packId, path, targetPackId, targetPath, sourceSha256, choices, confirm = true, expectedSha256 });
        Assert.That(saved.GetProperty("savedToFolder").GetBoolean(), Is.True);
        Assert.That(saved.GetProperty("files").GetRawText(), Is.EqualTo(plan.GetProperty("files").GetRawText()));
        foreach (var item in saved.GetProperty("files").EnumerateArray())
        {
            var source = item.GetProperty("source");
            var info = call("ae_asset_info", new { packId = source.GetProperty("packId").GetString(), path = source.GetProperty("path").GetString() });
            Assert.That(info.GetProperty("sha256").GetString(), Is.EqualTo(source.GetProperty("sourceSha256").GetString()));
        }

        // Mutate the source fixture before packing. The copied outfit must remain independent.
        call("ae_write_text", new { packId, path = inner, text = $"<VARIANT_MESH model=\"{VariantPath}\"/>",
            expectedSha256 = written.GetProperty("sha256").GetString() });
        Assert.That(client.Reject("ae_vmd_composition", new { packId, path, choices }), Does.Contain("Stale"));
        var repaired = call("ae_vmd_issues", new { packId, path });
        Assert.That(repaired.GetProperty("total").GetInt32(), Is.Zero, repaired.GetRawText());
        return new(saved.GetProperty("files"), preview);
    }

    private void CheckPackedOutfit(Func<string, object, JsonElement> call, string packId, string tabId, OutfitCopy copy)
    {
        const string path = OutfitPath;
        foreach (var item in copy.Files.EnumerateArray())
        {
            var info = call("ae_asset_info", new { packId, path = item.GetProperty("path").GetString() });
            Assert.That(info.GetProperty("sha256").GetString(), Is.EqualTo(item.GetProperty("sha256").GetString()));
        }
        var check = call("ae_check_model_dependencies", new { packId, path, issuesOnly = true });
        Assert.That(check.GetProperty("summary").GetProperty("ready").GetBoolean(), Is.True, check.GetRawText());
        var rows = call("ae_vmd_composition", new { packId, path }).GetProperty("items").EnumerateArray().ToArray();
        Assert.That(rows.All(r => r.GetProperty("definition").GetProperty("packId").GetString() == packId), Is.True);
        Assert.That(rows.All(r => !r.TryGetProperty("candidateNodeIds", out var ids) || ids.GetArrayLength() <= 1), Is.True);
        var resolved = ui.Invoke(() => new VariantMeshCompositionResolver(Packs).Resolve(Packs.FindFile(path)!));
        Assert.That(resolved.Diagnostics, Is.Empty);
        var selected = resolved.Root!.ResolvedModelReference!.Slots.Single().SelectedChild!;
        var before = copy.Preview.GetProperty("composition").GetProperty("rendered");
        foreach (var name in new[] { "head", "body" })
        {
            var expected = before.EnumerateArray().Single(r => r.GetProperty("slot").GetString() == name).GetProperty("path").GetString();
            var actual = selected.Slots.Single(s => s.Name == name).SelectedChild!.ModelReference;
            Assert.That(actual?.Replace('/', '\\'), Is.EqualTo(expected).IgnoreCase);
        }
        var preview = call("ae_vmd_preview", new { packId, path, tabId, size = 640, animationPath = GeneralIdle });
        var meta = preview.GetProperty("composition");
        Assert.That(meta.GetProperty("issueCount").GetInt32(), Is.Zero);
        static string?[] Paths(JsonElement items) => items.EnumerateArray().Select(r => r.GetProperty("path").GetString()).ToArray();
        Assert.That(Paths(meta.GetProperty("rendered")), Is.EqualTo(Paths(before)));
        TestContext.Out.WriteLine($"Reopened nested outfit: {check.GetProperty("summary")}");
        Assert.That(DifferentPixels(copy.Preview, preview), Is.LessThan(500));
    }

    [Test]
    public void VariantPreviewUsesActiveGeometryAndOmitsUnboundAttachments()
    {
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        const string path = "mix.variantmeshdefinition", ws = "mix.wsmodel", geometry = "mix.rigid_model_v2";
        const string tool = "ae_vmd_preview";
        var packId = NewPack();
        void Write(string file, string text) => client.Call("ae_write_text", new { packId, path = file, text });
        Write(path, $"<VARIANT_MESH model=\"{ws}\"><SLOT name=\"extra\" attach_point=\"absent\">" +
            $"<VARIANT_MESH model=\"{geometry}\"/></SLOT></VARIANT_MESH>");
        Write(ws, $"<model><geometry>{geometry}</geometry><materials/></model>");
        Write(geometry, "invalid placeholder in the original pack");
        var overlay = NewPack();
        ImportVariantGeometry(overlay, geometry);
        var composition = client.Call("ae_vmd_composition", new { packId, path });
        var root = composition.GetProperty("items")[0];
        Assert.That(root.GetProperty("reference").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(root.GetProperty("geometry").GetProperty("packId").GetString(), Is.EqualTo(overlay));
        var check = client.Call("ae_check_model_dependencies", new { packId, path, issuesOnly = true });
        Assert.That(check.GetProperty("items").GetRawText(), Does.Contain("shadowed"));
        var tabId = client.Call("ae_open_asset", new { packId = overlay, path = geometry, editorId = "Kitbash_Editor" })
            .GetProperty("tabId").GetString();
        try
        {
            var before = client.Call("ae_kitbash_scene", new { tabId });
            client.Reject(tool, new { packId, path, tabId, lod = 9 });
            client.Reject(tool, new { packId, path, tabId, size = 1024 });
            client.Reject(tool, new { packId, path, tabId, distance = 0 });
            var preview = client.Call(tool, new { packId, path, tabId, size = 256, lod = 1 });
            Assert.That(preview.GetProperty("visibleMeshes").GetInt32(), Is.EqualTo(1));
            var output = preview.GetProperty("composition");
            Assert.That(output.GetProperty("warnings").GetRawText(), Does.Contain("absent"));
            Assert.That(output.GetProperty("rendered").GetArrayLength(), Is.EqualTo(1));
            Assert.That(output.GetProperty("rendered")[0].GetProperty("geometry").GetProperty("packId").GetString(), Is.EqualTo(overlay));
            Assert.That(client.Call("ae_kitbash_scene", new { tabId }).GetRawText(), Is.EqualTo(before.GetRawText()));
        }
        finally { CloseFixtureModel(); }
    }

    [Test]
    public void VariantCompositionTracksFallbacksNestedOriginsAndChoices()
    {
        const string tool = "ae_vmd_composition", path = "choices.variantmeshdefinition";
        const string nested = "nested-choices.variantmeshdefinition", geometry = "choices.rigid_model_v2";
        var original = NewPack();
        ImportVariantGeometry(original, geometry);
        client.Call("ae_write_text", new { packId = original, path = nested, text = $"<VARIANT_MESH model=\"{geometry}\"/>" });
        var packId = NewPack();
        client.Call("ae_import_asset", new { packId, path = geometry, fileName = geometry });
        var text = $"""
            <VARIANT_MESH>
              <SLOT name="main">
                <VARIANT_MESH_REFERENCE definition="{nested}" />
                <VARIANT_MESH model="missing.wsmodel"/>
                <VARIANT_MESH model="{geometry}"/>
              </SLOT>
              <SLOT name="nested"><VARIANT_MESH_REFERENCE definition="{nested}" /></SLOT>
              <SLOT name="blank" />
              <SLOT name="bad"><VARIANT_MESH_REFERENCE definition="{path}"/></SLOT>
              <SLOT name="stump_test"><VARIANT_MESH model="{geometry}"/></SLOT>
            </VARIANT_MESH>
            """;
        var sourceSha256 = client.Call("ae_write_text", new { packId, path, text }).GetProperty("sha256").GetString();
        var initial = client.Call(tool, new { packId, path });
        var summary = initial.GetProperty("summary");
        Assert.That(summary.GetProperty("visibleModels").GetInt32(), Is.EqualTo(2));
        Assert.That(summary.GetProperty("models").GetInt32(), Is.EqualTo(3));
        Assert.That(summary.GetProperty("fallbacks").GetInt32(), Is.EqualTo(1));
        Assert.That(summary.GetProperty("empty").GetInt32(), Is.EqualTo(1));
        Assert.That(summary.GetProperty("unresolved").GetInt32(), Is.EqualTo(1));
        var rows = initial.GetProperty("items");
        Assert.That(rows[1].GetProperty("candidateNodeIds").Deserialize<int[]>(), Is.EqualTo(new[] { 4, 5, 3 }));
        Assert.That(rows[1].GetProperty("selectedNodeId").GetInt32(), Is.EqualTo(5));
        Assert.That(rows[1].GetProperty("warnings").GetRawText(), Does.Contain("missing.wsmodel"));
        Assert.That(rows[2].GetProperty("reference").GetProperty("packId").GetString(), Is.EqualTo(original));
        Assert.That(rows[3].GetProperty("parentEntryId").GetInt32(), Is.EqualTo(rows[2].GetProperty("entryId").GetInt32()));
        Assert.That(rows[3].GetProperty("geometry").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(rows[5].GetProperty("warnings").GetRawText(), Does.Contain("Cyclic"));
        Assert.That(rows[6].GetProperty("hidden").GetBoolean(), Is.True);
        var ae = ui.Invoke(() => new VariantMeshCompositionResolver(Packs).Resolve(Packs.FindFile(path)!));
        Assert.That(ae.Root!.Slots[0].SelectedChild?.ModelReference, Is.EqualTo(rows[1].GetProperty("reference").GetProperty("path").GetString()));
        var page = client.Call(tool, new { packId, path, offset = 1, limit = 2 });
        Assert.That(page.GetProperty("nextOffset").GetInt32(), Is.EqualTo(3));
        Assert.That(page.GetProperty("items")[0].GetRawText(), Is.EqualTo(rows[1].GetRawText()));
        var chosen = client.Call(tool, new { packId, path, sourceSha256, candidateNodeIds = new[] { 3 } });
        Assert.That(chosen.GetProperty("items")[1].GetProperty("status").GetString(), Is.EqualTo("explicit"));
        Assert.That(chosen.GetProperty("items")[1].GetProperty("reference").GetProperty("path").GetString(), Is.EqualTo(nested));
        Assert.That(client.Call(tool, new { packId, path }).GetRawText(), Is.EqualTo(initial.GetRawText()));
        foreach (var ids in new[] { new[] { 1 }, new[] { 2 }, new[] { 4 }, new[] { 5, 3 }, new[] { 888 } })
            client.Reject(tool, new { packId, path, sourceSha256, candidateNodeIds = ids });
        client.Reject(tool, new { packId, path, candidateNodeIds = new[] { 5 } });
        client.Reject(tool, new { packId, path, sourceSha256 = "stale" });
        client.Reject(tool, new { packId, path, limit = 0 });
        client.Reject("ae_vmd_preview", new { packId, path, tabId = "absent" });
        Assert.That(client.Call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString(), Is.EqualTo(sourceSha256));
    }

    [Test]
    public void EditVariantCopyWithStableIdsAndPreserveMetadata()
    {
        var packId = NewPack();
        var targetPackId = packId;
        const string path = "base.variantmeshdefinition", targetPath = "out/copy.variantmeshdefinition";
        const string xml = "\uFEFF<VARIANT_MESH mask0=\"keep\">\r\n<!-- note -->" +
            "<SLOT name=\"body\"><VARIANT_MESH model=\"a.wsmodel\"><META_DATA>护甲</META_DATA></VARIANT_MESH>" +
            "<VARIANT_MESH model=\"b.wsmodel\"/></SLOT><SLOT name=\"extra\"/></VARIANT_MESH>";
        var sourceSha256 = client.Call("ae_write_text", new { packId, path, text = xml }).GetProperty("sha256").GetString();
        var tree = client.Call("ae_vmd_tree", new { packId, path, limit = 2 });
        Assert.That(tree.GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
        Assert.That(tree.GetProperty("total").GetInt32(), Is.EqualTo(5));
        var page = client.Call("ae_vmd_tree", new { packId, path, offset = tree.GetProperty("nextOffset").GetInt32() });
        Assert.That(page.GetProperty("items")[0].GetProperty("parentId").GetInt32(), Is.EqualTo(2));
        Assert.That(page.GetProperty("items")[0].GetProperty("nodeId").GetInt32(), Is.EqualTo(3));
        object[] changes = [
            new { nodeId = 4, action = "remove" },
            new { nodeId = 2, action = "set", attachPoint = "root", probability = 0.25 },
            new { nodeId = 3, action = "set", model = "new.wsmodel", decalDiffuse = "fabric" },
            new { nodeId = 3, action = "addSlot", name = "belt", model = "belt.rigid_model_v2" },
            new { nodeId = 5, action = "addReference", definition = "nested.variantmeshdefinition" },
            new { nodeId = 5, action = "addMesh", model = "extra.wsmodel" }
        ];
        var plan = client.Call("ae_vmd_edit", new { packId, path, targetPackId, targetPath, sourceSha256, changes });
        Assert.That(plan.GetProperty("written").GetBoolean(), Is.False);
        Assert.That(plan.GetProperty("dependencies").GetProperty("ready").GetBoolean(), Is.False);
        var expectedSha256 = plan.GetProperty("planSha256").GetString();
        client.Reject("ae_vmd_edit", new { packId, path, targetPackId, targetPath, sourceSha256, changes, confirm = true });
        client.Reject("ae_vmd_edit", new { packId, path, targetPackId, targetPath, sourceSha256 = "old", changes, confirm = true, expectedSha256 });
        client.Reject("ae_vmd_edit", new { packId, path, targetPackId, targetPath, sourceSha256, changes = changes[..2], confirm = true, expectedSha256 });
        client.Reject("ae_asset_info", new { packId, path = targetPath });
        var confirm = new { packId, path, targetPackId, targetPath, sourceSha256, changes, confirm = true, expectedSha256 };
        var applied = client.Call("ae_vmd_edit", confirm);
        Assert.That(applied.GetProperty("needsPackSave").GetBoolean(), Is.True);
        client.Reject("ae_vmd_edit", confirm);
        Assert.That(client.Call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString(), Is.EqualTo(sourceSha256));
        var result = client.Call("ae_read_text", new { packId, path = targetPath });
        Assert.That(result.GetProperty("sha256").GetString(), Is.EqualTo(plan.GetProperty("sha256").GetString()));
        var text = result.GetProperty("text").GetString()!;
        Assert.That(text, Does.Contain("mask0=\"keep\"").And.Contain("\r\n<!-- note -->").And.Contain("<META_DATA>护甲</META_DATA>"));
        Assert.That(text, Does.Contain("attach_point=\"root\"").And.Contain("probability=\"0.25\"").And.Not.Contain("b.wsmodel"));
        var issues = client.Call("ae_check_model_dependencies", new { packId, path = targetPath, issuesOnly = true });
        Assert.That(issues.GetProperty("items").EnumerateArray().Select(n => n.GetProperty("path").GetString()),
            Is.EquivalentTo(new[] { "new.wsmodel", "fabric.dds", "belt.rigid_model_v2", "nested.variantmeshdefinition", "extra.wsmodel" }));
        Assert.That(client.Reject("ae_save_pack", new { packId, fileName = "vmd-fail.pack", modelPaths = new[] { targetPath }, confirm = true }),
            Does.Contain("blocked"));
    }

    [Test]
    public void VariantRejectsCyclesAndInvalidEdits()
    {
        var packId = NewPack();
        const string path = "a.variantmeshdefinition", second = "b.variantmeshdefinition";
        const string xml = "<VARIANT_MESH><SLOT name=\"set\"><VARIANT_MESH_REFERENCE definition=\"b.variantmeshdefinition\"/></SLOT></VARIANT_MESH>";
        var sourceSha256 = client.Call("ae_write_text", new { packId, path, text = xml }).GetProperty("sha256").GetString();
        client.Call("ae_write_text", new { packId, path = second, text = xml.Replace(second, path) });
        var issues = client.Call("ae_check_model_dependencies", new { packId, path, issuesOnly = true });
        Assert.That(issues.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
        Assert.That(issues.GetProperty("items")[0].GetProperty("detail").GetString(), Does.Contain("Cyclic"));
        void Reject(params object[] changes) => client.Reject("ae_vmd_edit", new { packId, path, sourceSha256,
            targetPackId = packId, targetPath = "x.variantmeshdefinition", changes });
        Reject(new { nodeId = 1, action = "remove" });
        Reject(new { nodeId = 2, action = "remove" }, new { nodeId = 3, action = "set", definition = "c.variantmeshdefinition" });
        Reject(new { nodeId = 2, action = "set", probability = 1.1 });
        Reject(new { nodeId = 2, action = "set", name = "new", probablity = 0.5 });
        Reject(new { nodeId = 1, action = "addMesh", model = "bad.wsmodel" });
        Reject(new { nodeId = 3, action = "set", definition = "../bad.variantmeshdefinition" });
        Reject(new { nodeId = 4, action = "remove" });
        Reject(new { nodeId = 2, action = "set", name = "set" });
        client.Reject("ae_asset_info", new { packId, path = "x.variantmeshdefinition" });
    }

    private void CheckVariantChoices(Func<string, object, JsonElement> call, string tabId, string packId,
        string path, string sourceSha256, int[] bodies, int[] heads)
    {
        var scene = call("ae_kitbash_scene", new { tabId });
        var tabs = call("ae_list_tabs", new { });
        var composition = call("ae_vmd_composition", new { packId, path });
        TestContext.Out.WriteLine($"Original VMD: {composition.GetProperty("summary")}");
        static JsonElement Row(JsonElement data, string slot) => data.GetProperty("items").EnumerateArray()
            .Single(e => e.TryGetProperty("slot", out var name) && name.GetString() == slot);
        var body = Row(composition, "body");
        Assert.That(body.GetProperty("selectedNodeId").GetInt32(), Is.EqualTo(bodies[0]));
        Assert.That(body.GetProperty("candidateNodeIds").Deserialize<int[]>(), Is.EqualTo(bodies));
        Assert.That(body.GetProperty("reference").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(body.GetProperty("geometry").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(Row(composition, "head").GetProperty("selectedNodeId").GetInt32(), Is.EqualTo(heads[0]));
        Assert.That(composition.GetProperty("summary").GetProperty("visibleModels").GetInt32(), Is.EqualTo(3));
        int[] candidateNodeIds = [bodies[1], heads[1]];
        var alternate = call("ae_vmd_composition", new { packId, path, sourceSha256, candidateNodeIds });
        Assert.That(Row(alternate, "body").GetProperty("selectedNodeId").GetInt32(), Is.EqualTo(bodies[1]));
        Assert.That(Row(alternate, "head").GetProperty("selectedNodeId").GetInt32(), Is.EqualTo(heads[1]));
        var bind = call("ae_vmd_preview", new { tabId, packId, path, size = 640 });
        TestContext.Out.WriteLine($"Bind warnings: {bind.GetProperty("composition").GetProperty("warnings")}");
        var animationPath = GeneralIdle;
        var sheet = call("ae_vmd_preview", new { tabId, packId, path, size = 640, animationPath, multiView = true });
        CheckViews(sheet, 640, 15, 5);
        Assert.That(sheet.GetProperty("composition").GetProperty("pose").GetProperty("frame").GetInt32(), Is.Zero);
        TestContext.Out.WriteLine($"VMD sheet: {sheet.GetProperty("sha256")}");
        var alternateSheet = call("ae_vmd_preview", new { tabId, packId, path, size = 640, animationPath, multiView = true,
            sourceSha256, candidateNodeIds, compareTo = sheet.GetProperty("previewId").GetString() });
        CheckDifference(sheet, alternateSheet, 1000);
        var first = call("ae_vmd_preview", new { tabId, packId, path, size = 640, animationPath });
        Assert.That(first.GetProperty("composition").GetProperty("pose").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(DifferentPixels(first, bind), Is.GreaterThan(1000));
        var center = first.GetProperty("center").Deserialize<float[]>();
        var distance = first.GetProperty("distance").GetSingle();
        var second = call("ae_vmd_preview", new { tabId, packId, path, size = 640, sourceSha256, candidateNodeIds, center, distance, animationPath });
        var later = call("ae_vmd_preview", new { tabId, packId, path, size = 640, center, distance, animationPath, frame = 12 });
        Assert.That(later.GetProperty("composition").GetProperty("pose").GetProperty("frame").GetInt32(), Is.EqualTo(12));
        var cropped = call("ae_vmd_preview", new { tabId, packId, path, size = 640, center, distance, animationPath = "mcp-tests/clip.anim", frame = 2 });
        var changed = DifferentPixels(later, cropped);
        TestContext.Out.WriteLine($"Trimmed pose {cropped.GetProperty("sha256")}, changed pixels: {changed}.");
        Assert.That(changed, Is.LessThan(500));
        Assert.That(DifferentPixels(first, later), Is.GreaterThan(500));
        var last = call("ae_vmd_preview", new { tabId, packId, path, size = 640, center, distance, animationPath, frame = 0 });
        TestContext.Out.WriteLine($"Default VMD preview: {first.GetProperty("composition")}");
        TestContext.Out.WriteLine($"Alternate VMD preview: {second.GetProperty("composition")}");
        Assert.That(DifferentPixels(first, second), Is.GreaterThan(1000));
        Assert.That(DifferentPixels(first, last), Is.LessThan(500));
        Assert.That(first.GetProperty("composition").GetProperty("rendered").GetArrayLength(), Is.EqualTo(3));
        Assert.That(first.GetProperty("composition").GetProperty("warnings").GetArrayLength(), Is.Zero);
        Assert.That(second.GetProperty("composition").GetProperty("rendered").EnumerateArray()
            .Select(e => e.GetProperty("selectedNodeId").GetInt32()), Is.SupersetOf(candidateNodeIds));
        client.Reject("ae_vmd_preview", new { tabId, packId, path, frame = 3 });
        client.Reject("ae_vmd_preview", new { tabId, packId, path, animationPath, frame = 999999 });
        client.Reject("ae_vmd_preview", new { tabId, packId, path, animationPath = @"animations\skeletons\humanoid01.anim" });
        Assert.That(call("ae_kitbash_scene", new { tabId }).GetRawText(), Is.EqualTo(scene.GetRawText()));
        Assert.That(call("ae_list_tabs", new { }).GetRawText(), Is.EqualTo(tabs.GetRawText()));
    }

    private string SaveInstalledVariant(Func<string, object, JsonElement> call, string targetPackId, string tabId)
    {
        const string path = OriginalVariant, targetPath = VariantPath;
        var packId = call("ae_resolve_asset", new { path }).GetProperty("packId").GetString();
        var tree = call("ae_vmd_tree", new { packId, path, limit = 100 });
        var sourceSha256 = tree.GetProperty("sourceSha256").GetString();
        var nodes = tree.GetProperty("items").EnumerateArray().ToArray();
        int Slot(string name) => nodes.Single(n => n.TryGetProperty("name", out var v) && v.GetString() == name)
            .GetProperty("nodeId").GetInt32();
        int[] Children(int id) => nodes.Where(n => n.GetProperty("parentId").GetInt32() == id)
            .Select(n => n.GetProperty("nodeId").GetInt32()).ToArray();
        var bodies = Children(Slot("body"));
        Assert.That(bodies, Has.Length.EqualTo(3));
        Assert.That(Children(Slot("head")), Has.Length.EqualTo(3));
        CheckVariantChoices(call, tabId, packId!, path, sourceSha256!, bodies, Children(Slot("head")));
        object[] changes = [
            new { nodeId = bodies[0], action = "set", model = ModelPath },
            new { nodeId = bodies[1], action = "remove" },
            new { nodeId = bodies[2], action = "remove" },
            new { nodeId = Slot("head"), action = "remove" }
        ];
        var plan = call("ae_vmd_edit", new { packId, path, sourceSha256, targetPackId, targetPath, changes });
        TestContext.Out.WriteLine($"VMD copy dependencies: {plan.GetProperty("dependencies")}");
        Assert.That(plan.GetProperty("dependencies").GetProperty("ready").GetBoolean(), Is.True, plan.GetRawText());
        var expectedSha256 = plan.GetProperty("planSha256").GetString();
        var saved = call("ae_vmd_edit", new { packId, path, sourceSha256, targetPackId, targetPath, changes, confirm = true, expectedSha256 });
        Assert.That(saved.GetProperty("savedToFolder").GetBoolean(), Is.True);
        Assert.That(call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString(), Is.EqualTo(sourceSha256));
        var sourceXml = XDocument.Parse(call("ae_read_text", new { packId, path, limit = 10000 }).GetProperty("text").GetString()!);
        var targetXml = XDocument.Parse(call("ae_read_text", new { packId = targetPackId, path = targetPath, limit = 10000 }).GetProperty("text").GetString()!);
        static string[] Untouched(XDocument doc) => doc.Root!.Elements("SLOT")
            .Where(e => (string?)e.Attribute("name") is not ("body" or "head")).Select(e => e.ToString()).ToArray();
        Assert.That(Untouched(targetXml), Is.EqualTo(Untouched(sourceXml)));
        return saved.GetProperty("sha256").GetString()!;
    }

    private void CheckPackedVariant(Func<string, object, JsonElement> call, string packId, string sha256)
    {
        const string path = VariantPath;
        var tree = call("ae_vmd_tree", new { packId, path, limit = 100 });
        Assert.That(tree.GetProperty("sourceSha256").GetString(), Is.EqualTo(sha256));
        var nodes = tree.GetProperty("items").EnumerateArray().ToArray();
        Assert.That(nodes.Any(n => n.TryGetProperty("name", out var s) && s.GetString() == "head"), Is.False);
        var body = nodes.Single(n => n.TryGetProperty("name", out var s) && s.GetString() == "body");
        var mesh = nodes.Single(n => n.GetProperty("parentId").GetInt32() == body.GetProperty("nodeId").GetInt32());
        Assert.That(mesh.GetProperty("model").GetString(), Is.EqualTo(ModelPath));
        Assert.That(mesh.GetProperty("metadataCount").GetInt32(), Is.EqualTo(1));
        var scan = call("ae_check_model_dependencies", new { packId, path, issuesOnly = true });
        Assert.That(scan.GetProperty("summary").GetProperty("ready").GetBoolean(), Is.True, scan.GetRawText());
        var model = ui.Invoke(() => new VariantMeshCompositionResolver(Packs).Resolve(Packs.FindFile(path)!));
        Assert.That(model.HasRenderableContent, Is.True, string.Join(", ", model.Diagnostics));
        var child = model.Root!.Slots.Single(s => s.Name == "body").SelectedChild!;
        Assert.That(child.ModelReference, Is.EqualTo(ModelPath));
        Assert.That(child.ResolvedModelReference?.ModelAsset?.FirstLod.Count, Is.EqualTo(4), string.Join(", ", model.Diagnostics));
        var composition = call("ae_vmd_composition", new { packId, path });
        var row = composition.GetProperty("items").EnumerateArray().Single(e => e.TryGetProperty("slot", out var s) && s.GetString() == "body");
        Assert.That(row.GetProperty("reference").GetProperty("path").GetString(), Is.EqualTo(child.ModelReference));
        Assert.That(row.GetProperty("reference").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(row.GetProperty("geometry").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(composition.GetProperty("summary").GetProperty("visibleModels").GetInt32(), Is.EqualTo(2));
        TestContext.Out.WriteLine($"Reopened VMD with 4 body meshes: {scan.GetProperty("summary")}");
    }
}
