using System.IO;
using System.Reflection;
using GameWorld.Core.Animation;
using Shared.Core.Plugins;
using Shared.GameFormats.Animation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private const string RemapPlugin = "animation-retarget", RiderPlugin = "rider-animation-editor";
    private Assembly? BuiltinAssembly(string id) => catalog.Plugins.SingleOrDefault(p =>
        p.Source == PluginSource.BuiltIn && p.Status == PluginStatus.Loaded && p.Id == id)?.Assembly;

    private sealed record MotionInput(byte[] Data, AnimationFile File, GameSkeleton Skeleton, AnimationClip Clip, object Source);

    private MotionInput ReadMotion(string? packId, string? path)
    {
        var data = SourceOfType(new("info", packId, path), ".anim", 16 * 1024 * 1024);
        var layout = AnimationLayout.Parse(data);
        var file = layout.File;
        if (file.Header.Version is not (7 or 8) || layout.FrameCount < 2 || file.Header.AnimationTotalPlayTimeInSec <= 0)
            throw new ArgumentException("Use a v7/v8 motion with at least two frames and positive duration.");
        var bindPath = Paths.Asset(@"animations\skeletons\" + Paths.Leaf(file.Header.SkeletonName) + ".anim");
        var bind = packs.FindFile(bindPath) ?? throw new FileNotFoundException($"Missing active skeleton {bindPath}.");
        var bindId = Id(packs.GetPackFileContainer(bind) ?? throw new InvalidOperationException("Cannot locate the skeleton pack."));
        var bindBytes = SourceOfType(new("info", bindId, bindPath), ".anim", 16 * 1024 * 1024);
        var skeleton = BindSkeleton(AnimationLayout.Parse(bindBytes).File);
        if (!string.Equals(file.Header.SkeletonName, skeleton.SkeletonName, StringComparison.OrdinalIgnoreCase) ||
            (long)layout.FrameCount * skeleton.BoneCount > 250_000)
            throw new InvalidDataException("Incompatible skeleton or more than 250000 frame/bone pairs.");
        var names = file.Bones.Select(b => b.Name).ToArray();
        var unnamed = names.All(string.IsNullOrEmpty);
        if (unnamed ? names.Length != skeleton.BoneCount :
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            names.Any(n => !skeleton.BoneNames.Contains(n, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("Cannot unambiguously map all source tracks to the active skeleton.");
        var clip = new AnimationClip(file, skeleton);
        if (clip.DynamicFrames.Count != layout.FrameCount)
            throw new InvalidDataException("An input animation part contains no tracks.");
        return new(data, file, skeleton, clip, new
        {
            packId, path = Paths.Asset(path), sha256 = AssetData.Hash(data), bindPath, bindPackId = bindId,
            bindSha256 = AssetData.Hash(bindBytes), skeleton.SkeletonName, frames = clip.DynamicFrames.Count
        });
    }

    private object TransferMotion(Request r)
    {
        var options = r.Transfer ?? throw new ArgumentException("Missing motion settings.");
        var pluginId = r.Tool == "retarget" ? RemapPlugin : RiderPlugin;
        var assembly = BuiltinAssembly(pluginId) ?? throw new InvalidOperationException($"Enable AE's built-in {pluginId} plugin and restart.");
        var motion = ReadMotion(r.PackId, r.Path);
        var rigBytes = SourceOfType(new("info", options.SkeletonPackId, options.SkeletonPath), ".anim", 16 * 1024 * 1024);
        var rig = BindSkeleton(AnimationLayout.Parse(rigBytes).File);
        try
        {
            var (clip, settings) = r.Tool == "retarget" ? Remap(assembly, motion, rig, options) : Ride(assembly, motion, rig, options);
            var destination = r.Tool == "retarget" ? rig : motion.Skeleton;
            if (clip.DynamicFrames.Count != motion.Clip.DynamicFrames.Count ||
                clip.DynamicFrames.Any(f => f.Position.Any(v => !float.IsFinite(v.LengthSquared())) ||
                    f.Rotation.Any(q => q.LengthSquared() is < .95f or > 1.05f || !float.IsFinite(q.LengthSquared()))))
                throw new InvalidDataException("Conversion produced invalid channels.");
            var header = motion.File.Header;
            var file = clip.ConvertToFileFormat(destination, header.Version, header.UnknownValue_v8, header.FlagVariables);
            file.Header.AnimationTotalPlayTimeInSec = header.AnimationTotalPlayTimeInSec;
            file.Header.FrameRate = header.FrameRate;
            var bytes = AnimationFile.ConvertToBytes(file);
            var check = AnimationLayout.Parse(bytes);
            if (check.FrameCount != clip.DynamicFrames.Count || check.File.Header.SkeletonName != destination.SkeletonName)
                throw new InvalidDataException("Did not preserve output frame count and skeleton.");
            return NewAssetPlan(r, ".anim", motion.Data, bytes, new
            {
                motion.Source, pluginId, options.SkeletonPackId, options.SkeletonPath, skeletonSha256 = AssetData.Hash(rigBytes),
                outputSkeleton = destination.SkeletonName, check.FrameCount, header.Version, header.FrameRate,
                duration = header.AnimationTotalPlayTimeInSec, settings
            });
        }
        catch (TargetInvocationException e)
        {
            throw new InvalidDataException($"AE {pluginId}: {e.GetBaseException().Message}");
        }
    }

    // The optional editor assemblies stay in their own load contexts. Invoke only these fixed public services.
    private static (AnimationClip, object) Remap(Assembly asm, MotionInput input, GameSkeleton target, TransferOptions options)
    {
        var source = input.Skeleton;
        if (source.SkeletonName.Equals(target.SkeletonName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Retarget to a different skeleton name.");
        if ((long)input.Clip.DynamicFrames.Count * target.BoneCount > 250_000)
            throw new InvalidDataException("Target exceeds 250000 frame/bone pairs.");
        var names = StringComparer.OrdinalIgnoreCase;
        var indices = source.BoneNames.Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index, names);
        var mapping = target.BoneNames.Select(name => indices.GetValueOrDefault(name, -1)).ToArray();
        var links = options.Links ?? [];
        var overrides = new HashSet<int>();
        if (links.Length > target.BoneCount)
            throw new ArgumentException("Too many bone links.");
        foreach (var link in links)
        {
            if (link == null || string.IsNullOrWhiteSpace(link.Source) || !indices.TryGetValue(link.Source, out var from))
                throw new ArgumentException("Unknown source bone.");
            var to = target.BoneNames.FindIndex(n => names.Equals(n, link.Target));
            if (to < 0 || !overrides.Add(to))
                throw new ArgumentException("Unknown or duplicate target bone.");
            mapping[to] = from;
        }
        var matched = mapping.Where(i => i >= 0).ToArray();
        if (mapping[0] != 0 || matched.Length < 2 || matched.Distinct().Count() != matched.Length)
            throw new ArgumentException("Map the root to the root and at least one other bone. Use unique source bones.");
        const string ns = "Editors.AnimatioReTarget.Editor.";
        var settings = Activator.CreateInstance(asm.GetType(ns + "Settings.AnimationGenerationSettings", true)!)!;
        settings.GetType().GetProperty("ApplyRelativeScale")!.SetValue(settings, options.RelativeScale);
        var type = asm.GetType(ns + "BoneHandling.SkeletonBoneNode_new", true)!;
        var bones = Array.CreateInstance(type, mapping.Length);
        for (int i = 0; i < mapping.Length; ++i)
        {
            var bone = Activator.CreateInstance(type, target.BoneNames[i], i, target.GetParentBoneIndex(i))!;
            type.GetProperty("MappedIndex")!.SetValue(bone, mapping[i]);
            type.GetProperty("HasMapping")!.SetValue(bone, mapping[i] >= 0);
            bones.SetValue(bone, i);
        }
        var service = asm.GetType(ns + "AnimationRemapperService", true)!;
        var instance = Activator.CreateInstance(service, settings, bones)!;
        var output = (AnimationClip)service.GetMethod("ReMapAnimation")!.Invoke(instance, [source, target, input.Clip])!;
        return (output, new
        {
            options.RelativeScale, matched = matched.Length, unmapped = mapping.Length - matched.Length,
            mapping = target.BoneNames.Select((name, i) => new { target = name, source = mapping[i] < 0 ? null : source.BoneNames[mapping[i]] }).ToArray()
        });
    }

    private (AnimationClip, object) Ride(Assembly asm, MotionInput rider, GameSkeleton tech, TransferOptions options)
    {
        if (options.Direction is not ("attached" or "synchronized") || string.IsNullOrWhiteSpace(options.AttachBone))
            throw new ArgumentException("Choose attached or synchronized and give the mount attachment bone name.");
        var mount = ReadMotion(options.MountPackId, options.MountPath);
        var id = tech.BoneNames.FindIndex(n => n.Equals(options.AttachBone, StringComparison.OrdinalIgnoreCase));
        if (id < 0 || tech.GetParentBoneIndex(id) < 0 || rider.Skeleton.BoneCount < 2 ||
            rider.Skeleton.GetDirectChildBones(0).Count == 0 ||
            (long)rider.Clip.DynamicFrames.Count * mount.Skeleton.BoneCount > 250_000)
            throw new ArgumentException("Invalid attachment bone, rider root or excessive sampling cost.");
        var type = asm.GetType("AnimationEditor.MountAnimationCreator.Services.RiderAttachmentConverter", true)!;
        var instance = Activator.CreateInstance(type, rider.Skeleton, mount.Skeleton, mount.Clip, tech, id)!;
        var attached = (bool)type.GetMethod("IsAttached")!.Invoke(null, [rider.Clip])!;
        var method = options.Direction == "attached" ? "ToAttached" : "ToSynchronized";
        var output = (AnimationClip)type.GetMethod(method)!.Invoke(instance, [rider.Clip])!;
        return (output, new { options.Direction, options.AttachBone, attachmentId = id, mount = mount.Source,
            inputRootAtOrigin = attached, matchedByNormalizedTime = true, changesSlots = false });
    }
}
