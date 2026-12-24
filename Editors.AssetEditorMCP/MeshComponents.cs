using GameWorld.Core.Rendering.Geometry;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // A bridge triangle may join several earlier islands. Union all vertices first, then assign
    // every face once, in original order. Coincident seam vertices are only joined for grouping.
    private static int[][] MeshIslands(MeshObject mesh, bool weld)
    {
        var indices = mesh.IndexArray;
        var parent = Enumerable.Range(0,mesh.VertexCount()).ToArray();
        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Join(int a, int b)
        {
            int left = Find(a), right = Find(b);
            if (left != right) parent[right] = left;
        }
        for (int i = 0; i < indices.Length; i += 3)
        {
            Join(indices[i],indices[i+1]);
            Join(indices[i],indices[i+2]);
        }
        if (weld)
        {
            const float epsilon = .0001f;
            var positions = mesh.GetVertexList();
            var cells = new Dictionary<(int,int,int),List<int>>();
            foreach (int i in indices.Distinct())
            {
                var p = positions[i] / epsilon;
                var key = ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
                for (int x = -1; x <= 1; ++x)
                    for (int y = -1; y <= 1; ++y)
                        for (int z = -1; z <= 1; ++z)
                            if (cells.TryGetValue((key.Item1+x,key.Item2+y,key.Item3+z),out var candidates))
                                foreach (int j in candidates)
                                    if (Vector3.DistanceSquared(positions[i],positions[j]) < epsilon*epsilon)
                                        Join(i,j);
                if (!cells.TryGetValue(key,out var bucket)) cells.Add(key,bucket=[]);
                bucket.Add(i);
            }
        }
        return Enumerable.Range(0,indices.Length/3).GroupBy(i => Find(indices[i*3])).Select(g => g.ToArray()).ToArray();
    }
}
