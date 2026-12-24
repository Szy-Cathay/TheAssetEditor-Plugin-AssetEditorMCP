using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.GameFormats.RigidModel;

namespace AssetEditorMCP;

// Native AE builds all the outputs before calling AddFilesToPack. Capture that final batch
// so that dry runs, collision checks and writes follow the same rules as other MCP edits.
internal class GltfBatchSink : DispatchProxy
{
    internal IPackFileService Packs { get; set; } = null!;
    internal List<NewPackFileEntry>? Files { get; private set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == nameof(IPackFileService.GetActiveGamePackFileContainers))
            return Packs.GetActiveGamePackFileContainers();
        if (method?.Name == nameof(IPackFileService.AddFilesToPack) && Files == null &&
            args is [IPackFileContainer, List<NewPackFileEntry> entries])
        {
            Files = entries;
            return null;
        }
        throw new InvalidOperationException($"Unsupported glTF pack operation {method?.Name}.");
    }
}

internal sealed partial class NativeGltf
{
    internal byte[] ExportRig(IServiceProvider services, PackFile input, List<PackFile> clips, bool materials)
    {
        using var scope = services.CreateScope();
        var sink = (GltfMemorySink)DispatchProxy.Create(Required(ExportNs + "Helpers.IGltfSceneSaver"), typeof(GltfMemorySink));
        sink.EmbedTextures = materials;
        var ctor = Required(ExportNs + "RmvToGltfExporter").GetConstructors().Single(c => c.GetParameters().Length == 7);
        var exporter = ctor.Invoke(ctor.GetParameters().Select((p, i) => i == 0 ? (object)sink :
            scope.ServiceProvider.GetRequiredService(p.ParameterType)).ToArray());
        // The native material converter uses intermediate PNGs. Never resolve them relative to a user file.
        var folder = materials ? Directory.CreateTempSubdirectory("AE-MCP-glb-").FullName : "";
        var options = Options(Required(ExportNs + "RmvToGltfExporterSettings"), new()
        {
            ["InputModelFile"] = input, ["InputAnimationFiles"] = clips, ["OutputPath"] = Path.Combine(folder, "model.glb"),
            ["ExportMaterials"] = materials, ["ConvertMaterialTextureToBlender"] = materials,
            ["ConvertNormalTextureToBlue"] = materials, ["ExportAnimations"] = clips.Count != 0, ["MirrorMesh"] = true
        });
        exporter.GetType().GetMethod("Export", [options.GetType()])!.Invoke(exporter, [options]);
        var write = scene.GetMethods().Single(m => m.Name == "WriteGLB" && m.GetParameters().Length == 1);
        return ((ArraySegment<byte>)write.Invoke(sink.Scene ?? throw Incompatible(), [null])!).ToArray();
    }

    internal (List<NewPackFileEntry>, string[]) ImportRig(IServiceProvider services, IPackFileService packs, IPackFileContainer target,
        string path, string destination, RigImportOptions o)
    {
        using var scope = services.CreateScope();
        var sink = (GltfBatchSink)DispatchProxy.Create(typeof(IPackFileService), typeof(GltfBatchSink));
        sink.Packs = packs;
        var importer = ActivatorUtilities.CreateInstance(scope.ServiceProvider, Required(ImportNs + "GltfImporter"), sink);
        var options = Options(Required(ImportNs + "GltfImporterSettings"), new()
        {
            ["InputGltfFile"] = path, ["DestinationPackPath"] = destination, ["DestinationPackFileContainer"] = target,
            ["SelectedGame"] = target.PackFileSettings.Game, ["ImportMeshes"] = o.Meshes, ["ImportMaterials"] = o.Materials,
            ["ConvertMaterialFromBlenderType"] = true, ["ConvertNormalTextureFromBlueToOrangeType"] = true,
            ["ImportAnimations"] = o.Animations, ["AnimationKeysPerSecond"] = 30f, ["AutoScaleHumanoid"] = false,
            ["NewSkeletonName"] = o.NewSkeletonName, ["OverwriteExisting"] = false
        });
        var method = importer.GetType().GetMethods().Single(m => m.Name == "Import" && m.GetParameters().Length == 2);
        var result = method.Invoke(importer, [options, null])!;
        object? Get(string name) => result.GetType().GetProperty(name)?.GetValue(result);
        if (Get("Succeeded") is not true)
            throw new InvalidDataException(string.Join(" ", (IEnumerable<string>)Get("Errors")!) + " " + (Get("Exception") as Exception)?.Message);
        if (sink.Files is not { Count: > 0 }) throw new InvalidDataException("No GLB assets were generated.");
        return (sink.Files, ((IEnumerable<string>)Get("Warnings")!).ToArray());
    }
}

