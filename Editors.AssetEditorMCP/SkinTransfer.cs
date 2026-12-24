using System.IO;
using System.Text.Json;
using GameWorld.Core.Components;
using GameWorld.Core.Rendering;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.GameFormats.RigidModel;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object Rerig(Request r)
    {
        var source = SourceOfType(r, ".rigid_model_v2");
        RequireSource(r, AssetData.Hash(source));
        var model = ModelFactory.Create().Load(source);
        var header = model.Header;
        var original = header.SkeletonName;
        var bindPath = Paths.Asset(@"animations\skeletons\" + Paths.Leaf(original) + ".anim");
        var file = packs.FindFile(bindPath) ?? throw new FileNotFoundException($"Missing active skeleton {bindPath}.");
        var fromData = AssetData.Read(file);
        var from = BindSkeleton(AnimationLayout.Parse(fromData).File);
        var transfer = r.Transfer!;
        var toData = SourceOfType(new("info", transfer.SkeletonPackId, transfer.SkeletonPath), ".anim");
        var to = BindSkeleton(AnimationLayout.Parse(toData).File);
        if (to.BoneCount > 256 || !string.Equals(original, from.SkeletonName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Mismatched bind skeleton or target has more than 256 bones.");
        var names = StringComparer.OrdinalIgnoreCase;
        var map = from.BoneNames.Select(name => to.BoneNames.FindIndex(n => names.Equals(n, name))).ToArray();
        var seen = new HashSet<int>();
        foreach (var link in transfer.Links ?? [])
        {
            var src = from.BoneNames.FindIndex(n => names.Equals(n, link.Source));
            var dest = to.BoneNames.FindIndex(n => names.Equals(n, link.Target));
            if (src < 0 || dest < 0 || !seen.Add(src)) throw new ArgumentException("Invalid or duplicate bone mapping.");
            map[src] = dest;
        }
        long vertices = 0;
        var used = new HashSet<int>();
        foreach (var vertex in model.ModelList.SelectMany(l => l).SelectMany(m => m.Mesh.VertexList))
        {
            if (vertex.WeightCount == 0) continue;
            vertices++;
            for (int j = 0; j < vertex.WeightCount; ++j)
            {
                var id = vertex.BoneIndex[j];
                if (vertex.BoneWeight[j] <= 0) { vertex.BoneIndex[j] = 0; continue; }
                if (id >= map.Length || map[id] < 0)
                    throw new ArgumentException($"Unmapped bone {id} ({from.BoneNames.ElementAtOrDefault(id)}). Supply links.");
                used.Add(id);
                vertex.BoneIndex[j] = checked((byte)map[id]);
            }
        }
        if (vertices == 0) throw new InvalidDataException("No weighted vertices.");
        header.SkeletonName = to.SkeletonName;
        model.Header = header;
        var output = ModelFactory.Create().Save(model);
        var stored = ModelFactory.Create().Load(output);
        if (stored.Header.SkeletonName != to.SkeletonName ||
            !model.ModelList.SelectMany(l => l).SelectMany(m => m.Mesh.VertexList).SelectMany(v => v.BoneIndex ?? [])
            .SequenceEqual(stored.ModelList.SelectMany(l => l).SelectMany(m => m.Mesh.VertexList).SelectMany(v => v.BoneIndex ?? [])))
            throw new InvalidDataException("Bone mapping did not survive RMV2 serialization.");
        return NewAssetPlan(r, ".rigid_model_v2", source, output, new { original, target = to.SkeletonName, vertices,
            sourceRig = AssetData.Hash(fromData), targetRig = AssetData.Hash(toData),
            mapping = used.Order().Select(id => new { source = from.BoneNames[id], target = to.BoneNames[map[id]] }).ToArray() });
    }

    private object Paint(Request r, MainEditableNode main, Rmv2MeshNode mesh, Dictionary<string, Rmv2MeshNode> all,
        SceneManager scene, KitbashHistory history)
    {
        var rig = SkinRig(main, mesh);
        var geo = mesh.Geometry;
        var sourceSha256 = GeometryHash(geo);
        RequireSource(r, sourceSha256);
        var after = geo.VertexArray.ToArray();
        var seen = new HashSet<int>();
        var donors = new List<string>();
        int skipped = 0;
        void Assign(VertexWeight row)
        {
            var id = row.VertexId;
            if ((uint)id >= after.Length || !seen.Add(id)) throw new ArgumentException("Invalid or duplicate vertex.");
            var ids = ElementIds(row.BoneIndices, rig.BoneCount, geo.WeightCount);
            if (row.Weights == null || row.Weights.Length != ids.Length || row.Weights.Any(x => !float.IsFinite(x) || x <= 0))
                throw new ArgumentException("Supply one positive finite weight per bone.");
            var total = row.Weights.Sum(x => (double)x);
            var exact = row.Weights.Select(x => x * 255d / total).ToArray();
            var units = exact.Select(x => (int)x).ToArray();
            foreach (var slot in Enumerable.Range(0, ids.Length).OrderByDescending(i => exact[i] - units[i]).Take(255 - units.Sum()))
                units[slot]++;
            if (r.Tool == "meshWeightRows" && units.Contains(0)) throw new ArgumentException("Weight below byte precision.");
            var bones = new float[4];
            var weights = new float[4];
            var j = 0;
            foreach (var i in Enumerable.Range(0, ids.Length).OrderByDescending(i => units[i]))
            {
                bones[j] = ids[i];
                weights[j++] = units[i] / 255f;
            }
            after[id].BlendIndices = new(bones[0], bones[1], bones[2], bones[3]);
            after[id].BlendWeights = new(weights[0], weights[1], weights[2], weights[3]);
        }
        if (r.Tool == "meshWeightRows")
        {
            var rows = r.Options!.Value.Deserialize<VertexWeight[]>(Protocol.Json)!;
            foreach (var row in rows) Assign(row);
        }
        else
        {
            var opts = r.Options!.Value.Deserialize<WrapOptions>(Protocol.Json)!;
            if (opts.FromNodeIds is not { Length: > 0 } || opts.MaxDistance <= 0)
                throw new ArgumentException("Supply donor meshes and an optional positive maxDistance.");
            var faces = new List<SkinFace>();
            foreach (var donor in opts.FromNodeIds.Distinct())
            {
                if (!all.TryGetValue(donor, out var src) || src == mesh || src.Geometry.WeightCount == 0 ||
                    !string.Equals(geo.SkeletonName, src.Geometry.SkeletonName, StringComparison.OrdinalIgnoreCase) ||
                    src.AttachmentBoneResolver != null || src.AttachmentOuterWorld != Matrix.Identity)
                    throw new ArgumentException("Choose distinct weighted donors on the same skeleton without attachments.");
                donors.Add(GeometryHash(src.Geometry));
                var transform = scene.GetWorldPosition(src);
                var indices = src.Geometry.IndexArray;
                var v = src.Geometry.VertexArray;
                Vector3 Point(int i) => Vector3.Transform(v[i].Position3(), transform);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i+1], c = indices[i+2];
                    var face = new SkinFace(src, i, Point(a), Point(b), Point(c));
                    if (Vector3.Cross(face.B - face.A, face.C - face.A).LengthSquared() > 1e-24f) faces.Add(face);
                }
            }
            if (faces.Count == 0) throw new ArgumentException("No usable donor triangles.");
            var surface = new SkinTree(faces.ToArray(), 0, faces.Count);
            var world = scene.GetWorldPosition(mesh);
            var ids = opts.VertexIds == null ? Enumerable.Range(0, after.Length).ToArray()
                : ElementIds(opts.VertexIds, after.Length, after.Length);
            foreach (var i in ids)
            {
                var point = Vector3.Transform(after[i].Position3(), world);
                float best = opts.MaxDistance is float d ? d * d : float.PositiveInfinity;
                SkinFace? hit = null;
                var bary = Vector3.Zero;
                surface.Find(point, ref best, ref hit, ref bary);
                if (hit == null) { skipped++; continue; }
                Assign(hit.Sample(i, bary, geo.WeightCount));
            }
        }
        if (seen.Count == 0) throw new ArgumentException("No vertices matched.");
        return ApplyVertexPlan(r, mesh, history, after, new { donors, selectedVertices = seen.Count, skipped });
    }

    private object ApplyVertexPlan(Request r, Rmv2MeshNode mesh, KitbashHistory history,
        VertexPositionNormalTextureCustom[] after, object details)
    {
        var sourceSha256 = GeometryHash(mesh.Geometry);
        RequireSource(r, sourceSha256);
        var edit = MeshTransform.FromVertexEdit(mesh, after);
        var result = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(after.AsSpan())));
        var plan = new { r.Tool, r.TabId, nodeId = Id(mesh), sourceSha256, result, details };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(plan, Protocol.Json));
        if (r.Confirm)
        {
            if (!string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Review the current plan before confirming.");
            history.Apply(r, edit);
        }
        return new { plan, planSha256, applied = r.Confirm, undoId = r.Confirm ? edit.UndoId : null };
    }
}
