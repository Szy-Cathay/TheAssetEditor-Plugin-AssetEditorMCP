using System.Runtime.InteropServices;
using GameWorld.Core.Components;
using GameWorld.Core.Rendering;
using GameWorld.Core.Rendering.Geometry;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.Events;

namespace AssetEditorMCP;

// Apply in world space, then return each vertex to its own bind space. Precompute all changes before touching AE.
internal sealed class MeshTransform : MeshEdit
{
    private sealed record Change(Rmv2MeshNode Mesh, MeshObject Geometry, VertexPositionNormalTextureCustom[] Before,
        VertexPositionNormalTextureCustom[] After, ushort[] Indices);
    private readonly List<Change> changes = [];
    private MeshTransform(string action = "Transform meshes") : base(action) { }

    internal static MeshTransform FromVertexEdit(Rmv2MeshNode mesh, VertexPositionNormalTextureCustom[] after)
    {
        var geometry = mesh.Geometry;
        if (Same(geometry.VertexArray, after))
            throw new ArgumentException("Vertex edit would not change geometry.");
        var edit = new MeshTransform("Edit vertices");
        edit.changes.Add(new(mesh, geometry, geometry.VertexArray.ToArray(), after, geometry.IndexArray.ToArray()));
        return edit;
    }

    internal static MeshTransform Create(Rmv2MeshNode[] nodes, Request request)
    {
        var offset = EditorTools.Vector(request.Translation, Vector3.Zero, "translation");
        var angles = EditorTools.Vector(request.RotationDegrees, Vector3.Zero, "rotationDegrees");
        var scale = EditorTools.Vector(request.Scale, Vector3.One, "scale");
        if (scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
            throw new ArgumentException("Scale factors must be positive.");
        var bounds = EditorTools.WorldBounds(nodes);
        var pivot = EditorTools.Vector(request.Pivot, (bounds.Min + bounds.Max) * 0.5f, "pivot");
        var linear = Matrix.CreateScale(scale) * Matrix.CreateRotationX(MathHelper.ToRadians(angles.X))
            * Matrix.CreateRotationY(MathHelper.ToRadians(angles.Y)) * Matrix.CreateRotationZ(MathHelper.ToRadians(angles.Z));
        var translationOnly = linear == Matrix.Identity;
        if (!float.IsFinite(linear.Determinant()) || linear.Determinant() <= 0)
            throw new ArgumentException("The supplied transform is not invertible.");
        var world = Matrix.CreateTranslation(-pivot) * linear * Matrix.CreateTranslation(pivot + offset);
        var edit = new MeshTransform();
        if (nodes.Select(n => n.Geometry).Distinct().Count() != nodes.Length)
            throw new ArgumentException("Several meshes share the same geometry.");
        foreach (var mesh in nodes)
        {
            var pose = new RenderedMeshPose(mesh);
            var geometry = mesh.Geometry;
            var before = geometry.VertexArray.ToArray();
            var after = before.ToArray();
            for (var i = 0; i < after.Length; i++)
            {
                ref var v = ref after[i];
                var forward = pose.GetAffineLocalToWorld(i);
                var inverse = Matrix.Invert(forward);
                var local = forward * world * inverse;
                var p = translationOnly ? v.Position3() + Vector3.TransformNormal(offset, inverse)
                    : Vector3.Transform(v.Position3(), local);
                if (!float.IsFinite(p.LengthSquared()))
                    throw new ArgumentException("Non-invertible pose or invalid transformed vertex.");
                v.Position = new Vector4(p, v.Position.W);
                if (translationOnly)
                    continue;
                v.Normal = Direction(v.Normal, Matrix.Transpose(Matrix.Invert(local)));
                v.Tangent = Direction(v.Tangent, local);
                v.BiNormal = Direction(v.BiNormal, local);
            }
            if (!Same(before, after))
                edit.changes.Add(new(mesh, geometry, before, after, geometry.IndexArray.ToArray()));
        }
        if (edit.changes.Count == 0)
            throw new ArgumentException("Transform would not change geometry.");
        return edit;
    }

    private static Vector3 Direction(Vector3 direction, Matrix matrix)
    {
        if (direction == Vector3.Zero)
            return direction;
        var result = Vector3.Normalize(Vector3.TransformNormal(direction, matrix));
        if (!float.IsFinite(result.LengthSquared()))
            throw new ArgumentException("Invalid transformed normal or tangent.");
        return result;
    }

    private static bool Same(VertexPositionNormalTextureCustom[] a, VertexPositionNormalTextureCustom[] b) =>
        MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan()));

    public override void Redo() => Apply(true);
    public override void Undo() => Apply(false);

    private void Apply(bool forward)
    {
        foreach (var change in changes)
        {
            if (change.Mesh.Parent?.Children.Contains(change.Mesh) != true || change.Mesh.Geometry != change.Geometry ||
                !change.Geometry.IndexArray.AsSpan().SequenceEqual(change.Indices) ||
                !Same(change.Geometry.VertexArray, forward ? change.Before : change.After))
                throw new CommandHistoryMismatchException("Mesh geometry changed outside this operation.");
        }
        var index = 0;
        try
        {
            for (; index < changes.Count; index++)
                Write(changes[index], forward);
        }
        catch
        {
            // Restore every CPU snapshot before attempting potentially fallible GPU uploads.
            foreach (var change in changes.Take(index + 1))
                (forward ? change.Before : change.After).CopyTo(change.Geometry.VertexArray, 0);
            foreach (var change in changes.Take(index + 1))
                change.Geometry.RebuildVertexBuffer();
            throw;
        }
    }

    private static void Write(Change change, bool forward)
    {
        (forward ? change.After : change.Before).CopyTo(change.Geometry.VertexArray, 0);
        change.Geometry.RebuildVertexBuffer();
    }
}
