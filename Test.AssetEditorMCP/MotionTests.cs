using System.Text.Json;
using Shared.ByteParsing;
using Shared.GameFormats.Animation;
using Test.TestingUtility.Shared;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string RetargetTool = "ae_animation_retarget", RiderTool = "ae_animation_rider";

    private void CheckGameMotion(Func<string, object, JsonElement> call, string packId, string targetPackId)
    {
        const string skeletonPath = @"animations\skeletons\humanoid01.anim";
        var transfer = new { packId, path = GeneralIdle, skeletonPackId = packId, skeletonPath,
            targetPackId, targetPath = "mcp-tests/remapped.anim" };
        var plan = call(RetargetTool, transfer);
        var settings = plan.GetProperty("plan").GetProperty("details").GetProperty("settings");
        TestContext.Out.WriteLine($"Motion mapped {settings.GetProperty("matched")} bones, {settings.GetProperty("unmapped")} unmatched.");
        call(RetargetTool, new { packId, transfer.path, transfer.skeletonPackId, skeletonPath, targetPackId, transfer.targetPath,
            confirm = true, expectedSha256 = PlanHash(plan) });
        var read = call(SampleTool, new { packId = targetPackId, path = transfer.targetPath, frame = 12 });
        Assert.That(read.GetProperty("skeletonName").GetString(), Is.EqualTo("humanoid01"));
        Assert.That(read.GetProperty("frameCount").GetInt32(), Is.EqualTo(105));

        var mountPath = ui.Invoke(() => VanillaRiders.Set(Packs, VanillaRiders.MountSet).Entries.First(x => x.SlotName == "WALK_1").AnimationFile);
        var path = ui.Invoke(() => VanillaRiders.Set(Packs, VanillaRiders.AttachedSet).Entries.First(x => x.SlotName == "RIDER_WALK_1").AnimationFile);
        TestContext.Out.WriteLine($"Motion rider {path}, mount {mountPath}.");
        var techPath = VanillaRiders.TechSkeleton;
        var attachBone = VanillaRiders.AttachBone;
        const string direction = "synchronized", targetPath = "mcp-tests/rider.anim";
        var preview = call(RiderTool, new { packId, path, mountPackId = packId, mountPath, techPackId = packId, techPath,
            attachBone, direction, targetPackId, targetPath });
        var metadata = preview.GetProperty("plan").GetProperty("details");
        Assert.That(metadata.GetProperty("settings").GetProperty("inputRootAtOrigin").GetBoolean(), Is.True);
        call(RiderTool, new { packId, path, mountPackId = packId, mountPath, techPackId = packId, techPath, attachBone,
            direction, targetPackId, targetPath, confirm = true, expectedSha256 = PlanHash(preview) });
        var ride = call(SampleTool, new { packId = targetPackId, path = targetPath, frame = 2 });
        Assert.That(ride.GetProperty("frameCount").GetInt32(), Is.EqualTo(metadata.GetProperty("frameCount").GetInt32()));
        var reverse = call(RiderTool, new { packId = targetPackId, path = targetPath, mountPackId = packId, mountPath, techPackId = packId,
            techPath, attachBone, direction = "attached", targetPackId, targetPath = "mcp-tests/back.anim" });
        Assert.That(reverse.GetProperty("plan").GetProperty("details").GetProperty("settings").GetProperty("inputRootAtOrigin").GetBoolean(), Is.False);
        call(RiderTool, new { packId = targetPackId, path = targetPath, mountPackId = packId, mountPath, techPackId = packId,
            techPath, attachBone, direction = "attached", targetPackId, targetPath = "mcp-tests/back.anim",
            confirm = true, expectedSha256 = PlanHash(reverse) });
        float maxError = 0;
        var length = ride.GetProperty("frameCount").GetInt32();
        foreach (int frame in new[] { 0, length / 2, length - 1 })
        {
            var original = call(SampleTool, new { packId, path, frame, limit = 128 }).GetProperty("bones");
            var restored = call(SampleTool, new { packId = targetPackId, path = "mcp-tests/back.anim", frame, limit = 128 }).GetProperty("bones");
            Assert.That(restored.GetArrayLength(), Is.EqualTo(original.GetArrayLength()));
            for (var i = 0; i < original.GetArrayLength(); ++i)
            {
                if (!original[i].TryGetProperty("translation", out var translation))
                    continue;
                var actual = restored[i].GetProperty("translation");
                for (int axis = 0; axis < 3; axis++)
                    maxError = Math.Max(maxError, Math.Abs(translation[axis].GetSingle() - actual[axis].GetSingle()));
            }
        }
        TestContext.Out.WriteLine($"Motion synchronized {length} frames. Roundtrip translation error {maxError}.");
        Assert.That(maxError, Is.LessThan(.005f));
    }

    [Test]
    public void NativeRetargetAndRiderConversionUseNewFiles()
    {
        var packId = NewPack();
        const string path = "source_motion.anim", skeletonPath = "other.anim";
        ImportFixture(packId, "animations/skeletons/fixture.anim", BindClip());
        ImportFixture(packId, path, SampleClip());
        var target = AnimationFile.Create(new ByteChunk(BindClip()));
        target.Header.SkeletonName = "other";
        target.Bones[1].Name = "joint";
        ImportFixture(packId, skeletonPath, AnimationFile.ConvertToBytes(target));
        var caps = client.Call("ae_get_capabilities");
        Assert.That(caps.GetProperty("retargetPluginLoaded").GetBoolean() && caps.GetProperty("riderPluginLoaded").GetBoolean(), Is.True);
        const string targetPath = "retargeted.anim";
        client.Reject(RetargetTool, new { packId, path, skeletonPackId = packId, skeletonPath, targetPackId = packId, targetPath });
        var links = new[] { new { target = "joint", source = "child" } };
        var output = CommitNew(RetargetTool, new { packId, path, skeletonPackId = packId, skeletonPath, targetPackId = packId, targetPath, links });
        Assert.That(output.GetProperty("plan").GetProperty("details").GetProperty("settings").GetProperty("matched").GetInt32(), Is.EqualTo(2));
        var read = client.Call(SampleTool, new { packId, path = targetPath, frame = 3 });
        Assert.That(read.GetProperty("skeletonName").GetString(), Is.EqualTo("other"));
        Assert.That(read.GetProperty("bones")[0].GetProperty("translation")[0].GetSingle(), Is.EqualTo(3f).Within(.001f));
        Assert.That(read.GetProperty("bones")[1].GetProperty("name").GetString(), Is.EqualTo("joint"));
        const string attached = "attached.anim";
        client.Reject(RiderTool, new { packId, path, mountPackId = packId, mountPath = path, techPackId = packId, techPath = skeletonPath,
            attachBone = "missing", direction = "attached", targetPackId = packId, targetPath = attached });
        CommitNew(RiderTool, new { packId, path, mountPackId = packId, mountPath = path, techPackId = packId, techPath = skeletonPath,
            attachBone = "joint", direction = "attached", targetPackId = packId, targetPath = attached });
        CommitNew(RiderTool, new { packId, path = attached, mountPackId = packId, mountPath = path, techPackId = packId, techPath = skeletonPath,
            attachBone = "joint", direction = "synchronized", targetPackId = packId, targetPath = "synced.anim" });
        for (var frame = 0; frame < 7; ++frame)
        {
            var pose = client.Call(SampleTool, new { packId, path = attached, frame });
            var root = pose.GetProperty("bones")[0].GetProperty("translation").Deserialize<float[]>();
            Assert.That(root, Is.EqualTo(new float[3]));
            var synced = client.Call(SampleTool, new { packId, path = "synced.anim", frame });
            Assert.That(synced.GetProperty("bones")[0].GetProperty("translation")[0].GetSingle(), Is.EqualTo((float)frame).Within(.001f));
        }
    }
}
