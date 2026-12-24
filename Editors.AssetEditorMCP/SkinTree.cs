using GameWorld.Core.Rendering;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

internal sealed record SkinFace(Rmv2MeshNode Mesh, int Offset, Vector3 A, Vector3 B, Vector3 C)
{
    public Vector3 Center => (A + B + C) / 3;

    // Closest point in barycentric coordinates, including edge and vertex regions.
    public Vector3 Closest(Vector3 p)
    {
        var ab = B - A;
        var ac = C - A;
        var d1 = Vector3.Dot(ab, p-A);
        var d2 = Vector3.Dot(ac, p-A);
        if (d1 <= 0 && d2 <= 0) return Vector3.UnitX;
        var d3 = Vector3.Dot(ab, p-B);
        var d4 = Vector3.Dot(ac, p-B);
        if (d3 >= 0 && d4 <= d3) return Vector3.UnitY;
        var vc = d1*d4 - d3*d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
            return Vector3.Lerp(Vector3.UnitX, Vector3.UnitY, d1/(d1-d3));
        var d5 = Vector3.Dot(ab, p-C);
        var d6 = Vector3.Dot(ac, p-C);
        if (d6 >= 0 && d5 <= d6) return Vector3.UnitZ;
        var vb = d5*d2 - d1*d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
            return Vector3.Lerp(Vector3.UnitX, Vector3.UnitZ, d2/(d2-d6));
        var va = d3*d6 - d5*d4;
        if (va <= 0 && d4 >= d3 && d5 >= d6)
            return Vector3.Lerp(Vector3.UnitY, Vector3.UnitZ, (d4-d3)/(d4-d3+d5-d6));
        return new Vector3(va, vb, vc)/(va+vb+vc);
    }

    public VertexWeight Sample(int id, Vector3 bary, int count)
    {
        var weights = new Dictionary<int, float>();
        void Add(int slot, float fraction)
        {
            var v = Mesh.Geometry.VertexArray[Mesh.Geometry.IndexArray[Offset+slot]];
            var ids = v.GetBoneIndexs();
            var w = v.GetBoneWeights();
            for (int j = 0; j < Mesh.Geometry.WeightCount; j++)
                if (w[j] * fraction > 0)
                    weights[ids[j]] = weights.GetValueOrDefault(ids[j]) + w[j]*fraction;
        }
        Add(0, bary.X);
        Add(1, bary.Y);
        Add(2, bary.Z);
        var top = weights.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(count).ToArray();
        return new(id, top.Select(p => p.Key).ToArray(), top.Select(p => p.Value).ToArray());
    }
}

// A median-split triangle hierarchy avoids a full donor scan per target vertex.
internal sealed class SkinTree
{
    private readonly BoundingBox box;
    private readonly ArraySegment<SkinFace> bucket;
    private readonly SkinTree? left, right;
    public SkinTree(SkinFace[] faces, int start, int count)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var t in faces.AsSpan(start, count))
        {
            min = Vector3.Min(min, Vector3.Min(t.A, Vector3.Min(t.B, t.C)));
            max = Vector3.Max(max, Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
        }
        box = new(min, max);
        if (count <= 12)
        {
            bucket = new(faces, start, count);
            return;
        }
        var size = max - min;
        float Key(Vector3 p) => size.X >= size.Y && size.X >= size.Z ? p.X : size.Y >= size.Z ? p.Y : p.Z;
        Array.Sort(faces, start, count, Comparer<SkinFace>.Create((a,b) => Key(a.Center).CompareTo(Key(b.Center))));
        left = new(faces, start, count/2);
        right = new(faces, start+count/2, count-count/2);
    }

    private float Distance(Vector3 p) => Vector3.DistanceSquared(p, Vector3.Clamp(p, box.Min, box.Max));

    public void Find(Vector3 p, ref float best, ref SkinFace? hit, ref Vector3 bary)
    {
        if (Distance(p) > best) return;
        if (left != null && right != null)
        {
            var (first, second) = left.Distance(p) <= right.Distance(p) ? (left, right) : (right, left);
            first.Find(p, ref best, ref hit, ref bary);
            second.Find(p, ref best, ref hit, ref bary);
            return;
        }
        foreach (var f in bucket)
        {
            var b = f.Closest(p);
            var distance = Vector3.DistanceSquared(p, f.A*b.X + f.B*b.Y + f.C*b.Z);
            if (!float.IsFinite(distance) || distance > best) continue;
            best = distance;
            hit = f;
            bary = b;
        }
    }
}
