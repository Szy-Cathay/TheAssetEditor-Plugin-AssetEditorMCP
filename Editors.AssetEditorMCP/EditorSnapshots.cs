using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Editors.Shared.Core.Editors.TextEditor;
using Shared.Core.ToolCreation;
using Shared.GameFormats.AnimationMeta.Parsing;
using Shared.GameFormats.AnimationPack;
using Shared.GameFormats.Bmd;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Only fixed adapters below may access non-public AE members. Client paths never enter these functions.
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static object RequiredPart(object target, string name) =>
        target.GetType().GetProperty(name, InstanceMembers)?.GetValue(target) ??
        target.GetType().GetField(name, InstanceMembers)?.GetValue(target) ??
        throw new InvalidOperationException($"Load a document with {name} first.");

    private static object? Adapter(object target, string method, params object?[] args) =>
        target.GetType().GetMethods(InstanceMembers).Single(m => m.Name == method && m.GetParameters().Length == args.Length)
            .Invoke(target, args);

    private static string? SnapshotFormat(string? id) => id switch
    {
        "AnimationKeyFrame_Editor" or "VisualSkeletonEditor" => ".anim", "BMD_Editor" => ".bmd", "Csc_Editor" => ".csc", "Vfx_Editor" => ".xml",
        "XML_CampaginBin_Edtior" => ".bin", "Meta_Editor" => ".meta",
        "AnimationPack_Editor" => ".animpack", "MusicProject_Editor" => ".mproj", "Audio_Editor" => ".aproj",
        "XML_Editor" or "XML_VariantMesh_Editor" => "original",
        "XML_Anim_Editor" or "XML_InvBoneEditor" => ".txt",
        _ => null
    };

    private byte[] EditorBytes(IEditorInterface tab, string id, string destination)
    {
        switch (id)
        {
            case "XML_Anim_Editor" or "XML_InvBoneEditor":
                // AE exposes a diagnostic dump only. Never label this display text as a binary animation or matrix.
                return System.Text.Encoding.UTF8.GetBytes((string)RequiredPart(tab,"Text"));
            case "AnimationKeyFrame_Editor":
                var rider = (Editors.Shared.Core.Common.SceneObject)RequiredPart(tab,"Rider");
                if (rider.AnimationClip == null || rider.Skeleton == null) throw new InvalidOperationException("Bind a motion first.");
                var anim = Shared.GameFormats.Animation.AnimationFile.ConvertToBytes(rider.AnimationClip.ConvertToFileFormat(rider.Skeleton));
                if (AnimationLayout.Parse(anim).FrameCount != rider.AnimationClip.DynamicFrames.Count)
                    throw new InvalidDataException("Animation frame count changed.");
                return anim;
            case "BMD_Editor":
                return BmdWriter.Write((BmdFile)RequiredPart(tab, "BmdFile"));
            case "Csc_Editor":
                var writer = tab.GetType().Assembly.GetType("Editors.CscEditor.Data.CscSceneWriter",true)!;
                return (byte[])writer.GetMethod("Write")!.Invoke(null, [RequiredPart(tab, "SceneData")])!;
            case "Vfx_Editor":
                return (byte[])Adapter(RequiredPart(RequiredPart(tab, "_session"), "Document"), "Save")!;
            case "Meta_Editor":
                var meta = (ParsedMetadataFile)RequiredPart(tab, "ParsedFile");
                return MetaParser.GenerateBytes(meta.Version,meta);
            case "XML_CampaginBin_Edtior":
                _ = Adapter(tab,"CaptureSnapshot");
                return CampaignAnimationBinLoader.Write((CampaignAnimationBin)RequiredPart(tab, "Bin"), Path.GetFileNameWithoutExtension(destination));
            case "AnimationPack_Editor" or "MusicProject_Editor" or "Audio_Editor":
                var bytes = (byte[])Adapter(tab, "CaptureSnapshot")!;
                if (bytes.Length == 0 || bytes.AsSpan().SequenceEqual("null"u8)) throw new InvalidDataException("No project.");
                return bytes;
            default:
                var converter = (ITextConverter)RequiredPart(tab, "_converter");
                var data = converter.ToBytes((string)RequiredPart(tab,"Text"), destination,packs,out var error);
                if (error != null || data == null) throw new InvalidDataException(error?.Text ?? "Invalid text.");
                return data;
        }
    }

    private object SnapshotTab(Request r)
    {
        var tab = Tab(r.TabId);
        var id = Registration(tab)?.Id.Value ?? throw new InvalidOperationException("Unregistered editor.");
        var format = SnapshotFormat(id) ?? throw new ArgumentException("No direct document serializer for this tab.");
        var file = (tab as IFileEditor)?.CurrentFile;
        var dest = Paths.Asset(r.TargetPath);
        var path = file == null ? dest : packs.GetFullPath(file);
        if (id == "VisualSkeletonEditor")
        {
            if (file == null || packs.GetPackFileContainer(file) is not { } origin)
                throw new ArgumentException("Load a skeleton document first.");
            var rig = ((Editors.Shared.Core.Common.SceneObject)RequiredPart(tab,"_techSkeletonNode")).Skeleton;
            if (rig == null || rig.HasBoneScale()) throw new InvalidOperationException("Load a skeleton and bake any scale before export.");
            var bones = Enumerable.Range(0,rig.BoneCount).Select(i =>
            {
                var q = rig.Rotation[i];
                return new BoneDefinition(rig.BoneNames[i],rig.GetParentBoneIndex(i),null,
                    Values(rig.Translation[i]),[q.X,q.Y,q.Z,q.W]);
            }).ToArray();
            return RigStructure(r with { PackId = Id(origin), Path = path, SourceSha256 = AssetData.Hash(AssetData.Read(file)),
                Options = JsonSerializer.SerializeToElement(bones,Protocol.Json) });
        }
        if (format == "original") format = Path.GetExtension(path);
        if (id == "Vfx_Editor" && !dest.Split('\\').Contains("vfx"))
            throw new ArgumentException("Choose a path under vfx.");
        var output = EditorBytes(tab,id,dest);
        if (id == "Vfx_Editor")
        {
            var type = tab.GetType().Assembly.GetType("Editors.VfxEditor.Document.VfxDocument", true)!;
            var doc = type.GetMethod("Load")!.Invoke(null, [output])!;
            if (!(bool)RequiredPart(doc,"IsEffect") || !output.AsSpan().SequenceEqual((byte[])Adapter(doc,"Save")!))
                throw new InvalidDataException("The native VFX document did not round-trip.");
        }
        if (id is "BMD_Editor" or "Csc_Editor" or "XML_CampaginBin_Edtior" or "Audio_Editor" or "MusicProject_Editor")
            _ = DataView(dest, output);
        if (id == "Meta_Editor") _ = ParseMeta(output);
        return NewAssetPlan(r with { Path = path }, format, file == null ? [] : AssetData.Read(file), output,
            new { r.TabId, editor = id, leavesOriginalOpen = true });
    }

    private static readonly string[] BmdKinds = ["Prop","Decal","Csc","Vfx","Sound","PolyMesh","PointLight","SpotLight","LightProbe","TerrainHole"];
    private static readonly string[] CscKinds = ["Model","VariantModel","RootRef","Prefab","Animation","Vfx","Sfx","PointLight","SpotLight","Camera","Locator"];

    private object SceneElement(Request r)
    {
        var tab = ActiveTab(r, true);
        var id = Registration(tab)?.Id.Value;
        var kinds = id switch { "BMD_Editor" => BmdKinds, "Csc_Editor" => CscKinds, _ => throw new ArgumentException("Use a BMD or CSC tab.") };
        if (r.Query == "list") return new { r.TabId, kinds };
        var o = r.Options!.Value.Deserialize<ElementOptions>(Protocol.Json)!;
        var kind = r.Text;
        var csc = id == "Csc_Editor";
        if (r.Query != "add" || !kinds.Contains(kind)) throw new ArgumentException("Use add with a listed kind.");
        var extensions = kind switch
        {
            "Model" or "Prop" or "Decal" => new[] { ".rigid_model_v2", ".wsmodel" },
            "VariantModel" => [".variantmeshdefinition"], "Csc" or "RootRef" => [".csc"],
            "Animation" => [".anim"], "Prefab" => [".bmd"], _ => Array.Empty<string>()
        };
        var argument = o.Name?.Trim() ?? "";
        if (extensions.Length > 0)
        {
            var path = Paths.Asset(o.AssetPath);
            if (!extensions.Contains(Path.GetExtension(path))) throw new ArgumentException("Wrong file type.");
            var input = FileInPack(new("info",r.PackId,path));
            if (input == (tab as IFileEditor)?.CurrentFile) throw new ArgumentException("Cannot reference this document itself.");
            argument = packs.GetFullPath(input);
        }
        else if (kind is "Sound" or "Vfx" or "Sfx" && string.IsNullOrEmpty(argument))
            throw new ArgumentException("A name is required.");
        else if (argument.Length > 512 || argument.Any(char.IsControl)) throw new ArgumentException("Invalid name.");
        if (csc && !(bool)RequiredPart(tab,"ManifestEditable")) throw new InvalidOperationException("Scene structure locked.");
        var selected = tab.GetType().GetProperty(csc ? "SelectedElement" : "SelectedComponent")!.GetValue(tab);
        var plan = new { r.TabId, kind, argument, r.PackId, selected = selected == null ? null : Id(selected),
            before = AssetData.Hash(EditorBytes(tab,id!, "")) };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r, hash);
        if (csc)
        {
            var method = tab.GetType().GetMethod("AddElement", InstanceMembers)!;
            method.Invoke(tab,[Enum.Parse(method.GetParameters()[0].ParameterType,kind!),argument]);
        }
        else
        {
            var file = (BmdFile)RequiredPart(tab,"BmdFile");
            var factory = tab.GetType().Assembly.GetType("Editors.BmdEditor.Services.BmdElementFactory",true)!;
            var (collection,panel) = kind switch
            {
                "Prop" or "Decal" => ("PropInfos","Props"), "Csc" => ("CscInfos","CscInfos"),
                "Vfx" => ("VfxInfos","VfxInfos"), "Sound" => ("Sounds","Sounds"),
                "PolyMesh" => ("PolyMeshes","PolyMeshes"), _ => (kind+"s",kind+"s")
            };
            var create = factory.GetMethod("Create"+(kind=="Decal" ? "Prop" : kind))!;
            object?[] parameters = kind switch
            {
                "Prop" or "Decal" => [argument, kind=="Decal"],
                "Sound" or "Vfx" or "Csc" or "PolyMesh" => [argument], _ => []
            };
            var list = (IList)RequiredPart(file, collection);
            var entry = create.Invoke(null,parameters);
            list.Add(entry);
            try { Adapter(tab,"RebuildAfterEdit"); }
            catch { list.Remove(entry); Adapter(tab,"RebuildAfterEdit"); throw; }
            Adapter(tab, "Edited", (object?)null);
            var added = ((IEnumerable)RequiredPart(tab,panel)).Cast<object>().LastOrDefault();
            if (added != null) Adapter(tab,"SelectComponent",added);
        }
        var after = AssetData.Hash(EditorBytes(tab,id!,""));
        if (after == plan.before) throw new InvalidOperationException("AE did not add the requested element.");
        return new { r.TabId, applied = true, planSha256 = hash, after };
    }
}
