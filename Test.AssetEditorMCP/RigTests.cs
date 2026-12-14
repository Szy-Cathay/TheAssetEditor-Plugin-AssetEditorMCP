using System.IO;
using System.Text.Json;
using Shared.GameFormats.Animation;
using Shared.GameFormats.RigidModel;
using Shared.GameFormats.RigidModel.Transforms;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string RigTool = "ae_skeleton_inspect", EditRigTool = "ae_skeleton_edit",
        SkinTool = "ae_kitbash_skin", WeightsTool = "ae_kitbash_set_weights";

    private static byte[] BindClip(uint version = 7)
    {
        var part = new AnimationFile.AnimationPart
        {
            TranslationMappings = [new(0), new(1)], RotationMappings = [new(0), new(1)]
        };
        for (int i = 0; i < 2; ++i)
            part.DynamicFrames.Add(new()
            {
                Transforms = [new RmvVector3(0, 0, 0), new RmvVector3(0, 1, 0)],
                Quaternion = [new RmvVector4(0, 0, 0, 1), new RmvVector4(0, 0, 0, 1)]
            });
        return AnimationFile.ConvertToBytes(new()
        {
            Header = new() { Version = version, FrameRate = 10, SkeletonName = "fixture", AnimationTotalPlayTimeInSec = .1f },
            Bones = [new() { Name = "root", Id = 0, ParentId = -1 }, new() { Name = "child", Id = 1, ParentId = 0 }],
            AnimationParts = [part]
        });
    }

    [TestCase(7)]
    [TestCase(8)]
    public void SkeletonOffsetRegeneratesInverseFromStoredPoseAndChecksBothPaths(int version)
    {
        var packId = NewPack();
        var path = $"bind{version}.anim";
        var targetPath = $"newrig{version}.anim";
        var inversePath = Path.ChangeExtension(targetPath, ".bone_inv_trans_mats");
        ImportFixture(packId, path, BindClip((uint)version));
        var result = client.Call(RigTool, new { packId, path });
        var sourceSha256 = result.GetProperty("sourceSha256").GetString();
        var input = new { packId, path, targetPackId = packId, targetPath, translation = new[] { .25, 0, 0 }, boneId = 0, sourceSha256 };
        var plan = client.Call(EditRigTool, input);
        client.Reject(EditRigTool, new { packId, path, targetPackId = packId, targetPath, input.translation,
            boneId = 1, sourceSha256, confirm = true, expectedSha256 = PlanHash(plan) });
        client.Reject(RigTool, new { packId, path = targetPath });
        var applied = client.Call(EditRigTool, new { packId, path, targetPackId = packId, targetPath, input.translation,
            boneId = 0, sourceSha256, confirm = true, expectedSha256 = PlanHash(plan) });
        var receipt = applied.GetProperty("receipt");
        Assert.That(client.Call(VerifyBatch, new { packId, receipt }).GetProperty("complete").GetBoolean(), Is.True);
        var newRig = client.Call(RigTool, new { packId, path = targetPath, inversePath });
        Assert.That(newRig.GetProperty("inverse").GetProperty("maxAbsoluteError").GetSingle(), Is.Zero);
        Assert.That(newRig.GetProperty("bones")[1].GetProperty("worldPosition").Deserialize<float[]>(), Is.EqualTo(new[] { .25f, 1f, 0f }));
        var oldRig = client.Call(RigTool, new { packId, path, inversePath });
        Assert.That(oldRig.GetProperty("inverse").GetProperty("outsideTolerance").GetInt32(), Is.EqualTo(2));
        Assert.That(oldRig.GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
        ImportFixture(packId, $"invalid{version}.bone_inv_trans_mats", [1, 0, 0, 0, 255, 255, 255, 255]);
        client.Reject(RigTool, new { packId, path, inversePath = $"invalid{version}.bone_inv_trans_mats" });
        ImportFixture(packId, $"busy{version}.bone_inv_trans_mats", [1, 2, 3]);
        client.Reject(EditRigTool, new { packId, path, targetPackId = packId, targetPath = $"busy{version}.anim",
            input.translation, boneId = 0, sourceSha256 });
        client.Reject("ae_asset_info", new { packId, path = $"busy{version}.anim" });
    }

    [Test]
    public void SkinEditsRejectUnweightedGeometry()
    {
        var (_, _, tabId, nodeId) = GeometryFixture();
        try
        {
            client.Reject(SkinTool, new { tabId, nodeId });
            client.Reject(WeightsTool, new { tabId, nodeId, sourceSha256 = "wrong", vertexIds = new[] { 0 }, boneIndices = new[] { 0 }, weights = new[] { 1f } });
        }
        finally { CloseFixtureModel(); }
    }

    private static void CheckGameRig(Func<string, object, JsonElement> call, string packId, string path, string targetPackId)
    {
        const string targetPath = "mcp-tests/rig_copy.anim";
        var rig = call(RigTool, new { packId, path, inversePath = Path.ChangeExtension(path, ".bone_inv_trans_mats") });
        var sourceSha256 = rig.GetProperty("sourceSha256").GetString();
        var translation = new[] { .03125f, 0f, 0f };
        var plan = call(EditRigTool, new { packId, path, sourceSha256, boneId = 1, translation, targetPackId, targetPath });
        call(EditRigTool, new { packId, path, sourceSha256, boneId = 1, translation, targetPackId, targetPath, confirm = true, expectedSha256 = PlanHash(plan) });
        CheckSavedRig(call, targetPackId);
        TestContext.Out.WriteLine($"Rig {rig.GetProperty("skeletonName")}, {rig.GetProperty("boneCount")} joints, source inverse {rig.GetProperty("inverse")}");
    }

    private static void CheckSavedRig(Func<string, object, JsonElement> call, string packId)
    {
        var read = call(RigTool, new { packId, path = "mcp-tests/rig_copy.anim", inversePath = "mcp-tests/rig_copy.bone_inv_trans_mats" });
        Assert.That(read.GetProperty("inverse").GetProperty("maxAbsoluteError").GetSingle(), Is.Zero);
        Assert.That(read.GetProperty("skeletonName").GetString(), Is.EqualTo("rig_copy"));
    }

    private void CheckGameSkin(Func<string, object, JsonElement> call, string tabId, string nodeId, string packId)
    {
        var summary = call(SkinTool, new { tabId, nodeId });
        int bones = summary.GetProperty("boneCount").GetInt32();
        var sourceSha256 = summary.GetProperty("sourceSha256").GetString();
        var vertexIds = new[] { 0, 1, 2 };
        var boneIndices = new[] { 1, 2 };
        var weights = new[] { 3f, 2f };
        client.Reject(WeightsTool, new { tabId, nodeId, sourceSha256, vertexIds, boneIndices = new[] { 0, bones }, weights });
        client.Reject(WeightsTool, new { tabId, nodeId, sourceSha256, vertexIds, boneIndices, weights = new[] { -1f, 1f } });
        client.Reject(WeightsTool, new { tabId, nodeId, sourceSha256, vertexIds, boneIndices = new[] { 1, 1 }, weights });
        var plan = call(WeightsTool, new { tabId, nodeId, sourceSha256, vertexIds, boneIndices, weights });
        var result = call(WeightsTool, new { tabId, nodeId, sourceSha256, vertexIds, boneIndices, weights, confirm = true, expectedSha256 = PlanHash(plan) });
        client.Reject(WeightsTool, new { tabId, nodeId, sourceSha256, vertexIds, boneIndices, weights });
        var read = call(GeometryTool, new { tabId, nodeId, ids = vertexIds });
        foreach (var v in read.GetProperty("items").EnumerateArray())
        {
            Assert.That(v.GetProperty("boneIndices")[0].GetInt32(), Is.EqualTo(1));
            Assert.That(v.GetProperty("weights")[0].GetSingle(), Is.EqualTo(.6f).Within(.0001f));
        }
        var undoId = EditId(result);
        call("ae_kitbash_undo", new { tabId, undoId });
        Assert.That(call(SkinTool, new { tabId, nodeId }).GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
        call("ae_kitbash_redo", new { tabId, undoId });
        var path = "mcp-tests/weights.wsmodel";
        var save = call("ae_kitbash_save_model", new { tabId, packId, path });
        call("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 = PlanHash(save) });
        var model = ModelFactory.Create().Load(File.ReadAllBytes(Path.Combine(exchange, "wh3-project", "mcp-tests", "weights.rigid_model_v2")));
        Assert.That(model.ModelList[0].Any(m => m.Mesh.VertexList.Take(3).All(v => v.BoneIndex[0] == 1 && v.BoneIndex[1] == 2 &&
            Math.Abs(v.BoneWeight[0] - .6f) <= .004f && Math.Abs(v.BoneWeight[1] - .4f) <= .004f)), Is.True);
        call("ae_kitbash_undo", new { tabId, undoId });
        Assert.That(call(SkinTool, new { tabId, nodeId }).GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
        TestContext.Out.WriteLine($"Skin {bones} bones, {summary.GetProperty("weightCount")} slots, 3 vertices at 60:40 verified through replay and RMV2.");
    }
}
