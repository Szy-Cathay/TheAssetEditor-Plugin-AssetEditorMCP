using System.IO;
using System.Text.Json;
using Shared.Core.Games;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object NewAssetPlan(Request r, string extension, byte[] source, byte[] output, object details)
    {
        var target = Editable(r.TargetPackId);
        var path = Paths.Asset(r.TargetPath);
        if (string.IsNullOrEmpty(extension) || !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
            throw new ArgumentException($"Choose a new {extension} targetPath.");
        if (output.Length > AssetData.MaxSize)
            throw new InvalidDataException("Output exceeds 64 MiB.");
        if (r.StageOnly)
            return new StagedAsset(AssetData.Hash(source), output, details);
        CheckNewAsset(target, path);
        var plan = new
        {
            r.PackId, path = Paths.Asset(r.Path), sourceSha256 = AssetData.Hash(source),
            r.TargetPackId, targetPath = path, bytes = output.Length, sha256 = AssetData.Hash(output),
            writesImmediately = target.ContainerType == PackFileContainerType.SystemFolder, details
        };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new { r.Tool, plan }, Protocol.Json));
        if (r.Confirm && !string.Equals(r.ExpectedSha256, planSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale expectedSha256. Review the plan again.");
        var written = r.Confirm ? Write(new(r.Tool, r.TargetPackId, path), output) : null;
        return new { plan, planSha256, applied = r.Confirm, written };
    }

    private byte[] SourceOfType(Request r, string extension, int max = AssetData.MaxSize)
    {
        if (Path.GetExtension(Paths.Asset(r.Path)) != extension)
            throw new ArgumentException($"Choose a {extension} asset.");
        var file = FileInPack(r);
        if (AssetData.Size(file) > max)
            throw new InvalidDataException($"Use a {extension} file up to {max / 1048576} MiB.");
        return AssetData.Read(file);
    }

    private object SampleAnimation(Request r)
    {
        if (r.Limit is < 1 or > 128 || r.Offset < 0)
            throw new ArgumentException("Use offset >= 0 and limit 1-128.");
        var bytes = SourceOfType(r, ".anim", 16 * 1024 * 1024);
        var layout = AnimationLayout.Parse(bytes);
        var file = layout.File;
        if (r.Part < -1 || r.Part >= layout.Blocks.Length)
            throw new ArgumentException("Animation part out of range.");
        var partIndex = Math.Max(0, r.Part);
        var frameInPart = r.Frame ?? 0;
        if (frameInPart < 0 || frameInPart >= (r.Part < 0 ? layout.FrameCount : layout.Blocks[r.Part].Samples))
            throw new ArgumentException("Frame out of range.");
        var frame = frameInPart + layout.Blocks.Take(partIndex).Sum(b => b.Samples);
        while (frameInPart >= layout.Blocks[partIndex].Samples)
            frameInPart -= layout.Blocks[partIndex++].Samples;
        var part = file.AnimationParts[partIndex];
        var dynamicFrame = part.DynamicFrames.Count == 0 ? null : part.DynamicFrames[frameInPart];
        var header = file.Header;
        var bones = file.Bones.Skip(r.Offset).Take(r.Limit).Select(b =>
        {
            var t = part.TranslationMappings[b.Id];
            var q = part.RotationMappings[b.Id];
            var pos = t.HasValue ? (t.IsStatic ? part.StaticFrame : dynamicFrame)!.Transforms[t.Id] : default;
            var rot = q.HasValue ? (q.IsStatic ? part.StaticFrame : dynamicFrame)!.Quaternion[q.Id] : default;
            return new
            {
                b.Id, b.Name, b.ParentId, translationType = t.MappingType.ToString(), rotationType = q.MappingType.ToString(),
                translation = !t.HasValue ? null : new[] { pos.X, pos.Y, pos.Z },
                rotation = !q.HasValue ? null : new[] { rot.X, rot.Y, rot.Z, rot.W }
            };
        }).ToArray();
        return new
        {
            r.PackId, path = Paths.Asset(r.Path), sourceSha256 = AssetData.Hash(bytes),
            header.Version, header.SkeletonName, header.FrameRate, duration = header.AnimationTotalPlayTimeInSec,
            partCount = layout.Blocks.Length, part = partIndex, partFrames = layout.Blocks.Select(x => x.Samples).ToArray(),
            layout.FrameCount, frame, frameInPart, seconds = frame / header.FrameRate,
            dynamicFrames = part.DynamicFrames.Count, boneCount = file.Bones.Length, r.Offset, bones,
            nextOffset = r.Offset < file.Bones.Length - bones.Length ? r.Offset + bones.Length : (int?)null
        };
    }

    private object TrimAnimation(Request r)
    {
        var bytes = SourceOfType(r, ".anim", 16 * 1024 * 1024);
        var layout = AnimationLayout.Parse(bytes);
        var first = r.Frame ?? throw new ArgumentException("Missing firstFrame.");
        var last = r.LastFrame ?? throw new ArgumentException("Missing lastFrame.");
        var output = layout.Trim(bytes, first, last);
        var header = layout.File.Header;
        return NewAssetPlan(r, ".anim", bytes, output, new
        {
            header.SkeletonName, header.Version, header.FrameRate, firstFrame = first, lastFrame = last,
            frameCount = last - first + 1, duration = (last - first) / header.FrameRate, externalEventsModified = false
        });
    }
}
