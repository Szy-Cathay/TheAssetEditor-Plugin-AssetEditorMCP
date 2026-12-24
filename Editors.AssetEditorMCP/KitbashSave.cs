using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using GameWorld.Core.Components;
using GameWorld.Core.Rendering.Geometry;
using GameWorld.Core.Rendering.Materials.Capabilities;
using GameWorld.Core.Rendering.Materials.Serialization;
using GameWorld.Core.Rendering.Materials.Shaders;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Utility;
using Shared.Core.ToolCreation;
using Shared.GameFormats.RigidModel;
using Shared.GameFormats.RigidModel.LodHeader;
using Shared.GameFormats.RigidModel.Types;
using Shared.GameFormats.WsModel;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object SaveModel(Request r)
    {
        var target = Editable(r.PackId);
        var tab = Tab(r.TabId);
        var scene = Kitbash(tab) ?? throw new ArgumentException("Expected a Kitbash tab.");
        if (editors.GetAllEditors().IndexOf(tab) != editors.GetCurrentEditor())
            throw new InvalidOperationException("Select the target Kitbash tab before saving.");
        var path = Paths.Asset(r.Path);
        var ws = Path.GetExtension(path) == ".wsmodel";
        if ((!ws && Path.GetExtension(path) != ".rigid_model_v2") || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
            throw new ArgumentException("Choose a new .wsmodel or .rigid_model_v2 path.");
        var geometry = Path.ChangeExtension(path, ".rigid_model_v2");
        var main = scene.GetNodeByName<MainEditableNode>(SpecialNodes.EditableModel)
            ?? throw new InvalidOperationException("Kitbash has no editable model.");
        var lods = main.GetLodNodes().OrderBy(l => l.LodValue).ToArray();
        var meshes = lods.Select(l => l.GetAllModels(false)).ToArray();
        var all = meshes.SelectMany(m => m).ToArray();
        var source = SourceHeaders(tab);
        if (lods.Length == 0 || (source.LodHeaders.Length != lods.Length && !(source.LodHeaders.Length == 1 && lods.Length <= 5)) ||
            lods.Where((l, i) => l.LodValue != i).Any() ||
            meshes.Any(m => m.Count == 0))
            throw new InvalidOperationException("Expected consecutive, nonempty LODs matching the source or expanded from a single level.");
        // The format constrains indices per mesh. SerializeGeometry checks each part independently.
        if (!all.ToHashSet().SetEquals(scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>().Where(m => Ancestors(m).Contains(main))) ||
            all.Any(m => scene.GetWorldPosition(m) != Matrix.Identity || m.AttachmentBoneResolver != null || m.AttachmentOuterWorld != Matrix.Identity))
            throw new InvalidOperationException("Unsupported hierarchy, unbaked transform or external attachment.");
        if (all.Any(m => m.Material.TryGetCapability<MetalRoughCapability>()?.BuildingBlend != null &&
            (!ws || !m.Material.KeepsBuildingBlend(m.Geometry.VertexFormat))))
            throw new InvalidOperationException("Building blends need unchanged external bindings. Save as .wsmodel and edit .material via ae_data_edit.");
        if (!ws && all.Any(m => m.Material.LoadedFrom != null || m.Material.TryGetCapability<EmissiveCapability>() != null))
            throw new ArgumentException("Choose .wsmodel to preserve external material bindings and shader parameters.");

        var outputs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var reused = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var builder = scopes.GetRequiredService<MeshBuilderService>(tab);
        outputs.Add(geometry, SerializeGeometry(builder, source, main, meshes));
        if (ws)
            outputs.Add(path, SerializeWsModel(path, geometry, meshes, outputs, reused));

        var folder = target.ContainerType == PackFileContainerType.SystemFolder;
        var ignored = target.PackFileSettings.IgnoredFilesWhenSerializing.Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(PathNormalization.NormalizeFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (relative, data) in outputs)
        {
            if (data.Length > AssetData.MaxSize)
                throw new InvalidDataException("A model output exceeds the AE byte array limit.");
            if (folder)
                Paths.CheckProject(target, relative, null);
            if (packs.IsPathTaken(target, relative) || packs.FindFile(relative) != null || ignored.Contains(relative))
                throw new IOException($"Output already exists or is ignored: {relative}. Choose another path.");
            for (var dir = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                if (target.ContainsFile(dir) || (folder && File.Exists(Path.Combine(target.SystemFilePath!, dir))))
                    throw new IOException($"Parent is a file: {dir}.");
        }

        var files = outputs.Select(x => new { path = x.Key, bytes = x.Value.Length, sha256 = AssetData.Hash(x.Value) }).ToArray();
        var check = ModelCheck(target, path, outputs);
        var dependencies = check.Summary();
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new { r.TabId, r.PackId, files, reused, check.Items }, Protocol.Json));
        if (r.Confirm)
        {
            if (!string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Missing or stale expectedSha256. Run without confirm and review planSha256.");
            // Publish the WSModel last. A folder project can write a prefix of the batch on an I/O failure.
            try
            {
                packs.AddFilesToPack(target, outputs.Select(x => new NewPackFileEntry(Path.GetDirectoryName(x.Key) ?? "",
                    PackFile.CreateFromBytes(Path.GetFileName(x.Key), x.Value))).ToList());
                foreach (var (relative, data) in outputs)
                    if (target.FindFile(relative) is not { } file || !AssetData.Read(file).AsSpan().SequenceEqual(data))
                        throw new IOException($"Readback failed: {relative}.");
            }
            catch (Exception e)
            {
                throw new IOException($"Model export incomplete. Inspect the planned paths for partial output. {e.Message}", e);
            }
        }
        return new
        {
            r.TabId, r.PackId, path, geometryPath = geometry, planSha256, files, reusedMaterials = reused.Keys.ToArray(), dependencies,
            version = source.Header.Version.ToString(), meshesPerLod = meshes.Select(l => l.Count).ToArray(),
            written = r.Confirm, savedToFolder = folder && r.Confirm, needsPackSave = !folder && r.Confirm,
            sourceTabModified = tab is ISaveableEditor { HasUnsavedChanges: true }
        };
    }

    private RmvFile SourceHeaders(IEditorInterface tab)
    {
        var file = (tab as IFileEditor)?.CurrentFile ?? throw new ArgumentException("Open a model from a pack first.");
        if (file.Extension.Equals(".wsmodel", StringComparison.OrdinalIgnoreCase))
        {
            var ws = Inspector.ReadWsModel(file.Name, AssetData.Read(file));
            file = packs.FindFile(Paths.Asset(ws.GeometryPath)) ?? throw new FileNotFoundException("Source geometry is missing.");
        }
        if (!file.Extension.Equals(".rigid_model_v2", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Open .wsmodel or .rigid_model_v2 in Kitbash.");
        return Inspector.ReadHeaders(AssetData.Read(file));
    }

    private static byte[] SerializeGeometry(MeshBuilderService builder, RmvFile source, MainEditableNode main,
        List<Rmv2MeshNode>[] meshes)
    {
        var version = source.Header.Version;
        var lodFactory = LodHeaderFactory.Create();
        var rmv = new RmvFile
        {
            Header = new RmvFileHeader
            {
                _fileType = "RMV2"u8.ToArray(), Version = version, LodCount = (uint)meshes.Length,
                SkeletonName = main.SkeletonNode.Skeleton?.SkeletonName ?? source.Header.SkeletonName
            },
            LodHeaders = Enumerable.Range(0, meshes.Length).Select(i => source.LodHeaders.Length == meshes.Length
                ? lodFactory.CreateEmpty(version, source.LodHeaders[i].LodCameraDistance, (uint)i, source.LodHeaders[i].QualityLvl)
                : lodFactory.CreateEmpty(version, NewLodDistance(version, i, meshes.Length), (uint)i, (byte)(i == 0 ? 2 : 0))).ToArray(),
            ModelList = new RmvModel[meshes.Length][]
        };
        for (var lod = 0; lod < meshes.Length; lod++)
        {
            rmv.ModelList[lod] = new RmvModel[meshes[lod].Count];
            for (var part = 0; part < meshes[lod].Count; part++)
            {
                var mesh = meshes[lod][part];
                // AE normalizes weights and tangent frames in place. Never run it on the editor's live arrays.
                using var copy = mesh.Geometry.Clone(false);
                copy.VertexArray = mesh.Geometry.VertexArray.ToArray();
                copy.IndexArray = mesh.Geometry.IndexArray.ToArray();
                if (copy.VertexCount() is 0 or > RmvMesh.MaxVertexCount || copy.IndexArray.Length == 0 ||
                    copy.IndexArray.Length % 3 != 0 || copy.IndexArray.Any(i => i >= copy.VertexCount()))
                    throw new InvalidDataException($"Invalid mesh: LOD {lod}, part {part}.");
                if (copy.VertexArray.Any(v => !FitsHalf(v.Position.X) || !FitsHalf(v.Position.Y) || !FitsHalf(v.Position.Z)))
                    throw new InvalidDataException($"Vertex outside the RMV2 position range: LOD {lod}, part {part}.");
                MeshBuilderService.NormalizeBoneWeights(copy);
                var material = new MaterialToRmvSerializer().CreateMaterialFromCapabilityMaterial(mesh.Material);
                material.UpdateInternalState(copy.VertexFormat);
                material.ModelName = mesh.Name;
                material.PivotPoint = mesh.PivotPoint;
                material.EnrichDataBeforeSaving(main.AttachmentPoints, mesh.AnimationMatrixOverride);
                var model = new RmvModel
                {
                    CommonHeader = RmvCommonHeader.CreateDefault(), Material = material,
                    Mesh = builder.CreateRmvMeshFromGeometry(copy, lod, part, mesh.Name)
                };
                model.UpdateBoundingBox(new BoundingBox(copy.BoundingBox.Min + mesh.PivotPoint, copy.BoundingBox.Max + mesh.PivotPoint));
                model.UpdateModelTypeFlag(material.MaterialId);
                rmv.ModelList[lod][part] = model;
            }
        }
        rmv.RecalculateOffsets();
        return ModelFactory.Create().Save(rmv); // AE also reloads and validates the generated bytes.
    }

    private static bool FitsHalf(float coordinate) => Math.Abs(coordinate) <= (float)Half.MaxValue;

    private byte[] SerializeWsModel(string path, string geometry, List<Rmv2MeshNode>[] meshes,
        Dictionary<string, byte[]> outputs, Dictionary<string, string> reused)
    {
        var materials = new XElement("materials");
        var directory = Path.Combine(Path.GetDirectoryName(path) ?? "", "materials", Path.GetFileNameWithoutExtension(path));
        var prefix = "mcp_" + AssetData.Hash(Encoding.UTF8.GetBytes(path))[..12].ToLowerInvariant();
        for (var lod = 0; lod < meshes.Length; lod++)
        {
            for (var part = 0; part < meshes[lod].Count; part++)
            {
                var mesh = meshes[lod][part];
                var format = mesh.Geometry.VertexFormat;
                var name = $"{prefix}_lod{lod}_part{part}";
                if (mesh.Material.KeepsBuildingBlend(format))
                {
                    var pathToBlend = Paths.Asset(mesh.Material.LoadedFrom!.Path);
                    var blend = packs.FindFile(pathToBlend) ?? throw new FileNotFoundException($"Missing material: {pathToBlend}");
                    reused[pathToBlend] = AssetData.Hash(AssetData.Read(blend));
                    materials.Add(new XElement("material", new XAttribute("lod_index", lod), new XAttribute("part_index", part), pathToBlend));
                    continue;
                }
                var (fileName, xml) = Template(mesh.Material, name, format);
                string binding;
                // Compare serializable state as AE does. Unchanged vanilla files can contain shader data absent from a template.
                if (mesh.Material.LoadedFrom is { } loaded && loaded.VertexFormat == format &&
                    Template(loaded.Material, name, format).Xml == xml)
                {
                    binding = Paths.Asset(loaded.Path);
                    if (!reused.ContainsKey(binding))
                    {
                        var original = packs.FindFile(binding) ?? throw new FileNotFoundException($"Missing material: {binding}");
                        reused.Add(binding, AssetData.Hash(AssetData.Read(original)));
                    }
                }
                else
                {
                    var parsed = new WsModelMaterialFile(xml);
                    if (parsed.Alpha != mesh.Material.GetCapability<MaterialBaseCapability>().UseAlpha ||
                        Slots(mesh.Material).Where(t => t.UseTexture && !string.IsNullOrWhiteSpace(t.TexturePath)).Any(t =>
                            !parsed.Textures.TryGetValue(t.Type, out var texture) || Paths.Asset(texture) != Paths.Asset(t.TexturePath)))
                        throw new InvalidDataException($"Material template lost a texture or alpha setting on {mesh.Name}.");
                    binding = Paths.Asset(Path.Combine(directory, fileName));
                    outputs.Add(binding, Encoding.UTF8.GetBytes(xml));
                }
                materials.Add(new XElement("material", new XAttribute("lod_index", lod), new XAttribute("part_index", part), binding));
            }
        }
        var model = new XElement("model", new XAttribute("version", 1), new XElement("geometry", geometry), materials);
        var data = Encoding.UTF8.GetBytes(model.ToString());
        var check = new WsModelFile(PackFile.CreateFromBytes(Path.GetFileName(path), data));
        if (check.GeometryPath != geometry || check.MaterialList.Count != meshes.Sum(m => m.Count))
            throw new InvalidDataException("WSModel readback failed.");
        return data;
    }

    private (string FileName, string Xml) Template(CapabilityMaterial material, string name, UiVertexFormat format)
    {
        var template = new WsMaterialTemplateEditor(material, settings.CurrentSettings.CurrentGame);
        var fileName = template.AddTemplateHeader(name, format, material);
        foreach (var capability in material.Capabilities)
            capability.SerializeToWsModel(template);
        return (fileName, template.GetCompletedMaterialString());
    }
}
