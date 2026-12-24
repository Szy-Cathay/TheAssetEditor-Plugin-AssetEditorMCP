using System.IO;
using System.Reflection;
using GameWorld.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.PackFiles.Models;
using Shared.Core.Plugins;
using Shared.GameFormats.RigidModel;

namespace AssetEditorMCP;

// Bind only the public entry points of AE's optional, already-loaded glTF plugin. A missing
// converter must not disable read-only pack inspection, Kitbash, or the other MCP tools.
internal sealed partial class NativeGltf
{
    private const string ExportNs = "Editors.GltfImportExport.Exporting.Exporters.RmvToGltf.";
    private const string ImportNs = "Editors.GltfImportExport.Importing.Importers.GltfToRmv.";
    private readonly Assembly gltf;
    private readonly MethodInfo build;
    private readonly Type scene;

    internal static bool Available(PluginCatalog catalog) => Find(catalog) != null;

    private static Assembly? Find(PluginCatalog catalog) =>
        catalog.Plugins.SingleOrDefault(p => p.Id == "gltf" && p.Source == PluginSource.BuiltIn && p.Status == PluginStatus.Loaded)?.Assembly;

    internal NativeGltf(PluginCatalog catalog)
    {
        gltf = Find(catalog) ?? throw new InvalidOperationException("Enable AE's built-in glTF Import and Export plugin and restart AE.");
        build = Required(ImportNs + "Helper.RmvMeshBuilder").GetMethod("Build", BindingFlags.Static | BindingFlags.Public)
            ?? throw Incompatible();
        scene = build.GetParameters()[1].ParameterType;
        if (scene.FullName != "SharpGLTF.Schema2.ModelRoot")
            throw Incompatible();
    }

    private static InvalidOperationException Incompatible() => new("This AE glTF plugin has an incompatible public API.");

    private Type Required(string name) => gltf.GetType(name) ?? throw Incompatible();

    private static object Options(Type type, Dictionary<string, object?> values)
    {
        var constructor = type.GetConstructors().Single();
        var args = constructor.GetParameters().Select(parameter =>
            values.Remove(parameter.Name!, out var arg) ? arg :
            parameter.HasDefaultValue ? parameter.DefaultValue : throw Incompatible()).ToArray();
        if (values.Count != 0)
            throw Incompatible();
        return constructor.Invoke(args);
    }

    internal object Parse(byte[] bytes)
    {
        var read = scene.GetMethod("ParseGLB", BindingFlags.Public | BindingFlags.Static) ?? throw Incompatible();
        return read.Invoke(null, [new ArraySegment<byte>(bytes), null]) ?? throw Incompatible();
    }

    internal byte[] Export(IServiceProvider services, PackFile input)
    {
        // Intercept only the final scene. The native file saver may show dialogs or overwrite
        // files and is unsuitable for preview. Do not enable file-based texture handlers here.
        var sink = (GltfMemorySink)DispatchProxy.Create(Required(ExportNs + "Helpers.IGltfSceneSaver"), typeof(GltfMemorySink));
        using var scope = services.CreateScope();
        // Resolve only the supplied RMV2 snapshot. Looking for sibling materials via the live
        // pack service would require a registered file path and could change between calls.
        var exporter = ActivatorUtilities.CreateInstance(scope.ServiceProvider, Required(ExportNs + "RmvToGltfStaticExporter"),
            sink, new ModelAssetResolver());
        var options = Options(Required(ExportNs + "RmvToGltfExporterSettings"), new()
        {
            ["InputModelFile"] = input, ["InputAnimationFiles"] = new List<PackFile>(), ["OutputPath"] = "preview.glb",
            ["ExportMaterials"] = false, ["ConvertMaterialTextureToBlender"] = false,
            ["ConvertNormalTextureToBlue"] = false, ["ExportAnimations"] = false, ["MirrorMesh"] = true
        });
        var export = exporter.GetType().GetMethod("Export", [options.GetType()]) ?? throw Incompatible();
        export.Invoke(exporter, [options]);
        var write = scene.GetMethods().Single(m => m.Name == "WriteGLB" && m.GetParameters().Length == 1);
        var segment = (ArraySegment<byte>)write.Invoke(sink.Scene ?? throw Incompatible(), [null])!;
        return segment.Count <= AssetData.MaxSize ? segment.ToArray() : throw new InvalidDataException("GLB exceeds the AE byte array limit.");
    }

    internal RmvFile BuildStatic(object root, IPackFileContainer target, string name, string destination)
    {
        var options = Options(Required(ImportNs + "GltfImporterSettings"), new()
        {
            ["InputGltfFile"] = name, ["DestinationPackPath"] = destination, ["DestinationPackFileContainer"] = target,
            ["SelectedGame"] = target.PackFileSettings.Game, ["ImportMeshes"] = true, ["ImportMaterials"] = false,
            ["ConvertMaterialFromBlenderType"] = false, ["ConvertNormalTextureFromBlueToOrangeType"] = false,
            ["ImportAnimations"] = false, ["AnimationKeysPerSecond"] = 30f, ["AutoScaleHumanoid"] = false,
            ["OverwriteExisting"] = false
        });
        // This public builder applies node transforms and handles RMV2 index limits without touching the pack.
        return build.Invoke(null, [options, root, null, ""]) as RmvFile ?? throw new InvalidDataException("No static meshes in the scene.");
    }
}

internal class GltfMemorySink : DispatchProxy
{
    public GltfMemorySink() { }
    internal bool EmbedTextures { get; set; }
    internal object? Scene { get; private set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != "Save" || args is not { Length: 2 or 3 } || Scene != null ||
            (!EmbedTextures && args.Length == 3 && args[2] is IEnumerable<string> files && files.Any()))
            throw new InvalidOperationException("Expected one self-contained scene with no sidecar files.");
        Scene = args[0];
        return null;
    }
}
