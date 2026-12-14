using System.IO;
using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string SaveOutfit = "ae_vmd_save_composition";

    [Test]
    public void SaveSharedVariantsAsIndependentCopiesWithContentAndPathGuards()
    {
        const string path = "outfit-base.variantmeshdefinition", child = "outfit-shared.variantmeshdefinition";
        const string targetPath = @"chosen\set.variantmeshdefinition";
        const string first = "outfit-one.rigid_model_v2", second = "outfit-two.rigid_model_v2";
        var packId = NewPack();
        var targetPackId = packId;
        ImportVariantGeometry(packId, first, second);
        // Satisfy the embedded texture references on this geometry in the temporary test pack.
        var scan = client.Call("ae_check_model_dependencies", new { packId, path = first, issuesOnly = true });
        const string fileName = "outfit-map.dds";
        File.Copy(Path.Combine(Root, "TheAssetEditor", "Data", "Karl_and_celestialgeneral_Pack", "commontextures", "default_black.dds"),
            Path.Combine(exchange, fileName));
        foreach (var map in scan.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("kind").GetString() == "texture")
            .Select(i => i.GetProperty("path").GetString()).Distinct())
            client.Call("ae_import_asset", new { packId, path = map, fileName });

        var nested = $"""
            <VARIANT_MESH mask0="keep"><SLOT name="fabric" probability="0.3">
              <VARIANT_MESH model="{first}"><META_DATA>左</META_DATA></VARIANT_MESH>
              <VARIANT_MESH model="{second}"><META_DATA>右</META_DATA></VARIANT_MESH>
            </SLOT></VARIANT_MESH>
            """;
        var childHash = client.Call("ae_write_text", new { packId, path = child, text = nested }).GetProperty("sha256").GetString();
        var xml = $"""
            <VARIANT_MESH><!-- preserve --><SLOT name="left" attach_point="hand">
              <VARIANT_MESH_REFERENCE definition="{child}" />
            </SLOT><SLOT name="right"><VARIANT_MESH model="{child}"/></SLOT>
            <SLOT name="empty"/></VARIANT_MESH>
            """;
        var sourceSha256 = client.Call("ae_write_text", new { packId, path, text = xml }).GetProperty("sha256").GetString();
        var rows = client.Call("ae_vmd_composition", new { packId, path }).GetProperty("items");
        var choices = new[] { new { slotKey = rows[6].GetProperty("slotKey").GetString(), candidateNodeId = 4 } };
        var plan = client.Call(SaveOutfit, new { packId, path, targetPackId, targetPath, sourceSha256, choices });
        var files = plan.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString()!).ToArray();
        Assert.That(files, Is.EqualTo(new[] { targetPath, @"chosen\set_parts\part_001.variantmeshdefinition",
            @"chosen\set_parts\part_002.variantmeshdefinition" }));
        Assert.That(plan.GetProperty("canWrite").GetBoolean(), Is.True, plan.GetRawText());
        Assert.That(plan.GetProperty("selectedSlots").GetInt32(), Is.EqualTo(4));
        var expectedSha256 = plan.GetProperty("planSha256").GetString();
        client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath, sourceSha256, choices, confirm = true });
        client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath, sourceSha256, confirm = true, expectedSha256 });
        client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath, sourceSha256 = "old", choices });
        client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath = path, sourceSha256, choices });
        client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath = "../bad.variantmeshdefinition", sourceSha256, choices });
        foreach (var file in files)
            client.Reject("ae_asset_info", new { packId, path = file });
        var commit = new { packId, path, targetPackId, targetPath, sourceSha256, choices, confirm = true, expectedSha256 };
        var saved = client.Call(SaveOutfit, commit);
        Assert.That(saved.GetProperty("needsPackSave").GetBoolean(), Is.True);
        client.Reject(SaveOutfit, commit);
        string Read(string path) => client.Call("ae_read_text", new { packId, path }).GetProperty("text").GetString()!;
        Assert.That(Read(path), Is.EqualTo(xml));
        Assert.That(Read(child), Is.EqualTo(nested));
        Assert.That(Read(files[0]), Does.Contain("<!-- preserve -->").And.Contain("attach_point=\"hand\"")
            .And.Contain("name=\"empty\"").And.Contain("definition=\"" + files[1]).And.Contain("model=\"" + files[2]));
        Assert.That(Read(files[1]), Does.Contain("左").And.Not.Contain("右").And.Contain(first).And.Not.Contain(second));
        Assert.That(Read(files[2]), Does.Contain("右").And.Not.Contain("左").And.Contain(second).And.Not.Contain(first)
            .And.Contain("probability=\"0.3\"").And.Contain("mask0=\"keep\""));
        var copy = client.Call("ae_vmd_composition", new { packId, path = targetPath }).GetProperty("items");
        Assert.That(copy[3].GetProperty("geometry").GetProperty("path").GetString(), Is.EqualTo(first));
        Assert.That(copy[6].GetProperty("geometry").GetProperty("path").GetString(), Is.EqualTo(second));

        // Changing only a discarded candidate keeps output bytes identical. Source hashes must still pin the plan.
        const string other = "other-set.variantmeshdefinition";
        var original = client.Call(SaveOutfit, new { packId, path, targetPackId, targetPath = other, sourceSha256 });
        client.Call("ae_write_text", new { packId, path = child, text = nested.Replace("右", "改"), expectedSha256 = childHash });
        Assert.That(client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath = other, sourceSha256,
            confirm = true, expectedSha256 = original.GetProperty("planSha256").GetString() }), Does.Contain("stale"));
        var next = client.Call(SaveOutfit, new { packId, path, targetPackId, targetPath = other, sourceSha256 });
        Assert.That(next.GetProperty("files")[2].GetProperty("sha256").GetString(),
            Is.EqualTo(original.GetProperty("files")[2].GetProperty("sha256").GetString()));
        var occupied = next.GetProperty("files")[2].GetProperty("path").GetString();
        client.Call("ae_write_text", new { packId, path = occupied, text = "protected" });
        client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath = other, sourceSha256,
            confirm = true, expectedSha256 = next.GetProperty("planSha256").GetString() });
        Assert.That(Read(occupied!), Is.EqualTo("protected"));
        client.Reject("ae_asset_info", new { packId, path = other });
        client.Reject("ae_asset_info", new { packId, path = next.GetProperty("files")[1].GetProperty("path").GetString() });

        // A cross-pack copy owns its definitions but still references the original mod's meshes.
        var destination = NewPack();
        const string externalPath = "outfit-external.variantmeshdefinition";
        client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath = externalPath, sourceSha256 });
        var cross = client.Call(SaveOutfit, new { packId, path, targetPackId = destination, targetPath = externalPath, sourceSha256 });
        Assert.That(cross.GetProperty("canWrite").GetBoolean(), Is.True);
        Assert.That(cross.GetProperty("dependencies").GetProperty("ready").GetBoolean(), Is.False);
        Assert.That(cross.GetProperty("dependencies").GetProperty("counts").GetProperty("external").GetInt32(), Is.Positive);
        client.Call(SaveOutfit, new { packId, path, targetPackId = destination, targetPath = externalPath, sourceSha256,
            confirm = true, expectedSha256 = cross.GetProperty("planSha256").GetString() });
        var external = client.Call("ae_vmd_composition", new { packId = destination, path = externalPath }).GetProperty("items");
        Assert.That(external[3].GetProperty("definition").GetProperty("packId").GetString(), Is.EqualTo(destination));
        Assert.That(external[3].GetProperty("geometry").GetProperty("packId").GetString(), Is.EqualTo(packId));
        Assert.That(client.Reject("ae_save_pack", new { packId = destination, fileName = "outfit-external.pack",
            modelPaths = new[] { externalPath }, confirm = true }), Does.Contain("external"));
    }

    [Test]
    public void SaveCompositionDoesNotSilentlyDropBrokenSlotsOrFillMissingReferences()
    {
        const string path = "outfit-broken.variantmeshdefinition", targetPath = "outfit-blocked.variantmeshdefinition";
        const string geometry = "outfit-blocked.rigid_model_v2", missing = "outfit-missing.variantmeshdefinition";
        var packId = NewPack();
        var targetPackId = packId;
        ImportVariantGeometry(packId, geometry);
        var text = $"<VARIANT_MESH model=\"{geometry}\"><SLOT name=\"unavailable\"><VARIANT_MESH model=\"{missing}\"/></SLOT></VARIANT_MESH>";
        var hash = client.Call("ae_write_text", new { packId, path, text }).GetProperty("sha256").GetString();
        Assert.That(client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath, sourceSha256 = hash }), Does.Contain("unresolved"));
        text = $"<VARIANT_MESH><SLOT name=\"body\"><VARIANT_MESH model=\"{missing}\"/>" +
            $"<VARIANT_MESH model=\"{geometry}\" decal_diffuse=\"outfit-blocked-map.dds\"/></SLOT></VARIANT_MESH>";
        var sourceSha256 = client.Call("ae_write_text", new { packId, path, text, expectedSha256 = hash }).GetProperty("sha256").GetString();
        Assert.That(client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath = missing, sourceSha256 }),
            Does.Contain("missing source reference"));
        var candidateNodeIds = new[] { 4 };
        Assert.That(client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath = missing, sourceSha256, candidateNodeIds }),
            Does.Contain("missing source reference"));
        var plan = client.Call(SaveOutfit, new { packId, path, targetPackId, targetPath, sourceSha256, candidateNodeIds });
        Assert.That(plan.GetProperty("canWrite").GetBoolean(), Is.False);
        Assert.That(plan.GetProperty("dependencies").GetProperty("ready").GetBoolean(), Is.False);
        Assert.That(client.Reject(SaveOutfit, new { packId, path, targetPackId, targetPath, sourceSha256, candidateNodeIds,
            confirm = true, expectedSha256 = plan.GetProperty("planSha256").GetString() }), Does.Contain("blocked"));
        client.Reject("ae_asset_info", new { packId, path = targetPath });
    }
}
