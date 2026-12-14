using System.IO;
using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private void ImportVariantGeometry(string packId, params string[] paths)
    {
        var source = Directory.EnumerateFiles(Path.Combine(Root, "TheAssetEditor", "Data"),
            "att_celts_large_curved_flat_boss_for_medium_shield.rigid_model_v2", SearchOption.AllDirectories).Single();
        var fileName = paths[0];
        File.Copy(source, Path.Combine(exchange, fileName));
        foreach (var path in paths)
            client.Call("ae_import_asset", new { packId, path, fileName });
    }

    [Test]
    public void SharedVariantSlotsKeepIndependentSelectionsWhenAnEarlierBranchChanges()
    {
        const string tool = "ae_vmd_composition", path = "double.variantmeshdefinition", child = "shared.variantmeshdefinition";
        const string first = "branch-first.rigid_model_v2", second = "branch-second.rigid_model_v2";
        var packId = NewPack();
        ImportVariantGeometry(packId, first, second);
        var text = $"""
            <VARIANT_MESH><SLOT name="detail">
              <VARIANT_MESH model="{first}"/><VARIANT_MESH model="{second}"/>
            </SLOT></VARIANT_MESH>
            """;
        client.Call("ae_write_text", new { packId, path = child, text });
        var parent = $"""
            <VARIANT_MESH>
              <SLOT name="left"><VARIANT_MESH_REFERENCE definition="{child}"/><VARIANT_MESH_REFERENCE definition="{first}"/></SLOT>
              <SLOT name="right"><VARIANT_MESH_REFERENCE definition="{child}"/></SLOT>
            </VARIANT_MESH>
            """;
        var sourceSha256 = client.Call("ae_write_text", new { packId, path, text = parent }).GetProperty("sha256").GetString();
        var initial = client.Call(tool, new { packId, path });
        var rows = initial.GetProperty("items");
        static string Key(JsonElement row) => row.GetProperty("slotKey").GetString()!;
        static string Geometry(JsonElement row) => row.GetProperty("geometry").GetProperty("path").GetString()!;
        Assert.That(rows[3].GetProperty("nodePath").Deserialize<int[]>(), Is.EqualTo(new[] { 3, 2 }));
        Assert.That(rows[6].GetProperty("nodePath").Deserialize<int[]>(), Is.EqualTo(new[] { 6, 2 }));
        Assert.That(Key(rows[3]), Is.Not.EqualTo(Key(rows[6])));
        Assert.That(Key(client.Call(tool, new { packId, path, offset = 6, limit = 1 }).GetProperty("items")[0]), Is.EqualTo(Key(rows[6])));
        var right = new { slotKey = Key(rows[6]), candidateNodeId = 4 };
        var left = new { slotKey = Key(rows[3]), candidateNodeId = 4 };
        var changed = client.Call(tool, new { packId, path, choices = new[] { right } }).GetProperty("items");
        Assert.That(Geometry(changed[3]), Is.EqualTo(first));
        Assert.That(Geometry(changed[6]), Is.EqualTo(second));
        var switched = client.Call(tool, new { packId, path, sourceSha256, candidateNodeIds = new[] { 4 },
            choices = new[] { right } }).GetProperty("items");
        Assert.That(switched.GetArrayLength(), Is.EqualTo(5));
        Assert.That(Key(switched[4]), Is.EqualTo(right.slotKey));
        Assert.That(Geometry(switched[4]), Is.EqualTo(second));
        var parentChoice = new { slotKey = Key(rows[1]), candidateNodeId = 4 };
        client.Reject(tool, new { packId, path, choices = new[] { parentChoice, left } });
        client.Reject(tool, new { packId, path, choices = new[] { right, right } });
        client.Reject(tool, new { packId, path, choices = new[] { new { right.slotKey, candidateNodeId = 2 } } });
        client.Reject(tool, new { packId, path, sourceSha256, candidateNodeIds = new[] { 3 }, choices = new[] { parentChoice } });
        Assert.That(client.Call(tool, new { packId, path }).GetRawText(), Is.EqualTo(initial.GetRawText()));

        // Identical XML loaded from a higher priority provider also invalidates old choices.
        var overlay = NewPack();
        var written = client.Call("ae_write_text", new { packId = overlay, path = child, text });
        Assert.That(client.Reject(tool, new { packId, path, choices = new[] { right } }), Does.Contain("Stale"));
        var refreshed = client.Call(tool, new { packId, path }).GetProperty("items");
        Assert.That(Key(refreshed[1]), Is.EqualTo(parentChoice.slotKey));
        Assert.That(Key(refreshed[6]), Is.Not.EqualTo(right.slotKey));
        client.Call("ae_write_text", new { packId = overlay, path = child, text = text + "\n",
            expectedSha256 = written.GetProperty("sha256").GetString() });
        var stale = new { slotKey = Key(refreshed[6]), candidateNodeId = 4 };
        Assert.That(client.Reject(tool, new { packId, path, choices = new[] { stale } }), Does.Contain("Stale"));
    }

    [Test]
    public void VariantIssuesTraceNestedMaterialAndOnlySuggestExactFilenames()
    {
        const string path = "maps.variantmeshdefinition", child = "nested-maps.variantmeshdefinition";
        const string model = "maps.wsmodel", geometry = "maps.rigid_model_v2", material = "maps.xml.material";
        const string missing = @"wrong\fabric-test.dds", correct = @"correct\fabric-test.dds";
        var packId = NewPack();
        ImportVariantGeometry(packId, geometry);
        void Write(string path, string text) => client.Call("ae_write_text", new { packId, path, text });
        Write(path, $"<VARIANT_MESH model=\"{child}\"/>");
        Write(child, $"<VARIANT_MESH><SLOT name=\"cloth\"><VARIANT_MESH model=\"{model}\"/></SLOT></VARIANT_MESH>");
        var bindings = string.Concat(Enumerable.Range(0, 4).Select(i =>
            $"<material lod_index=\"{i}\" part_index=\"0\">{material}</material>"));
        Write(model, $"<model><geometry>{geometry}</geometry><materials>{bindings}</materials></model>");
        Write(material, $"<material><textures><texture><slot>t_xml_material_map</slot><source>{missing}</source></texture></textures></material>");
        Write(correct + ".bak", "ignore");
        const string fileName = "fabric-test.dds";
        File.Copy(Path.Combine(Root, "TheAssetEditor", "Data", "Karl_and_celestialgeneral_Pack", "commontextures", "default_black.dds"),
            Path.Combine(exchange, fileName));
        client.Call("ae_import_asset", new { packId, path = correct, fileName });
        var basic = client.Call("ae_vmd_issues", new { packId, path, limit = 50 });
        var issues = basic.GetProperty("items").EnumerateArray().ToArray();
        var index = Array.FindIndex(issues, i => i.GetProperty("path").GetString() == missing);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), basic.GetRawText());
        var issue = issues[index];
        Assert.That(issue.TryGetProperty("sameName", out _), Is.False);
        Assert.That(issue.GetProperty("selected").GetBoolean(), Is.True);
        Assert.That(issue.GetProperty("sourceNodeId").GetInt32(), Is.EqualTo(3));
        Assert.That(issue.GetProperty("textureSlot").GetString(), Is.EqualTo("t_xml_material_map"));
        Assert.That(issue.GetProperty("trace").Deserialize<string[]>(), Is.EqualTo(new[] { path, child, model, material, missing }));
        var page = client.Call("ae_vmd_issues", new { packId, path, offset = index, limit = 1, findMatches = true });
        var suggestions = page.GetProperty("items")[0].GetProperty("sameName").GetProperty("items");
        Assert.That(suggestions.GetArrayLength(), Is.EqualTo(1));
        Assert.That(suggestions[0].GetProperty("path").GetString(), Is.EqualTo(correct));
        Assert.That(suggestions[0].GetProperty("packId").GetString(), Is.EqualTo(packId));
        client.Reject("ae_asset_info", new { packId, path = missing });

        var overlay = NewPack();
        client.Call("ae_import_asset", new { packId = overlay, path = correct, fileName });
        JsonElement Matches() => client.Call("ae_vmd_issues", new { packId, path, offset = index, limit = 1, findMatches = true })
            .GetProperty("items")[0].GetProperty("sameName");
        var effective = Matches();
        Assert.That(effective.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
        Assert.That(effective.GetProperty("items")[0].GetProperty("packId").GetString(), Is.EqualTo(overlay));
        Assert.That(effective.GetProperty("truncated").GetBoolean(), Is.False);
        for (var i = 0; i < 5; i++)
            client.Call("ae_import_asset", new { packId = overlay, path = $"other-{i}/{fileName}", fileName });
        var limited = Matches();
        Assert.That(limited.GetProperty("items").GetArrayLength(), Is.EqualTo(5));
        Assert.That(limited.GetProperty("truncated").GetBoolean(), Is.True);
    }

    [Test]
    public void VariantIssuesDiagnoseRejectedChoicesAndKeepFailedBranchOrigins()
    {
        const string path = "rejected.variantmeshdefinition", broken = "bad-branch.variantmeshdefinition";
        var packId = NewPack();
        var text = $"""
            <VARIANT_MESH>
              <SLOT name="options"><VARIANT_MESH_REFERENCE definition="{broken}"/><VARIANT_MESH_REFERENCE definition="other.wsmodel"/></SLOT>
              <SLOT name="cycle"><VARIANT_MESH_REFERENCE definition="{path}"/></SLOT>
            </VARIANT_MESH>
            """;
        client.Call("ae_write_text", new { packId, path, text });
        client.Call("ae_write_text", new { packId, path = broken, text = "<VARIANT_MESH model=\"x.wsmodel\"/>" });
        var initial = client.Call("ae_vmd_composition", new { packId, path });
        Assert.That(initial.GetProperty("issueCount").GetInt32(), Is.EqualTo(3));
        var choices = new[] { new { slotKey = initial.GetProperty("items")[1].GetProperty("slotKey").GetString(), candidateNodeId = 3 } };
        Assert.That(client.Reject("ae_vmd_composition", new { packId, path, choices }), Does.Contain("ae_vmd_issues"));
        const string tool = "ae_vmd_issues";
        var page = client.Call(tool, new { packId, path, choices, limit = 1, findMatches = true });
        Assert.That(page.GetProperty("total").GetInt32(), Is.EqualTo(2));
        Assert.That(page.GetProperty("missing").GetInt32(), Is.EqualTo(1));
        Assert.That(page.GetProperty("selected").GetInt32(), Is.Zero);
        Assert.That(page.GetProperty("nextOffset").GetInt32(), Is.EqualTo(1));
        var issue = page.GetProperty("items")[0];
        Assert.That(issue.GetProperty("trace").Deserialize<string[]>(), Is.EqualTo(new[] { path, broken, "x.wsmodel" }));
        Assert.That(issue.GetProperty("sameName").GetProperty("skipped").GetString(), Does.Contain("short"));
        var cycle = client.Call(tool, new { packId, path, choices, offset = 1, limit = 1 });
        Assert.That(cycle.GetProperty("items")[0].GetProperty("detail").GetString(), Does.Contain("Cyclic"));
        Assert.That(cycle.TryGetProperty("nextOffset", out _), Is.False);
        client.Reject(tool, new { packId, path, offset = -1 });
        client.Reject(tool, new { packId, path, limit = 51 });
        client.Reject(tool, new { packId, path, limit = 11, findMatches = true });
    }
}
