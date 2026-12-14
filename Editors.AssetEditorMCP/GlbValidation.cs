using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace AssetEditorMCP;

internal sealed record GlbSummary(int Scene, int Meshes, int Instances, int Primitives, int Vertices, int Triangles,
    int Materials, int Images, int MissingNormals, int MissingUv);

// No paths are passed to SharpGLTF. Check structure, graph expansion and external references
// before asking the host to parse the same in-memory snapshot and validate accessors and indices.
internal static class GlbValidation
{
    internal static GlbSummary Inspect(byte[] bytes)
    {
        int Word(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        if (bytes.Length is < 36 or > AssetData.MaxSize || Word(0) != 0x46546c67 || Word(4) != 2 || Word(8) != bytes.Length)
            throw new InvalidDataException("Expected a complete glTF 2.0 binary .glb file up to 64 MiB.");
        var jsonLength = Word(12);
        if (jsonLength is < 4 or > 4_194_304 || jsonLength % 4 != 0 || Word(16) != 0x4e4f534a || jsonLength > bytes.Length - 32)
            throw new InvalidDataException("Expected a 4-byte aligned GLB JSON chunk up to 4 MiB.");
        int bin = 20 + jsonLength, binaryLength = Word(bin);
        if (binaryLength < 4 || binaryLength % 4 != 0 || Word(bin + 4) != 0x004e4942 || bytes.Length - bin - 8 != binaryLength)
            throw new InvalidDataException("Expected one embedded GLB binary chunk.");
        using var document = JsonDocument.Parse(bytes.AsMemory(20, jsonLength), new JsonDocumentOptions
            { MaxDepth = 48, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.GetProperty("asset").GetProperty("version").GetString() != "2.0")
            throw new InvalidDataException("Expected glTF asset version 2.0.");
        RejectReferences(root);
        var buffers = Array(root, "buffers", 1);
        if (buffers.Length != 1 || binaryLength - buffers[0].GetProperty("byteLength").GetInt64() is < 0 or > 3)
            throw new InvalidDataException("Expected one embedded buffer of the declared length.");
        if (Array(root, "skins", 128).Length != 0 || Array(root, "animations", 128).Length != 0)
            throw new InvalidDataException("Use a static mesh. Skins and animations are not supported here.");
        var views = Array(root, "bufferViews", 8192);
        long declared = 0;
        foreach (var view in views)
        {
            var length = view.GetProperty("byteLength").GetInt32();
            var offset = view.TryGetProperty("byteOffset", out var start) ? start.GetInt32() : 0;
            if (view.GetProperty("buffer").GetInt32() != 0 || length <= 0 || offset < 0 || offset > binaryLength - length ||
                (declared += length) > 2L * AssetData.MaxSize)
                throw new InvalidDataException("Invalid or oversized GLB buffer view.");
        }
        var accessors = Array(root, "accessors", 8192);
        long elements = 0;
        foreach (var a in accessors)
        {
            var count = a.GetProperty("count").GetInt32();
            if (!a.TryGetProperty("bufferView", out var v) || (uint)v.GetInt32() >= views.Length ||
                a.TryGetProperty("sparse", out _) || count is < 1 or > 3_000_000 || (elements += count) > 8_000_000)
                throw new InvalidDataException("Use bounded, non-sparse accessors backed by embedded buffer views.");
        }
        var meshes = Array(root, "meshes", 512);
        var nodes = Array(root, "nodes", 2048);
        var scenes = Array(root, "scenes", 128);
        var scene = root.TryGetProperty("scene", out var selected) ? selected.GetInt32() : 0;
        if ((uint)scene >= scenes.Length)
            throw new InvalidDataException("Choose a valid default glTF scene.");

        int instances = 0, primitives = 0, vertices = 0, triangles = 0, missingNormals = 0, missingUv = 0;
        int Count(JsonElement index)
        {
            var id = index.GetInt32();
            if ((uint)id >= accessors.Length)
                throw new InvalidDataException("Invalid glTF accessor index.");
            return accessors[id].GetProperty("count").GetInt32();
        }
        void Mesh(int index)
        {
            if ((uint)index >= meshes.Length)
                throw new InvalidDataException("Invalid glTF mesh index.");
            instances++;
            foreach (var p in Array(meshes[index], "primitives", 512))
            {
                var attributes = p.GetProperty("attributes");
                if (p.TryGetProperty("targets", out _) || attributes.TryGetProperty("JOINTS_0", out _) ||
                    attributes.TryGetProperty("WEIGHTS_0", out _))
                    throw new InvalidDataException("Use a static mesh without morph targets or joint data.");
                var n = Count(attributes.GetProperty("POSITION"));
                var indices = p.TryGetProperty("indices", out var ids) ? Count(ids) : n;
                var mode = p.TryGetProperty("mode", out var type) ? type.GetInt32() : 4;
                if (indices < 3 || mode is < 4 or > 6 || (mode == 4 && indices % 3 != 0))
                    throw new InvalidDataException("Expected complete triangles, strips or fans.");
                if (!attributes.TryGetProperty("NORMAL", out _)) missingNormals++;
                if (!attributes.TryGetProperty("TEXCOORD_0", out _)) missingUv++;
                vertices += n;
                triangles += mode == 4 ? indices / 3 : indices - 2;
                if (++primitives > 512 || vertices > 500_000 || triangles > 1_000_000)
                    throw new InvalidDataException("Static scene exceeds 512 primitives, 500000 vertices or 1000000 triangles.");
            }
        }

        var parents = new int[nodes.Length];
        var children = nodes.Select(node => Array(node, "children", 2048).Select(id => id.GetInt32()).ToArray()).ToArray();
        foreach (var list in children)
            foreach (var id in list)
                if ((uint)id >= nodes.Length || ++parents[id] > 1)
                    throw new InvalidDataException("Invalid glTF child or multiple parents.");
        var visited = new HashSet<int>();
        void Visit(int id, int depth, bool active)
        {
            if ((uint)id >= nodes.Length || depth > 64 || !visited.Add(id))
                throw new InvalidDataException("Invalid, repeated or excessively deep glTF node.");
            if (active && nodes[id].TryGetProperty("mesh", out var mesh))
                Mesh(mesh.GetInt32());
            foreach (var child in children[id])
                Visit(child, depth + 1, active);
        }
        foreach (var entry in Array(scenes[scene], "nodes", 2048))
        {
            var id = entry.GetInt32();
            if ((uint)id >= nodes.Length || parents[id] != 0)
                throw new InvalidDataException("Expected scene roots without parents.");
            Visit(id, 1, true);
        }
        for (var i = 0; i < nodes.Length; i++)
            if (parents[i] == 0 && !visited.Contains(i))
                Visit(i, 1, false);
        if (visited.Count != nodes.Length || triangles == 0)
            throw new InvalidDataException("Cyclic graph or no triangles in the default glTF scene.");
        return new(scene, meshes.Length, instances, primitives, vertices, triangles, Array(root, "materials", 1024).Length,
            Array(root, "images", 1024).Length, missingNormals, missingUv);
    }

    private static JsonElement[] Array(JsonElement node, string key, int maximum)
    {
        if (!node.TryGetProperty(key, out var array)) return [];
        if (array.GetArrayLength() > maximum)
            throw new InvalidDataException($"Too many glTF {key}.");
        return array.EnumerateArray().ToArray();
    }

    private static void RejectReferences(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Array)
            foreach (var entry in node.EnumerateArray()) RejectReferences(entry);
        if (node.ValueKind != JsonValueKind.Object)
            return;
        foreach (var item in node.EnumerateObject())
        {
            if (item.Name.Equals("uri", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Use a self-contained GLB with embedded buffers and images. URI references are not accepted.");
            if (item.Name is "KHR_draco_mesh_compression" or "EXT_meshopt_compression" or "EXT_mesh_gpu_instancing")
                throw new InvalidDataException("Export uncompressed geometry and bake instances first.");
            RejectReferences(item.Value);
        }
    }
}
