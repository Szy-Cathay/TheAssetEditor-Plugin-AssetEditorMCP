using System.Text;
using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string VfxInfo = "ae_vfx_inspect", VfxEdit = "ae_vfx_edit";
    private const string EffectXml = """
        <vfx><emitters><emitter type="continuous_mesh" id="mist">
          <property name="speed" quality="0" value="3"/>
          <property name="speed" quality="2" value="7"/>
          <ranged_property name="life" quality="0" min="0.1" max="2"/>
          <property name="label" quality="0" value="非数值"/>
        </emitter></emitters></vfx>
        <vfx_references/>
        """;

    [TestCase(true, "Utf16Bom")]
    [TestCase(false, "Utf8")]
    public void EffectEditPreservesEncodingAndProtectsInheritedTiers(bool linked, string encoding)
    {
        var packId = NewPack();
        var path = $"vfx/source_{encoding}.xml";
        var targetPath = $"vfx/copy_{encoding}.xml";
        ImportFixture(packId, path, linked ? [..Encoding.Unicode.Preamble, ..Encoding.Unicode.GetBytes(EffectXml)] : Encoding.UTF8.GetBytes(EffectXml));
        var summary = client.Call(VfxInfo, new { packId, path, tier = 1, limit = 1 });
        var sourceSha256 = summary.GetProperty("sourceSha256").GetString();
        Assert.That(summary.GetProperty("nextOffset").GetInt32(), Is.EqualTo(1));
        Assert.That(summary.GetProperty("items")[0].GetProperty("inherited").GetBoolean(), Is.True);
        Assert.That(summary.GetProperty("encoding").GetString(), Is.EqualTo(encoding));
        client.Reject(VfxEdit, new { packId, path, id = "mist", property = "speed", value = 4, sourceSha256 = "old", targetPackId = packId, targetPath });
        client.Reject(VfxEdit, new { packId, path, id = "mist", property = "label", value = 4, sourceSha256, targetPackId = packId, targetPath });
        client.Reject(VfxEdit, new { packId, path, id = "mist", property = "life", field = "min", value = 4, sourceSha256, targetPackId = packId, targetPath });
        client.Reject(VfxEdit, new { packId, path, id = "mist", property = "speed", value = 4, sourceSha256, targetPackId = packId, targetPath = "elsewhere.xml" });
        CommitNew(VfxEdit, new { packId, path, id = "mist", property = "speed", tier = 0, linked, value = 4.5f, sourceSha256, targetPackId = packId, targetPath });
        for (int tier = 0; tier < 3; ++tier)
        {
            var result = client.Call(VfxInfo, new { packId, path = targetPath, tier });
            Assert.That(result.GetProperty("encoding").GetString(), Is.EqualTo(encoding));
            var speed = result.GetProperty("items")[0].GetProperty("numericFields").GetProperty("value").GetString();
            Assert.That(speed, Is.EqualTo(tier == 2 ? "7" : tier == 0 || linked ? "4.5" : "3"));
        }
        Assert.That(client.Call(VfxInfo, new { packId, path }).GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
    }

    private static void CheckGameEffect(Func<string, object, JsonElement> call, string packId, string targetPackId)
    {
        var paths = call("ae_search_assets", new { packId, query = "smoke", extension = "xml", limit = 200 })
            .GetProperty("items").EnumerateArray().Select(x => x.GetProperty("path").GetString()!)
            .Where(x => x.StartsWith(@"vfx\", StringComparison.OrdinalIgnoreCase)).Order().Take(25);
        foreach (var path in paths)
        {
            var result = call(VfxInfo, new { packId, path });
            foreach (var row in result.GetProperty("items").EnumerateArray())
            {
                if (!row.GetProperty("numericFields").TryGetProperty("value", out var scalar) || !row.TryGetProperty("id", out var component))
                    continue;
                var id = component.GetString();
                var property = row.GetProperty("name").GetString();
                var original = float.Parse(scalar.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(id) || original < .01f || original > 10000f || original == 1)
                    continue;
                var value = original * .9f;
                const string targetPath = "vfx/mcp-preview.xml";
                var sourceSha256 = result.GetProperty("sourceSha256").GetString();
                var plan = call(VfxEdit, new { packId, path, sourceSha256, id, property, value, targetPackId, targetPath });
                var saved = call(VfxEdit, new { packId, path, sourceSha256, id, property, value, targetPackId, targetPath,
                    confirm = true, expectedSha256 = PlanHash(plan) });
                var copy = call(VfxInfo, new { packId = targetPackId, path = targetPath, id });
                Assert.That(copy.GetProperty("sourceSha256").GetString(), Is.EqualTo(saved.GetProperty("written").GetProperty("sha256").GetString()));
                TestContext.Out.WriteLine($"VFX {path}, {id}/{property}: {original} to {value}. {copy.GetProperty("encoding")}");
                return;
            }
        }
        Assert.Fail("No scalar smoke effect found.");
    }
}
