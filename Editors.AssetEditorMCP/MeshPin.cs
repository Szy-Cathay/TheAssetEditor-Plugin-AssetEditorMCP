using System.Text.Json;
using GameWorld.Core.Animation;
using GameWorld.Core.Rendering.Geometry;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.Events;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object PinMesh(Request r, MainEditableNode main, Rmv2MeshNode mesh, Dictionary<string,Rmv2MeshNode> all, KitbashHistory history)
    {
        var options = r.Options!.Value.Deserialize<PinOptions>(Protocol.Json)!;
        if (!all.TryGetValue(options.FromNodeId, out var donor) || donor == mesh ||
            (uint)options.VertexId >= donor.Geometry.VertexCount() || donor.Geometry.WeightCount == 0 ||
            mesh.AttachmentBoneResolver != null || mesh.AttachmentOuterWorld != Matrix.Identity)
            throw new ArgumentException("Choose a different weighted donor and an unattached target.");
        var skeleton = main.SkeletonNode.Skeleton;
        if (skeleton == null || !string.Equals(skeleton.SkeletonName, donor.Geometry.SkeletonName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The main skeleton must match the donor.");
        var original = mesh.Geometry;
        var sourceSha256 = GeometryHash(original);
        RequireSource(r, sourceSha256);
        var v = donor.Geometry.GetVertexExtented(options.VertexId);
        var plan = new { r.TabId, nodeId = Id(mesh), sourceSha256, donor = options.FromNodeId, donorSha256 = GeometryHash(donor.Geometry),
            options.VertexId, skeleton.SkeletonName, vertices = original.VertexCount(), beforePivot = Values(mesh.PivotPoint),
            vertexFormat = donor.Geometry.VertexFormat.ToString(), boneIndices = v.GetBoneIndexs(), weights = v.GetBoneWeights() };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(plan, Protocol.Json));
        if (!r.Confirm) return new { plan, planSha256, applied = false };
        if (!string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Review the current pin plan.");
        var after = original.Clone();
        try
        {
            after.ChangeVertexType(donor.Geometry.VertexFormat, false);
            after.UpdateSkeletonName(donor.Geometry.SkeletonName);
            for (int i = 0; i < after.VertexCount(); ++i)
            {
                after.SetVertexBlendIndex(i, v.BlendIndices);
                after.SetVertexWeights(i, v.BlendWeights);
            }
            after.RebuildVertexBuffer();
            var edit = new PinEdit(mesh, original, after, skeleton.AnimationPlayer);
            history.Apply(r, edit);
            return new { plan, planSha256, applied = true, edit.UndoId };
        }
        catch
        {
            if (mesh.Geometry != after) after.Dispose();
            throw;
        }
    }
}

internal sealed class PinEdit(Rmv2MeshNode mesh, MeshObject before, MeshObject after, AnimationPlayer player) : MeshEdit("Pin mesh to vertex")
{
    private readonly Vector3 oldPivot = mesh.PivotPoint;
    private readonly AnimationPlayer? oldPlayer = mesh.AnimationPlayer;
    public override void Redo() => Swap(before, after, Vector3.Zero, player);
    public override void Undo() => Swap(after, before, oldPivot, oldPlayer);
    private void Swap(MeshObject from, MeshObject to, Vector3 pivot, AnimationPlayer? playback)
    {
        if (mesh.Geometry != from || mesh.Parent == null)
            throw new CommandHistoryMismatchException("Pin target changed.");
        to.EnsureGraphicsResourcesCreated();
        mesh.Geometry = to;
        mesh.PivotPoint = pivot;
        mesh.AnimationPlayer = playback!;
        from.RemoveGraphicsCardResources();
    }
}
