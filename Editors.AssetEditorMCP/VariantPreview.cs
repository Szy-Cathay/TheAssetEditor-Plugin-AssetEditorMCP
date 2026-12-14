using System.IO;
using GameWorld.Core.Animation;
using GameWorld.Core.SceneNodes;
using GameWorld.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Games;
using Shared.GameFormats.Animation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record VariantPose(GameSkeleton Skeleton, string? AnimationPath = null, string? PackId = null,
        int? Frame = null, int? FrameCount = null) : ISkeletonProvider;

    private AnimationFile ReadPoseFile(string path, string skeletonName, out string packId)
    {
        if (!path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a .anim file.");
        var owner = packs.GetActiveGamePackFileContainers().LastOrDefault(c => c.ContainsFile(path))
            ?? throw new FileNotFoundException($"Missing pose asset {path}.");
        packId = Id(owner);
        var file = owner.FindFile(path) ?? throw new FileNotFoundException($"Missing pose asset {path}.");
        if (owner.ContainerType == PackFileContainerType.SystemFolder)
            Paths.CheckProject(owner, path, file);
        if (AssetData.Size(file) > 16 * 1024 * 1024)
            throw new InvalidDataException("Use an animation up to 16 MiB.");
        var animation = AnimationLayout.Parse(AssetData.Read(file)).File;
        var header = animation.Header;
        if (!string.Equals(header.SkeletonName, skeletonName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Expected animation for '{skeletonName}', found '{header.SkeletonName}'.");
        return animation;
    }

    private VariantPose ReadPose(Request r, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("No primary skeleton for this composition.");
        var skeletonName = Path.GetFileNameWithoutExtension(name);
        var path = Paths.Asset(@"animations\skeletons\" + skeletonName + ".anim");
        var player = new AnimationPlayer();
        var skeleton = new GameSkeleton(ReadPoseFile(path, skeletonName, out _), player);
        if (r.AnimationPath == null)
            return new(skeleton);
        var animationPath = Paths.Asset(r.AnimationPath);
        var animation = ReadPoseFile(animationPath, skeletonName, out var packId);
        var count = animation.AnimationParts.Sum(p => (long)p.DynamicFrames.Count);
        if (count is < 1 or > 12000 || count * skeleton.BoneCount > 1_000_000)
            throw new InvalidDataException("Animation exceeds the pose sampling budget or has no dynamic frames.");
        var frame = r.Frame ?? 0;
        var clip = new AnimationClip(animation, skeleton);
        if (frame < 0 || frame >= clip.DynamicFrames.Count)
            throw new ArgumentException($"Frame out of range. Use 0-{clip.DynamicFrames.Count - 1}.");
        var sample = AnimationSampler.Sample(frame, 0, skeleton, clip, freezeFrame: true);
        player.IsEnabled = true;
        player.SetManualFrame(sample);
        skeleton.SetAnimationFrame(sample);
        return new(skeleton, animationPath, packId, frame, clip.DynamicFrames.Count);
    }

    private Reply PreviewVariant(Request r)
    {
        var tab = Tab(r.TabId);
        _ = Kitbash(tab) ?? throw new ArgumentException("Supply a Kitbash tab for its graphics device.");
        var options = PreviewSettings(r);
        if (options.Lod is not int lod || lod < 0)
            throw new ArgumentException("Use a zero-based LOD.");
        if (r.Frame != null && r.AnimationPath == null)
            throw new ArgumentException("A frame needs animationPath.");
        var resolution = new VariantResolution(this, packs);
        var entries = resolution.Resolve(r);
        var models = entries.Where(e => !e.Hidden && e.Asset != null).ToArray();
        if (models.Length == 0)
            throw new InvalidOperationException("No visible models. Check ae_vmd_composition and ae_vmd_issues.");
        if (lod >= models.Max(m => m.LodCount))
            throw new ArgumentException("No model has the requested LOD.");
        if (models.Length > 128 || models.Sum(e => e.Asset!.Model.ModelList.Take(lod == 0 ? 1 : int.MaxValue)
            .SelectMany(l => l).Sum(m => (long)m.Mesh.VertexList.Length)) > 1_000_000)
            throw new InvalidDataException("Preview at most 128 model instances and 1000000 loaded vertices.");

        var warnings = entries.SelectMany(e => e.Warnings).Take(16).ToList();
        var skeleton = models.Where(e => string.IsNullOrWhiteSpace(e.AttachPoint))
            .Select(e => e.Skeleton).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        VariantPose? pose = null;
        if (r.AnimationPath != null || models.Any(e => !string.IsNullOrWhiteSpace(e.AttachPoint)))
        {
            try { pose = ReadPose(r, skeleton); }
            catch (Exception e) when (r.AnimationPath == null && e is not OutOfMemoryException)
            {
                warnings.Add($"Could not read the bind pose for {skeleton}.");
            }
        }
        var services = scopes.GetRequiredService<IServiceProvider>(tab);
        var loader = services.GetRequiredService<Rmv2ModelNodeLoader>();
        var allocated = new List<Rmv2LodNode>();
        var visible = new List<Rmv2MeshNode>();
        var rendered = new List<object>();
        try
        {
            // All mesh nodes and pose data are detached from the user's scene and animation player.
            foreach (var entry in models)
            {
                SkeletonBoneAnimationResolver? bone = null;
                if (!string.IsNullOrWhiteSpace(entry.AttachPoint))
                {
                    var index = pose?.Skeleton.GetBoneIndexByName(entry.AttachPoint) ?? -1;
                    if (index < 0)
                    {
                        warnings.Add($"Omitted entry {entry.EntryId}. Could not bind '{entry.AttachPoint}' on '{skeleton}'.");
                        continue;
                    }
                    bone = new SkeletonBoneAnimationResolver(pose!, index);
                    if (r.AnimationPath == null && bone.GetWorldTransform().Translation.LengthSquared() < 0.0001f)
                        warnings.Add($"'{entry.AttachPoint}' is at the bind-pose origin. Supply animationPath for a posed preview.");
                }
                var animate = r.AnimationPath != null && bone == null && !string.IsNullOrWhiteSpace(entry.Skeleton);
                if (animate && !string.Equals(entry.Skeleton, skeleton, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("A posed preview needs one shared skeleton for all skinned components.");
                var levels = loader.CreateModelNodesFromAsset(entry.Asset!, entry.Geometry!.Path, lod == 0);
                allocated.AddRange(levels);
                var level = levels[Math.Min(lod, levels.Count - 1)];
                var parts = level.GetAllModels(false);
                if (parts.Count != entry.Asset!.PartsByLod[level.LodValue].Count)
                    warnings.Add($"Entry {entry.EntryId} has parts unsupported by the AE viewport.");
                foreach (var part in parts)
                {
                    part.AttachmentPointName = entry.AttachPoint ?? "";
                    part.AttachmentBoneResolver = bone;
                    if (animate)
                        part.AnimationPlayer = pose!.Skeleton.AnimationPlayer;
                    visible.Add(part);
                }
                if (parts.Count > 0)
                    rendered.Add(new { entry.EntryId, entry.Slot, entry.SlotKey, entry.NodePath, entry.SelectedNodeId, entry.AttachPoint,
                        entry.Reference!.Path, entry.Reference.PackId, geometry = entry.Geometry, lod = level.LodValue, meshes = parts.Count });
            }
            if (visible.Count == 0)
                throw new InvalidOperationException("No renderable meshes. Check the selected models and attachment points.");
            var root = entries[0].Definition;
            return RenderPreview(r, services, options, visible.ToArray(), new
            {
                root.PackId, root.Path, root.SourceSha256, skeleton, rendered, warnings,
                issueCount = resolution.Issues.Count, firstIssues = resolution.FirstIssues(),
                pose = pose?.AnimationPath == null ? null : new { pose.AnimationPath, pose.PackId, pose.Frame, pose.FrameCount },
                hiddenModels = entries.Count(e => e.Hidden && e.Asset != null)
            });
        }
        finally
        {
            foreach (var level in allocated)
                level.ForeachNodeRecursive(node => node.OnNodeRemoved());
        }
    }
}
