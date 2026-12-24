using System.IO;
using System.Text.Json;
using GameWorld.Core.Animation;
using GameWorld.Core.Components;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static GameSkeleton SkinRig(MainEditableNode main, Rmv2MeshNode mesh)
    {
        var skeleton = main.SkeletonNode.Skeleton;
        if (mesh.Geometry.WeightCount is not (2 or 4) || skeleton == null || skeleton.BoneCount is < 1 or > 256 ||
            !string.Equals(skeleton.SkeletonName, mesh.Geometry.SkeletonName, StringComparison.OrdinalIgnoreCase) ||
            !Ancestors(mesh).Contains(main) || mesh.AttachmentBoneResolver != null || mesh.AttachmentOuterWorld != Matrix.Identity)
            throw new ArgumentException("Use a weighted main mesh with a matching skeleton and no external attachment.");
        return skeleton;
    }

    private object InspectSkin(Request r)
    {
        var scene = Kitbash(Tab(r.TabId)) ?? throw new ArgumentException("Expected a Kitbash tab.");
        var main = scene.GetNodeByName<MainEditableNode>(SpecialNodes.EditableModel)
            ?? throw new InvalidOperationException("No editable model.");
        var nodeId = r.NodeIds!.Single();
        var mesh = scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>().SingleOrDefault(m => Id(m) == nodeId)
            ?? throw new ArgumentException("Refresh ae_kitbash_scene.");
        var skeleton = SkinRig(main, mesh);
        var geometry = mesh.Geometry;
        var sourceSha256 = GeometryHash(geometry);
        var influence = new int[skeleton.BoneCount];
        var invalid = new List<int>();
        for (var i = 0; i < geometry.VertexArray.Length; ++i)
        {
            var v = geometry.VertexArray[i];
            var indices = v.GetBoneIndexs();
            var weights = v.GetBoneWeights();
            float sum = 0;
            var valid = true;
            for (var j = 0; j < geometry.WeightCount; ++j)
            {
                var weight = weights[j];
                sum += weight;
                if (weight == 0)
                    continue;
                int id = indices[j];
                if (!float.IsFinite(weight) || weight < 0 || id < 0 || id >= influence.Length)
                    valid = false;
                else
                    influence[id]++;
            }
            if (!valid || Math.Abs(sum - 1) > .005f)
                invalid.Add(i);
        }
        return new
        {
            r.TabId, nodeId, sourceSha256, skeleton.SkeletonName, skeleton.BoneCount, geometry.WeightCount,
            vertexCount = geometry.VertexArray.Length, invalidVertices = invalid.Count, firstInvalidIds = invalid.Take(32).ToArray(),
            bones = skeleton.BoneNames.Select((name, id) => new { id, name, influencedVertices = influence[id] }).ToArray()
        };
    }

    private object ChangeWeights(Request r, MainEditableNode main, Rmv2MeshNode mesh, KitbashHistory history)
    {
        var skeleton = SkinRig(main, mesh);
        var geometry = mesh.Geometry;
        var sourceSha256 = GeometryHash(geometry);
        if (!string.Equals(sourceSha256, r.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Stale geometry. Refresh ae_kitbash_skin.");
        var options = r.Rig ?? throw new ArgumentException("Supply weights.");
        var vertices = ElementIds(options.VertexIds, geometry.VertexArray.Length, geometry.VertexArray.Length);
        var indices = ElementIds(options.BoneIndices, skeleton.BoneCount, geometry.WeightCount);
        if (options.Weights is not { } weights || weights.Length != indices.Length || weights.Any(w => w <= 0 || !float.IsFinite(w)))
            throw new ArgumentException("Supply a positive weight for each bone.");
        var sum = weights.Sum(w => (double)w);
        var fractions = weights.Select(w => w * 255.0 / sum).ToArray();
        var units = fractions.Select(x => (int)x).ToArray();
        foreach (var slot in Enumerable.Range(0, units.Length).OrderByDescending(i => fractions[i] - units[i]).Take(255 - units.Sum()))
            units[slot]++;
        if (units.Contains(0))
            throw new ArgumentException("A weight is too small to store. Omit it or increase it.");
        var order = Enumerable.Range(0, indices.Length).OrderByDescending(i => units[i]).ToArray();
        var ids = new float[4];
        var normalized = new float[4];
        for (int i = 0; i < order.Length; i++)
        {
            ids[i] = indices[order[i]];
            normalized[i] = units[order[i]] / 255f;
        }
        var after = geometry.VertexArray.ToArray();
        foreach (var vertex in vertices)
        {
            after[vertex].BlendWeights = new Vector4(normalized[0], normalized[1], normalized[2], normalized[3]);
            after[vertex].BlendIndices = new Vector4(ids[0], ids[1], ids[2], ids[3]);
        }
        var edit = MeshTransform.FromVertexEdit(mesh, after);
        var influences = order.Select(i => new { boneId = indices[i], name = skeleton.BoneNames[indices[i]],
            weight = units[i] / 255f, encoded = units[i] }).ToArray();
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            r.Tool, r.TabId, nodeId = Id(mesh), sourceSha256, influences, vertices = vertices.Order().ToArray()
        }, Protocol.Json));
        if (r.Confirm)
        {
            if (!string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Review the current weight plan before confirming.");
            history.Apply(r, edit);
        }
        return new { r.TabId, nodeId = Id(mesh), sourceSha256, influences, selectedVertices = vertices.Length, planSha256,
            applied = r.Confirm, undoId = r.Confirm ? edit.UndoId : null };
    }
}
