using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Shared.Core.Games;
using Shared.Core.PackFiles.Models;
using Shared.GameFormats.RigidModel;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object Gltf(Request r)
    {
        var name = Paths.Leaf(r.FileName);
        if (!name.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name)))
            throw new ArgumentException("Use a plain .glb filename in the exchange folder.");
        var output = r.Tool == "glbExport";
        var location = Paths.Exchange(exchange, name, output);
        try
        {
            var native = new NativeGltf(catalog);
            if (output)
                return ExportGlb(native, r, location);
            var bytes = ReadExchange(location);
            var info = GlbValidation.Inspect(bytes);
            var scene = native.Parse(bytes);
            var input = new { fileName = name, sourceSha256 = AssetData.Hash(bytes), bytes = bytes.Length, scene = info };
            if (r.Tool == "glbInspect")
                return input;

            var target = Editable(r.TargetPackId);
            var targetPath = Paths.Asset(r.TargetPath);
            if (Path.GetExtension(targetPath) != ".rigid_model_v2" || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(targetPath)))
                throw new ArgumentException("Use a new .rigid_model_v2 targetPath.");
            CheckNewAsset(target, targetPath);
            var model = native.BuildStatic(scene, target, name, Path.GetDirectoryName(targetPath) ?? "");
            var stats = ValidateStatic(model);
            var data = ModelFactory.Create().Save(model);
            if (data.Length > AssetData.MaxSize)
                throw new InvalidDataException("Generated RMV2 exceeds 64 MiB.");
            var plan = new
            {
                input, r.TargetPackId, targetPath, model = stats, staticGeometryOnly = true, importMaterials = false,
                writesImmediately = target.ContainerType == PackFileContainerType.SystemFolder,
                bytes = data.Length, sha256 = AssetData.Hash(data)
            };
            var planSha256 = GltfPlan(r, plan, location);
            var written = r.Confirm ? Write(new("glbImport", r.TargetPackId, targetPath), data) : null;
            return new { plan, planSha256, applied = r.Confirm, written };
        }
        catch (TargetInvocationException error)
        {
            throw new InvalidDataException($"AE glTF conversion failed. {error.GetBaseException().Message}");
        }
        catch (Exception error) when (error is KeyNotFoundException or IndexOutOfRangeException or OverflowException or JsonException)
        {
            throw new InvalidDataException("Malformed or unsupported glTF or model data.", error);
        }
    }

    private static object ValidateStatic(RmvFile model)
    {
        if (model.ModelList.Length != 1 || model.ModelList[0].Length is 0 or > 512)
            throw new InvalidDataException("Expected one populated LOD with at most 512 meshes.");
        var parts = model.ModelList[0];
        int vertices = 0, triangles = 0;
        foreach (var part in parts)
        {
            var mesh = part.Mesh;
            var v = mesh.VertexList;
            var indices = mesh.IndexList;
            if (v.Length is 0 or > RmvMesh.MaxVertexCount || indices.Length == 0 || indices.Length % 3 != 0 ||
                indices.Any(i => i >= v.Length) || v.Any(x => !FitsHalf(x.Position.X) || !FitsHalf(x.Position.Y) ||
                    !FitsHalf(x.Position.Z) || !FitsHalf(x.Uv.X) || !FitsHalf(x.Uv.Y)))
                throw new InvalidDataException("Invalid triangle indices or coordinates outside the RMV2 half-float range.");
            vertices += v.Length;
            triangles += indices.Length / 3;
        }
        if (vertices > 500_000 || triangles > 1_000_000)
            throw new InvalidDataException("The built model exceeds 500000 vertices or 1000000 triangles.");
        return new { version = model.Header.Version.ToString(), meshes = parts.Length, vertices, triangles };
    }

    private object ExportGlb(NativeGltf native, Request r, string location)
    {
        var path = Paths.Asset(r.Path);
        var file = FileInPack(r);
        var source = AssetData.Read(file);
        var geometryPath = path;
        var geometry = source;
        if (Path.GetExtension(path) == ".wsmodel")
        {
            geometryPath = Paths.Asset(Inspector.ReadWsModel(file.Name, source).GeometryPath);
            var resolved = packs.FindFile(geometryPath) ?? throw new FileNotFoundException("Referenced geometry is missing.");
            geometry = AssetData.Read(resolved);
        }
        if (Path.GetExtension(geometryPath) != ".rigid_model_v2")
            throw new ArgumentException("Choose a .rigid_model_v2 or a .wsmodel with RMV2 geometry.");
        var headers = Inspector.ReadHeaders(geometry);
        if (headers.LodHeaders.Length is 0 or > 16 || headers.LodHeaders.Sum(l => (long)l.MeshCount) > 4096 ||
            headers.LodHeaders[0].MeshCount is 0 or > 512 || headers.LodHeaders[0].TotalLodIndexSize > 6_000_000 ||
            headers.LodHeaders[0].TotalLodVertexSize > 32_000_000)
            throw new InvalidDataException("Invalid or oversized model for LOD 0 export.");
        var data = native.Export(services, PackFile.CreateFromBytes(Path.GetFileName(geometryPath), geometry));
        var scene = GlbValidation.Inspect(data);
        _ = native.Parse(data);
        var sourceTriangles = headers.LodHeaders[0].TotalLodIndexSize / 6;
        var plan = new
        {
            r.PackId, path, sourceSha256 = AssetData.Hash(source), geometryPath, geometrySha256 = AssetData.Hash(geometry),
            sourceLods = headers.LodHeaders.Length, sourceSkeleton = headers.Header.SkeletonName, lod = 0,
            sourceTriangles, triangleCountChanged = sourceTriangles != scene.Triangles,
            staticGeometryOnly = true, exportMaterials = false, r.FileName, bytes = data.Length, sha256 = AssetData.Hash(data), scene
        };
        var planSha256 = GltfPlan(r, plan, location);
        if (r.Confirm)
        {
            using var fileStream = new FileStream(Paths.Exchange(exchange, r.FileName, true), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None);
            fileStream.Write(data);
            fileStream.Flush(true);
            fileStream.Position = 0;
            if (Convert.ToHexString(SHA256.HashData(fileStream)) != plan.sha256)
                throw new IOException("GLB output readback mismatch. Inspect the exchange folder.");
        }
        return new { plan, planSha256, applied = r.Confirm };
    }

    private static string GltfPlan(Request r, object plan, string location)
    {
        var hash = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new { r.Tool, location, plan }, Protocol.Json));
        if (r.Confirm && !string.Equals(hash, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale expectedSha256. Review the glTF plan again.");
        return hash;
    }
}
