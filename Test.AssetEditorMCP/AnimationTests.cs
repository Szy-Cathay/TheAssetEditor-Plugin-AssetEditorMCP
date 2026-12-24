using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using Shared.ByteParsing;
using Shared.GameFormats.Animation;
using Shared.GameFormats.AnimationPack;
using Shared.GameFormats.RigidModel.Transforms;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string SampleTool = "ae_animation_sample", TrimTool = "ae_animation_trim",
        IndexTool = "ae_animpack_entries", EntryTool = "ae_animpack_edit";

    private static byte[] SampleClip(uint version = 7)
    {
        var part = new AnimationFile.AnimationPart
        {
            TranslationMappings = [new(0), new(-1)],
            RotationMappings = [new(-1), new(10000)],
            StaticFrame = new() { Quaternion = [new RmvVector4(0, 0, 0, 1)] }
        };
        for (int i = 0; i < 7; ++i)
            part.DynamicFrames.Add(new() { Transforms = [new RmvVector3(i, 0, i * 0.25f)] });
        return AnimationFile.ConvertToBytes(new()
        {
            Header = new() { Version = version, FrameRate = 20, SkeletonName = "fixture", AnimationTotalPlayTimeInSec = 0.3f },
            Bones = [new() { Name = "root", Id = 0, ParentId = -1 }, new() { Name = "child", Id = 1, ParentId = 0 }],
            AnimationParts = [part]
        });
    }

    private static byte[] SampleBundle()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(3);
        foreach (var name in new[] { "a/pose.anim", "other/条目.bin", "unknown.blob" })
        {
            var bytes = name.EndsWith(".anim") ? SampleClip() : new byte[] { 1, 2, 3, 4 };
            writer.Write(new AnimationEntryMetaData { Name = name, Size = bytes.Length }.ToByteArray());
            writer.Write(bytes);
        }
        return stream.ToArray();
    }

    private JsonElement CommitNew(string tool, object preview)
    {
        var plan = client.Call(tool, preview);
        Assert.That(plan.GetProperty("applied").GetBoolean(), Is.False);
        var args = JsonSerializer.Deserialize<Dictionary<string, object>>(JsonSerializer.Serialize(preview))!;
        args["confirm"] = true;
        args["expectedSha256"] = "old";
        client.Reject(tool, args);
        args["expectedSha256"] = PlanHash(plan);
        var result = client.Call(tool, args);
        Assert.That(result.GetProperty("written").GetProperty("sha256").GetString(),
            Is.EqualTo(plan.GetProperty("plan").GetProperty("sha256").GetString()));
        client.Reject(tool, args);
        return result;
    }

    [TestCase(7)]
    [TestCase(8)]
    public void TrimPreservesDynamicAndStaticTracksAndRequiresFreshPlan(int version)
    {
        var packId = NewPack();
        const string path = "source.anim";
        var targetPath = $"clip-v{version}.anim";
        ImportFixture(packId, path, SampleClip((uint)version));
        var first = client.Call(SampleTool, new { packId, path, frame = 2, limit = 1 });
        Assert.That(first.GetProperty("nextOffset").GetInt32(), Is.EqualTo(1));
        Assert.That(first.GetProperty("bones")[0].GetProperty("translation")[0].GetSingle(), Is.EqualTo(2f));
        var second = client.Call(SampleTool, new { packId, path, frame = 3, offset = 1 });
        Assert.That(second.GetProperty("bones")[0].GetProperty("rotationType").GetString(), Is.EqualTo("Static"));
        Assert.That(second.GetProperty("bones")[0].TryGetProperty("translation", out _), Is.False);
        client.Reject(SampleTool, new { packId, path, part = 1 });
        client.Reject(SampleTool, new { packId, path, frame = 7 });
        client.Reject(TrimTool, new { packId, path, firstFrame = 6, lastFrame = 4, targetPackId = packId, targetPath });
        CommitNew(TrimTool, new { packId, path, firstFrame = 2, lastFrame = 5, targetPackId = packId, targetPath });
        for (var n = 0; n < 4; n++)
        {
            var a = client.Call(SampleTool, new { packId, path, frame = n + 2 });
            var b = client.Call(SampleTool, new { packId, path = targetPath, frame = n });
            Assert.That(JsonElement.DeepEquals(a.GetProperty("bones"), b.GetProperty("bones")), Is.True);
            Assert.That(b.GetProperty("frameCount").GetInt32(), Is.EqualTo(4));
            Assert.That(b.GetProperty("duration").GetSingle(), Is.EqualTo(.15f).Within(1e-6));
            Assert.That(a.GetProperty("sourceSha256").GetString(), Is.EqualTo(first.GetProperty("sourceSha256").GetString()));
        }
    }

    [Test]
    public void MultiPartClipSupportsGlobalAndLocalFramesAcrossACut()
    {
        var file = AnimationFile.Create(new ByteChunk(SampleClip(8)));
        var end = AnimationFile.Create(new ByteChunk(SampleClip(8))).AnimationParts[0];
        end.DynamicFrames.Reverse();
        file.AnimationParts.Add(end);
        file.Header.AnimationTotalPlayTimeInSec = 13f / 20;
        var packId = NewPack();
        const string path = "segmented.anim", targetPath = "crossing.anim";
        ImportFixture(packId, path, AnimationFile.ConvertToBytes(file));
        var global = client.Call(SampleTool, new { packId, path, frame = 9 });
        var local = client.Call(SampleTool, new { packId, path, part = 1, frame = 2 });
        Assert.That(JsonElement.DeepEquals(global, local), Is.True);
        Assert.That(global.GetProperty("frameCount").GetInt32(), Is.EqualTo(14));
        client.Reject(TrimTool, new { packId, path, firstFrame = 6, lastFrame = 10, targetPackId = packId, targetPath });
        client.Reject(TrimTool, new { packId, path, firstFrame = 5, lastFrame = 5, targetPackId = packId, targetPath });
        CommitNew(TrimTool, new { packId, path, firstFrame = 4, lastFrame = 10, targetPackId = packId, targetPath });
        var cut = client.Call(SampleTool, new { packId, path = targetPath, frame = 5 });
        Assert.That(cut.GetProperty("partFrames").Deserialize<int[]>(), Is.EqualTo(new[] { 3, 4 }));
        Assert.That(JsonElement.DeepEquals(global.GetProperty("bones"), cut.GetProperty("bones")), Is.True);
    }

    [Test]
    public void AnimationPackIndexIsSourceBoundAndPreservesOpaqueSiblings()
    {
        var packId = NewPack();
        const string path = "source.animpack";
        var bytes = SampleBundle();
        ImportFixture(packId, path, bytes);
        var summary = client.Call(IndexTool, new { packId, path, limit = 2 });
        var sourceSha256 = summary.GetProperty("sourceSha256").GetString();
        Assert.That(summary.GetProperty("nextOffset").GetInt32(), Is.EqualTo(2));
        client.Reject(EntryTool,new { packId,path,sourceSha256,index = 0, action = "rename", newName = "../unsafe.anim", targetPackId = packId, targetPath = "x.animpack" });
        client.Reject(EntryTool,new { packId,path,sourceSha256,index = 0, action = "rename", newName = "wrong.xml", targetPackId = packId, targetPath = "x.animpack" });
        CommitNew(EntryTool,new { packId,path,sourceSha256,index = 0, action = "rename", newName = "renamed.anim", targetPackId = packId, targetPath = "renamed.animpack" });
        var renamed = client.Call(IndexTool,new { packId,path = "renamed.animpack" }).GetProperty("items");
        Assert.That(renamed[0].GetProperty("name").GetString(),Is.EqualTo("renamed.anim"));
        for (int i = 0; i < 2; i++)
            Assert.That(renamed[i].GetProperty("sha256").GetString(),Is.EqualTo(summary.GetProperty("items")[i].GetProperty("sha256").GetString()));
        var child = client.Call(IndexTool, new { packId, path, query = "条目" }).GetProperty("items")[0];
        Assert.That(child.GetProperty("index").GetInt32(), Is.EqualTo(1));
        client.Reject(EntryTool, new { packId, path, sourceSha256 = "stale", index = 0, action = "extract", targetPackId = packId, targetPath = "x.anim" });
        client.Reject(EntryTool, new { packId, path, sourceSha256, index = 2, action = "extract", targetPackId = packId, targetPath = "x.exe" });
        CommitNew(EntryTool, new { packId, path, sourceSha256, index = 0, action = "extract", targetPackId = packId, targetPath = "pose.anim" });
        Assert.That(client.Call(SampleTool, new { packId, path = "pose.anim" }).GetProperty("frameCount").GetInt32(), Is.EqualTo(7));
        ImportFixture(packId, "new.bin", [5, 9, 7]);
        CommitNew(EntryTool, new { packId, path, sourceSha256, index = 1, action = "replace", replacementPackId = packId,
            replacementPath = "new.bin", targetPackId = packId, targetPath = "changed.animpack" });
        var changed = client.Call(IndexTool, new { packId, path = "changed.animpack" }).GetProperty("items");
        Assert.That(changed[1].GetProperty("size").GetInt32(), Is.EqualTo(3));
        CommitNew(EntryTool, new { packId, path, sourceSha256, index = 1, action = "remove", targetPackId = packId, targetPath = "short.animpack" });
        var shorter = client.Call(IndexTool, new { packId, path = "short.animpack" }).GetProperty("items");
        Assert.That(shorter.GetArrayLength(), Is.EqualTo(2));
        Assert.That(JsonElement.DeepEquals(shorter[0], changed[0]), Is.True);
        var original = client.Call(IndexTool, new { packId, path });
        var sibling = original.GetProperty("items")[2].GetProperty("sha256").GetString();
        Assert.That(shorter[1].GetProperty("sha256").GetString(), Is.EqualTo(sibling));
        Assert.That(changed[2].GetProperty("sha256").GetString(), Is.EqualTo(sibling));
        Assert.That(original.GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
    }

    [Test]
    public void AnimationBoundsAndReadOnlyChecks()
    {
        var packId = NewPack();
        const string path = "source.anim";
        var clip = SampleClip(8);
        ImportFixture(packId, path, clip);
        ImportFixture(packId, "truncated.anim", clip[..^1]);
        client.Reject(SampleTool, new { packId, path = "truncated.anim" });
        var invalid = SampleClip();
        BinaryPrimitives.WriteSingleLittleEndian(invalid.AsSpan(invalid.Length - 4), float.NaN);
        ImportFixture(packId, "invalid.anim", invalid);
        client.Reject(SampleTool, new { packId, path = "invalid.anim" });
        var data = new ByteChunk(clip);
        AnimationFile.GetAnimationHeader(data);
        BinaryPrimitives.WriteInt32LittleEndian(clip.AsSpan(data.Index), int.MaxValue);
        ImportFixture(packId, "count.anim", clip);
        client.Reject(SampleTool, new { packId, path = "count.anim" });
        ImportFixture(packId, "truncated.animpack", SampleBundle()[..^1]);
        client.Reject(IndexTool, new { packId, path = "truncated.animpack" });
        var key = NewClientKey();
        using var peer = new StdioClient(Plugin, key: key);
        try
        {
            SetClients([Profile("reader", key, allowUi: false, write: false)]);
            peer.Call(SampleTool, new { packId, path });
            Assert.That(peer.Reject(TrimTool, new { packId, path, firstFrame = 0, lastFrame = 1, targetPackId = packId,
                targetPath = "no.anim" }), Does.Contain("Read-only"));
        }
        finally { SetClients([], enabled: false, require: false); }
    }

    private static void CheckGameAnimations(Func<string, object, JsonElement> call, string targetPackId)
    {
        var packId = call("ae_resolve_asset", new { path = GeneralIdle }).GetProperty("packId").GetString();
        var original = call(SampleTool, new { packId, path = GeneralIdle, frame = 12, limit = 128 });
        const string targetPath = "mcp-tests/clip.anim";
        var plan = call(TrimTool, new { packId, path = GeneralIdle, firstFrame = 10, lastFrame = 14, targetPackId, targetPath });
        call(TrimTool, new { packId, path = GeneralIdle, firstFrame = 10, lastFrame = 14, targetPackId, targetPath,
            confirm = true, expectedSha256 = PlanHash(plan) });
        var sample = call(SampleTool, new { packId = targetPackId, path = targetPath, frame = 2, limit = 128 });
        Assert.That(JsonElement.DeepEquals(sample.GetProperty("bones"), original.GetProperty("bones")), Is.True);
        TestContext.Out.WriteLine($"Clip v{original.GetProperty("version")}, {original.GetProperty("boneCount")} bones, {original.GetProperty("frameCount")} frames: 10-14 trimmed and sampled.");
        var bundles = call("ae_search_assets", new { query = "animpack", extension = ".animpack", limit = 200 })
            .GetProperty("items").EnumerateArray().Where(b => b.GetProperty("bytes").GetInt64() is > 128 and < 16000000)
            .OrderBy(b => b.GetProperty("bytes").GetInt64()).ToArray();
        var bundle = bundles.First();
        var contents = call(IndexTool, new { packId = bundle.GetProperty("packId"), path = bundle.GetProperty("path"), limit = 2 });
        Assert.That(contents.GetProperty("entryCount").GetInt32(), Is.Positive);
        TestContext.Out.WriteLine($"Animpack {bundle.GetProperty("path")} has {contents.GetProperty("entryCount")} entries.");
    }
}
