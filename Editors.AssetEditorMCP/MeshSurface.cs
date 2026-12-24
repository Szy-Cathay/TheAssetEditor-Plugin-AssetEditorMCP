using System.Text.Json;
using GameWorld.Core.Components;
using GameWorld.Core.Rendering;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-24f && float.IsFinite(v.LengthSquared())
        ? Vector3.Normalize(v) : throw new ArgumentException("Invalid or zero direction.");

    private object EditSurface(Request r, Rmv2MeshNode mesh, Dictionary<string, Rmv2MeshNode> all, SceneManager scene, KitbashHistory history)
    {
        var o = r.Options!.Value.Deserialize<SurfaceOptions>(Protocol.Json)!;
        var g = mesh.Geometry;
        var after = g.VertexArray.ToArray();
        var marked = new bool[after.Length];
        var donors = new List<string>();
        RequireSource(r, GeometryHash(g));
        if (o.BakePose && o.FitTo != null || o.Blend is <= 0 or > 1 || o.MaxDistance <= 0 ||
            o.VertexIds != null && o.FitTo == null && !o.BakePose)
            throw new ArgumentException("Use one projection, a positive distance and blend in (0,1].");
        var world = scene.GetWorldPosition(mesh);
        var inverse = Matrix.Invert(world);
        if (o.FitTo != null || o.BakePose)
        {
            var ids = o.VertexIds == null ? Enumerable.Range(0, after.Length).ToArray() : ElementIds(o.VertexIds, after.Length, after.Length);
            if (o.BakePose)
            {
                if (mesh.AnimationPlayer?.IsPlaying != false || mesh.AnimationPlayer.GetCurrentAnimationFrame() == null)
                    throw new ArgumentException("Pause an animation on this mesh first.");
                var pose = new RenderedMeshPose(mesh);
                foreach (var i in ids)
                {
                    var matrix = pose.GetAffineLocalToWorld(i) * inverse;
                    ref var v = ref after[i];
                    v.Position = new(Vector3.Transform(v.Position3(), matrix), v.Position.W);
                    v.Normal = Unit(Vector3.TransformNormal(v.Normal, Matrix.Transpose(Matrix.Invert(matrix))));
                    v.Tangent = Unit(Vector3.TransformNormal(v.Tangent, matrix));
                    v.BiNormal = Unit(Vector3.TransformNormal(v.BiNormal, matrix));
                    marked[i] = true;
                }
            }
            else
            {
                var faces = new List<SkinFace>();
                foreach (var donor in o.FitTo!.Distinct())
                {
                    if (!all.TryGetValue(donor, out var src) || src == mesh)
                        throw new ArgumentException("Choose other meshes in this tab.");
                    donors.Add(GeometryHash(src.Geometry));
                    var transform = scene.GetWorldPosition(src);
                    var ix = src.Geometry.IndexArray;
                    Vector3 Point(int i) => Vector3.Transform(src.Geometry.VertexArray[ix[i]].Position3(), transform);
                    for (int i = 0; i < ix.Length; i += 3)
                    {
                        var face = new SkinFace(src, i, Point(i), Point(i+1), Point(i+2));
                        if (Vector3.Cross(face.B-face.A, face.C-face.A).LengthSquared() > 1e-24f) faces.Add(face);
                    }
                }
                if (faces.Count == 0) throw new ArgumentException("No usable donor triangles.");
                var tree = new SkinTree(faces.ToArray(), 0, faces.Count);
                foreach (int i in ids)
                {
                    var p = Vector3.Transform(after[i].Position3(), world);
                    float best = o.MaxDistance is float d ? d*d : float.PositiveInfinity;
                    SkinFace? hit = null;
                    var w = Vector3.Zero;
                    tree.Find(p, ref best, ref hit, ref w);
                    if (hit == null) continue;
                    var q = hit.A*w.X + hit.B*w.Y + hit.C*w.Z + o.Offset*Unit(Vector3.Cross(hit.B-hit.A, hit.C-hit.A));
                    after[i].Position = new(Vector3.Transform(Vector3.Lerp(p, q, o.Blend), inverse), after[i].Position.W);
                    marked[i] = true;
                }
                if (!marked.Any(v => v)) throw new ArgumentException("No vertex matched the fit distance.");
            }
        }
        var seen = new HashSet<int>();
        static Vector2 Uv(float[] a) => a.Length == 2 && a.All(FitsHalf) ? new(a[0], a[1]) : throw new ArgumentException("Expected UV [u,v].");
        foreach (var row in o.Rows ?? [])
        {
            var i = row.VertexId;
            if ((uint)i >= after.Length || !seen.Add(i)) throw new ArgumentException("Use distinct valid vertex IDs.");
            ref var v = ref after[i];
            if (row.Position != null) v.Position = new(Vector(row.Position, default, "position"), v.Position.W);
            if (row.Uv != null) v.TextureCoordinate = Uv(row.Uv);
            if (row.Uv1 != null) v.TextureCoordinate1 = Uv(row.Uv1);
            if (row.Normal != null) v.Normal = Unit(Vector(row.Normal, default, "normal"));
            marked[i] = true;
        }
        if (after.Any(v => !FitsHalf(v.Position.X) || !FitsHalf(v.Position.Y) || !FitsHalf(v.Position.Z)))
            throw new ArgumentException("Position exceeds half precision.");
        ValidatePositions(r, mesh, after, marked, true);
        if (o.Normals || o.Tangents) RebuildBasis(after, g.IndexArray, o.Normals, o.Tangents);
        return ApplyVertexPlan(r, mesh, history, after, new { donors, changed = marked.Count(x => x), o.Normals, o.Tangents, o.BakePose });
    }

    private static void RebuildBasis(VertexPositionNormalTextureCustom[] v, ushort[] indices, bool normals, bool tangents)
    {
        var n = new Vector3[v.Length];
        var t = new Vector3[v.Length];
        var b = new Vector3[v.Length];
        for (int i = 0; i < indices.Length; i += 3)
        {
            var a = v[indices[i]];
            var u = v[indices[i+1]];
            var w = v[indices[i+2]];
            var x = u.Position3() - a.Position3();
            var y = w.Position3() - a.Position3();
            var s = u.TextureCoordinate - a.TextureCoordinate;
            var r = w.TextureCoordinate - a.TextureCoordinate;
            var det = s.X*r.Y - s.Y*r.X;
            var normal = Vector3.Cross(x,y);
            foreach (int j in indices.AsSpan(i,3))
            {
                n[j] += normal;
                if (Math.Abs(det) <= 1e-15f) continue;
                t[j] += (x*r.Y - y*s.Y)/det;
                b[j] += (y*s.X - x*r.X)/det;
            }
        }
        for (int i = 0; i < v.Length; i++)
        {
            if (normals && n[i].LengthSquared() > 1e-24f) v[i].Normal = Unit(n[i]);
            if (!tangents) continue;
            var axis = Unit(v[i].Normal);
            var along = t[i] - axis*Vector3.Dot(axis, t[i]);
            if (along.LengthSquared() <= 1e-24f)
                along = Vector3.Cross(axis, Math.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            v[i].Tangent = Unit(along);
            var cross = Vector3.Cross(axis, v[i].Tangent);
            v[i].BiNormal = Vector3.Dot(cross, b[i]) < 0 ? -cross : cross;
        }
    }
}