internal sealed partial class EditorTools
{
    private object ExportRig(NativeGltf native, Request r, string location)
    {
        var options = r.Options!.Value.Deserialize<RigExportOptions>(Protocol.Json)!;
        var path = Paths.Asset(r.Path);
        if (Path.GetExtension(path) is not (".wsmodel" or ".rigid_model_v2"))
            throw new ArgumentException("Use a skinned WSModel or RMV2.");
        var input = FileInPack(r);
        var clips = (options.AnimationPaths ?? []).Select(p =>
        {
            if (Path.GetExtension(Paths.Asset(p)) != ".anim") throw new ArgumentException("Use active .anim paths.");
            return packs.FindFile(Paths.Asset(p)) ?? throw new FileNotFoundException(p);
        }).ToList();
        var bytes = native.ExportRig(services, input, clips, options.Materials);
        var scene = GlbValidation.Inspect(bytes, true);
        _ = native.Parse(bytes);
        if (scene.Skins == 0 || scene.Animations != clips.Count)
            throw new InvalidDataException($"Export yielded {scene.Skins} skins and {scene.Animations}/{clips.Count} animations.");
        var plan = new { r.PackId, path, sourceSha256 = AssetData.Hash(AssetData.Read(input)), options, scene,
            r.FileName, bytes = bytes.Length, sha256 = AssetData.Hash(bytes) };
        var planSha256 = GltfPlan(r, plan, location);
        if (r.Confirm) WriteExchange(location, bytes, plan.sha256);
        return new { plan, planSha256, applied = r.Confirm };
    }

    private object ImportRig(NativeGltf native, Request r, string location)
    {
        var o = r.Options!.Value.Deserialize<RigImportOptions>(Protocol.Json)!;
        if (!o.Meshes && !o.Animations) throw new ArgumentException("Choose meshes or animations.");
        if (o.NewSkeletonName != null) Paths.Leaf(o.NewSkeletonName);
        var target = Editable(r.TargetPackId);
        var directory = Paths.Asset(r.TargetPath);
        using var guard = File.Open(location, FileMode.Open, FileAccess.Read, FileShare.Read);
        var data = ReadExchange(location);
        var scene = GlbValidation.Inspect(data, true);
        _ = native.Parse(data);
        var (entries, warnings) = native.ImportRig(services, packs, target, location, directory, o);
        var selected = new Dictionary<string, CopySource>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var path = Paths.Asset(Path.Combine(entry.DirectoyPath, Paths.Leaf(entry.PackFile.Name)));
            var bytes = AssetData.Read(entry.PackFile);
            switch (Path.GetExtension(path))
            {
                case ".anim": _ = AnimationLayout.Parse(bytes); break;
                case ".rigid_model_v2":
                    var model = ModelFactory.Create().Load(bytes);
                    if (scene.Skins > 0 && !model.ModelList.SelectMany(l => l).Any(m => m.Mesh.VertexList.Any(v => v.WeightCount > 0)))
                        throw new InvalidDataException("Imported rig lost vertex weights.");
                    break;
                case ".dds": case ".material": case ".wsmodel": case ".bone_inv_trans_mats": break;
                default: throw new InvalidDataException($"Unexpected output {path}.");
            }
            selected.Add(path, new("glb", r.FileName!, AssetData.Hash(bytes), bytes));
        }
        var details = new { r.Tool, r.FileName, sourceSha256 = AssetData.Hash(data), scene, o, warnings };
        return ApplySelection(r, target, selected, selected.Keys.ToDictionary(k => k, _ => 1), details, 1,
            selected.Values.Sum(s => s.Length), steps: [details]);
    }
}
