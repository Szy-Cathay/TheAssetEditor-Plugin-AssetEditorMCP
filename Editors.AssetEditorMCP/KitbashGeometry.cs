using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.Rendering;
using GameWorld.Core.Rendering.Geometry;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.ToolCreation;
using Shared.GameFormats.RigidModel;
using Shared.GameFormats.RigidModel.Vertex;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static string GeometryHash(MeshObject geometry)
    {
        var vertices = geometry.VertexArray;
        var indices = geometry.IndexArray;
        if (vertices.Length is 0 or > RmvMesh.MaxVertexCount || indices.Length == 0 ||
            indices.Length % 3 != 0 || indices.Any(i => i >= vertices.Length))
            throw new InvalidDataException("Invalid or oversized triangle mesh.");
        // Bind the element numbers to the actual buffers. Viewport animation does not invalidate bind-space edits.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            geometry.VertexFormat, geometry.SkeletonName, vertices = vertices.Length, indices = indices.Length
        }, Protocol.Json));
        hash.AppendData(MemoryMarshal.AsBytes(vertices.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(indices.AsSpan()));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static int[] ElementIds(int[]? ids, int count, int max)
    {
        if (ids == null || ids.Length == 0 || ids.Length > max || ids.Any(i => i < 0 || i >= count)
            || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException($"Supply 1-{max} distinct IDs from 0 to {count - 1}.");
        return ids;
    }

    private object InspectGeometry(Request r)
    {
        var scene = Kitbash(Tab(r.TabId)) ?? throw new ArgumentException("Expected a Kitbash tab.");
        var nodeId = r.NodeIds?.Single();
        var mesh = scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>().SingleOrDefault(m => Id(m) == nodeId)
            ?? throw new ArgumentException("Unknown mesh nodeId. Refresh ae_kitbash_scene.");
        var geometry = mesh.Geometry;
        var sourceSha256 = GeometryHash(geometry);
        var options = r.Geometry ?? throw new ArgumentException("Expected geometry options.");
        var element = options.Operation;
        var vertexCount = geometry.VertexCount();
        var faceCount = geometry.GetIndexCount() / 3;
        var count = element switch
        {
            "vertices" => vertexCount,
            "faces" => faceCount,
            _ => throw new ArgumentException("Use vertices or faces.")
        };
        if (r.Offset < 0 || r.Offset > count || r.Limit is < 1 or > 200 || (options.Ids != null && r.Offset != 0))
            throw new ArgumentException("Use a valid offset and limit 1-200. For explicit ids omit offset.");
        var ids = options.Ids == null ? Enumerable.Range(r.Offset, Math.Min(count - r.Offset, r.Limit)).ToArray()
            : ElementIds(options.Ids, count, 200);
        var pose = new RenderedMeshPose(mesh);
        object Item(int id)
        {
            if (element == "vertices")
            {
                var v = geometry.VertexArray[id];
                return new
                {
                    vertexId = id, position = Values(v.Position3()), worldPosition = Values(pose.GetProjectedWorldVertex(id)),
                    normal = Values(v.Normal), tangent = Values(v.Tangent), bitangent = Values(v.BiNormal), uv = new[] { v.TextureCoordinate.X, v.TextureCoordinate.Y },
                    uv1 = new[] { v.TextureCoordinate1.X, v.TextureCoordinate1.Y },
                    boneIndices = v.GetBoneIndexs()[..geometry.WeightCount], weights = v.GetBoneWeights()[..geometry.WeightCount]
                };
            }
            var triangle = geometry.IndexArray.AsSpan(id * 3, 3);
            var a = geometry.GetVertexById(triangle[0]);
            var b = geometry.GetVertexById(triangle[1]);
            var c = geometry.GetVertexById(triangle[2]);
            return new { faceId = id, vertexIds = triangle.ToArray(), centroid = Values((a + b + c) / 3),
                area = Vector3.Cross(b - a, c - a).Length() * 0.5f };
        }
        return new
        {
            r.TabId, nodeId, element, sourceSha256, vertexCount, faceCount, lod = LevelOf(mesh),
            vertexFormat = geometry.VertexFormat.ToString(), geometry.SkeletonName, items = ids.Select(Item).ToArray(),
            nextOffset = options.Ids == null && r.Offset + ids.Length < count ? r.Offset + ids.Length : (int?)null
        };
    }

    private object EditGeometry(Request r, Rmv2MeshNode mesh, SelectionManager selection, KitbashHistory history)
    {
        var geometry = mesh.Geometry;
        var sourceSha256 = GeometryHash(geometry);
        if (!string.Equals(sourceSha256, r.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale sourceSha256. Refresh ae_kitbash_geometry and review element IDs.");
        var options = r.Geometry ?? throw new ArgumentException("Expected geometry options.");
        var vertices = r.Tool == "meshVertices";
        if (vertices ? options.Operation != "vertices" : options.Operation is not ("copy" or "split" or "remove"))
            throw new ArgumentException("Use copy, split or remove for face edits.");
        var ids = ElementIds(options.Ids, vertices ? geometry.VertexCount() : geometry.GetIndexCount() / 3, int.MaxValue);
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            r.TabId, nodeId = Id(mesh), sourceSha256, options.Operation, ids = ids.Order().ToArray(), r.Translation, options.UvOffset
        }, Protocol.Json));
        if (r.Confirm && !string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale expectedSha256. Review the geometry plan without confirm first.");
        return vertices ? EditVertices(r, mesh, ids, options.UvOffset, planSha256, history)
            : EditFaces(r, mesh, ids, options.Operation, planSha256, selection, history);
    }

    private object EditVertices(Request r, Rmv2MeshNode mesh, int[] ids, float[]? uvOffset, string planSha256, KitbashHistory history)
    {
        var translation = Vector(r.Translation, Vector3.Zero, "translation");
        if (uvOffset != null && (uvOffset.Length != 2 || !uvOffset.All(float.IsFinite)))
            throw new ArgumentException("uvOffset must contain two finite values [u,v].");
        var uv = uvOffset == null ? Vector2.Zero : new Vector2(uvOffset[0], uvOffset[1]);
        if (translation == Vector3.Zero && uv == Vector2.Zero)
            throw new ArgumentException("Supply a nonzero translation or uvOffset.");
        var geometry = mesh.Geometry;
        var before = geometry.VertexArray;
        var after = before.ToArray();
        var marked = new bool[before.Length];
        foreach (var id in ids)
        {
            marked[id] = true;
            ref var vertex = ref after[id];
            var p = vertex.Position3() + translation;
            var t = vertex.TextureCoordinate + uv;
            if (!FitsHalf(p.X) || !FitsHalf(p.Y) || !FitsHalf(p.Z) || !FitsHalf(t.X) || !FitsHalf(t.Y))
                throw new ArgumentException("Edited position or UV exceeds the RMV2 half-float range.");
            if (translation != Vector3.Zero)
                vertex.Position = new Vector4(p, vertex.Position.W);
            if (uv != Vector2.Zero)
                vertex.TextureCoordinate = t;
        }
        var (touched, partial) = ValidatePositions(r, mesh, after, marked, translation != Vector3.Zero);
        var edit = MeshTransform.FromVertexEdit(mesh, after);
        var sample = ids.Take(8).Select(i => new
        {
            vertexId = i, before = Values(before[i].Position3()), after = Values(after[i].Position3()),
            uvBefore = new[] { before[i].TextureCoordinate.X, before[i].TextureCoordinate.Y },
            uvAfter = new[] { after[i].TextureCoordinate.X, after[i].TextureCoordinate.Y }
        }).ToArray();
        if (r.Confirm)
            history.Apply(r, edit);
        return new
        {
            r.TabId, nodeId = Id(mesh), planSha256, applied = r.Confirm, undoId = r.Confirm ? edit.UndoId : null,
            selectedVertices = ids.Length, affectedFaces = touched, partiallySelectedFaces = partial, preservesNormals = true,
            sample
        };
    }

    private object EditFaces(Request r, Rmv2MeshNode mesh, int[] ids, string action, string planSha256,
        SelectionManager selection, KitbashHistory history)
    {
        if (mesh.Children.Count != 0 || mesh.AttachmentBoneResolver != null || mesh.AttachmentOuterWorld != Matrix.Identity)
            throw new ArgumentException("Face editing requires a leaf mesh without external attachments.");
        var geometry = mesh.Geometry;
        var indices = geometry.IndexArray;
        var retained = indices.Length / 3 - ids.Length;
        if (retained == 0 && action != "copy")
            throw new ArgumentException("Keep at least one triangle on the original mesh.");
        var chosen = new bool[indices.Length / 3];
        foreach (var id in ids)
            chosen[id] = true;
        var parts = new List<(string Role, ushort[] Indices)>();
        if (action != "copy")
            parts.Add(("remaining", indices.Where((_, i) => !chosen[i / 3]).ToArray()));
        if (action != "remove")
            parts.Add(("selected", indices.Where((_, i) => chosen[i / 3]).ToArray()));
        var outputs = parts.Select(p => new { p.Role, vertices = p.Indices.Distinct().Count(), faces = p.Indices.Length / 3 }).ToArray();
        var result = new List<Rmv2MeshNode>();
        MeshReplacement? edit = null;
        if (r.Confirm)
        {
            try
            {
                foreach (var part in parts)
                {
                    var node = (Rmv2MeshNode)mesh.CreateCopyInstance();
                    mesh.CopyInto(node, false);
                    node.Name = mesh.Name;
                    node.ModelMatrix = mesh.ModelMatrix;
                    node.Geometry = CompactPart(geometry, part.Indices);
                    result.Add(node);
                    if (generatedFrom.TryGetValue(mesh, out var source))
                        generatedFrom.Add(node, source);
                }
                edit = new MeshReplacement("Edit faces", selection, mesh.Parent, action == "copy" ? [] : [mesh], result.ToArray());
                history.Apply(r, edit);
            }
            catch
            {
                foreach (var node in result.Where(n => !mesh.Parent.Children.Contains(n)))
                    node.OnNodeRemoved();
                throw;
            }
        }
        return new
        {
            r.TabId, nodeId = Id(mesh), action, selectedFaces = ids.Length, originalRetained = action == "copy",
            planSha256, outputs, applied = r.Confirm, undoId = edit?.UndoId, nodeIds = result.Select(Id).ToArray()
        };
    }

    // Remap in original vertex order. An int loop also handles the legal 65536-vertex boundary.
    private static MeshObject CompactPart(MeshObject source, ushort[] indices)
    {
        var remap = new int[source.VertexCount()];
        Array.Fill(remap, -1);
        foreach (var id in indices)
            remap[id] = 0;
        var vertices = new List<VertexPositionNormalTextureCustom>();
        for (var i = 0; i < remap.Length; i++)
        {
            if (remap[i] == -1)
                continue;
            remap[i] = vertices.Count;
            vertices.Add(source.VertexArray[i]);
        }
        for (int i = 0; i < indices.Length; i++)
            indices[i] = checked((ushort)remap[indices[i]]);
        var result = source.Clone(false);
        result.VertexArray = vertices.ToArray();
        result.IndexArray = indices;
        // SceneNode.OnNodeAdded creates the GPU resources and builds the bounds.
        return result;
    }
    private (int,int) ValidatePositions(Request r, Rmv2MeshNode mesh, VertexPositionNormalTextureCustom[] after, bool[] marked, bool movedPositions)
    {
        var geometry = mesh.Geometry;
        var before = geometry.VertexArray;
        var index = geometry.IndexArray;
        var tab = Tab(r.TabId);
        var version = movedPositions && (tab as IFileEditor)?.CurrentFile?.Extension.ToLowerInvariant() is ".wsmodel" or ".rigid_model_v2"
            ? SourceHeaders(tab).Header.Version : RmvVersionEnum.RMV2_V6;
        var storedBefore = new Vector3?[before.Length];
        var storedAfter = new Vector3?[before.Length];
        Vector3 Stored(int id, bool changed)
        {
            var moved = changed && marked[id];
            var cache = moved ? storedAfter : storedBefore;
            if (cache[id] is { } value)
                return value;
            // AE truncates instead of rounding. V8 also scales XYZ by W. Use the host codec in both directions.
            var p = VertexLoadHelper.CreatePositionForVersion((moved ? after : before)[id].Position, version, geometry.WeightCount != 0);
            var v = VertexLoadHelper.CreatVector4HalfFloat2(p.X, p.Y, p.Z, p.W);
            var result = new Vector3(v.X, v.Y, v.Z);
            cache[id] = result;
            return result;
        }
        bool Collapsed(int a, int b, int c, bool changed)
        {
            var origin = Stored(a, changed);
            return Vector3.Cross(Stored(b, changed) - origin, Stored(c, changed) - origin) == Vector3.Zero;
        }
        int touched = 0, partial = 0;
        for (var i = 0; i < index.Length; i += 3)
        {
            var a = index[i];
            var b = index[i + 1];
            var c = index[i + 2];
            if (!marked[a] && !marked[b] && !marked[c])
                continue;
            touched++;
            if (!marked[a] || !marked[b] || !marked[c])
                partial++;
            if (movedPositions && Collapsed(a, b, c, true) && !Collapsed(a, b, c, false))
                throw new ArgumentException($"Edit would collapse face {i / 3} at RMV2 position precision.");
        }
        return (touched, partial);
    }
}
