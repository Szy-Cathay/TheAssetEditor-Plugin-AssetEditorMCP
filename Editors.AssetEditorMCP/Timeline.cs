using System.IO;
using System.Text.Json;
using GameWorld.Core.Components;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.GameFormats.Animation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object AnimationKeys(Request r)
    {
        var options = r.Options!.Value.Deserialize<MotionEdits>(Protocol.Json)!;
        var motion = ReadMotion(r.PackId, r.Path);
        RequireSource(r, AssetData.Hash(motion.Data));
        var frames = motion.Clip.DynamicFrames;
        if (options.Keys is not { Length: > 0 } || options.Keys.Any(k => (uint)k.Frame >= frames.Count ||
            (uint)k.Bone >= motion.Skeleton.BoneCount || k.Rotation == null && k.Translation == null))
            throw new ArgumentException("Supply keys with valid frame, bone and at least one channel.");
        foreach (var track in options.Keys.GroupBy(k => k.Bone))
        {
            int bone = track.Key, lastT = -1, lastQ = -1;
            foreach (var k in track.OrderBy(k => k.Frame))
            {
                var f = frames[k.Frame];
                if (k.Translation != null)
                {
                    if (lastT == k.Frame) throw new ArgumentException("Duplicate translation key.");
                    f.Position[bone] = Vector(k.Translation, default, "translation");
                    if (options.Interpolate && lastT >= 0)
                        for (int i = lastT + 1; i < k.Frame; i++)
                            frames[i].Position[bone] = Vector3.Lerp(frames[lastT].Position[bone], f.Position[bone],
                                (float)(i - lastT) / (k.Frame - lastT));
                    lastT = k.Frame;
                }
                if (k.Rotation is float[] q)
                {
                    if (lastQ == k.Frame || q.Length != 4 || q.Sum(v => (double)v * v) is < 1e-12 or > 1e12 || !q.All(float.IsFinite))
                        throw new ArgumentException("Use unique nonzero quaternion keys [x,y,z,w].");
                    f.Rotation[bone] = Quaternion.Normalize(new Quaternion(q[0], q[1], q[2], q[3]));
                    if (options.Interpolate && lastQ >= 0)
                        for (int i = lastQ + 1; i < k.Frame; i++)
                            frames[i].Rotation[bone] = Quaternion.Slerp(frames[lastQ].Rotation[bone], f.Rotation[bone],
                                (float)(i - lastQ) / (k.Frame - lastQ));
                    lastQ = k.Frame;
                }
            }
        }
        return WriteMotion(r, motion, new { keys = options.Keys.Length, options.Interpolate,
            changedBones = options.Keys.Select(k => k.Bone).Distinct().ToArray() });
    }

    private object Frames(Request r)
    {
        var o = r.Options!.Value.Deserialize<FrameRange>(Protocol.Json)!;
        var src = ReadMotion(r.PackId,r.Path);
        RequireSource(r,AssetData.Hash(src.Data));
        var frames = src.Clip.DynamicFrames;
        var rate = src.File.Header.FrameRate;
        var insertion = r.Query == "insert";
        if (r.Query is not ("remove" or "insert" or "replace") || o.Count <= 0 || o.At < 0 ||
            o.At > frames.Count || !insertion && o.Count > frames.Count - o.At ||
            r.Query == "remove" && (frames.Count - o.Count < 2 || o.From != 0 || o.DonorPath != null) ||
            (o.DonorPath == null) != (o.DonorPackId == null) || !(rate > 0 && float.IsFinite(rate)) ||
            o.Bones != null && (r.Query != "replace" || o.Bones.Length == 0 ||
                o.Bones.Any(i => (uint)i >= src.Skeleton.BoneCount) || o.Bones.Distinct().Count() != o.Bones.Length))
            throw new ArgumentException("Check frame range, donor, action and optional bone indices.");
        var donor = o.DonorPath == null ? src : ReadMotion(o.DonorPackId,o.DonorPath);
        if (r.Query == "remove") frames.RemoveRange(o.At,o.Count);
        else
        {
            var input = donor.Clip.DynamicFrames;
            if (o.From < 0 || o.Count > input.Count - o.From || donor.File.Header.FrameRate != rate ||
                src.Skeleton.SkeletonName != donor.Skeleton.SkeletonName ||
                !src.Skeleton.BoneNames.SequenceEqual(donor.Skeleton.BoneNames) ||
                insertion && (frames.Count + (long)o.Count) * src.Skeleton.BoneCount > Array.MaxLength / 40)
                throw new ArgumentException("Match the skeleton and rate and use an addressable donor range.");
            // Materialize before modifying the destination, including a self-copy with overlapping ranges.
            var copy = input.GetRange(o.From,o.Count).Select(f => f.Clone()).ToArray();
            if (insertion) frames.InsertRange(o.At,copy);
            else for (var i = 0; i < o.Count; i++)
            {
                if (o.Bones == null) frames[o.At+i] = copy[i];
                else foreach (int b in o.Bones)
                {
                    frames[o.At+i].Position[b] = copy[i].Position[b];
                    frames[o.At+i].Rotation[b] = copy[i].Rotation[b];
                    frames[o.At+i].Scale[b] = copy[i].Scale[b];
                }
            }
        }
        if (r.Query != "replace")
            src.Clip.PlayTimeInSec = src.File.Header.AnimationTotalPlayTimeInSec = (frames.Count - 1) / rate;
        return WriteMotion(r, src, new { action = r.Query, range = o, donor = donor.Source });
    }

    private object WriteMotion(Request r, MotionInput motion, object details)
    {
        var frames = motion.Clip.DynamicFrames;
        var h = motion.File.Header;
        var file = motion.Clip.ConvertToFileFormat(motion.Skeleton, h.Version, h.UnknownValue_v8, h.FlagVariables, motion.File);
        file.Header.FrameRate = h.FrameRate;
        file.Header.AnimationTotalPlayTimeInSec = h.AnimationTotalPlayTimeInSec;
        var data = AnimationFile.ConvertToBytes(file);
        var check = AnimationLayout.Parse(data);
        var actual = new GameWorld.Core.Animation.AnimationClip(check.File, motion.Skeleton).DynamicFrames;
        if (actual.Count != frames.Count || check.File.Header.SkeletonName != h.SkeletonName)
            throw new InvalidDataException("Frame count or skeleton changed.");
        for (int i = 0; i < frames.Count; i++)
            for (int b = 0; b < motion.Skeleton.BoneCount; b++)
                if (!(Vector3.DistanceSquared(actual[i].Position[b], frames[i].Position[b]) < 1e-6f) ||
                    !(Math.Min((actual[i].Rotation[b]-frames[i].Rotation[b]).LengthSquared(),
                        (actual[i].Rotation[b]+frames[i].Rotation[b]).LengthSquared()) < 1e-5f))
                    throw new InvalidDataException($"Channel mismatch in serialized frame {i}, bone {b}. {actual[i].Position[b]} vs {frames[i].Position[b]}, {actual[i].Rotation[b]} vs {frames[i].Rotation[b]}");
        return NewAssetPlan(r, ".anim", motion.Data, data, new { motion.Source, check.FrameCount, details });
    }

    private object PlayMotion(Request r)
    {
        var scene = Kitbash(Tab(r.TabId)) ?? throw new ArgumentException("Use a Kitbash tab.");
        var rig = scene.GetNodeByName<MainEditableNode>(SpecialNodes.EditableModel)?.SkeletonNode?.Skeleton;
        var player = rig?.AnimationPlayer ?? throw new InvalidOperationException("This model has no animation player.");
        if (r.Query == "load")
        {
            var motion = ReadMotion(r.PackId, r.Path);
            if (!rig!.BoneNames.SequenceEqual(motion.Skeleton.BoneNames) ||
                !rig.SkeletonName.Equals(motion.Skeleton.SkeletonName, StringComparison.OrdinalIgnoreCase) ||
                (uint)(r.Frame ?? 0) >= motion.Clip.DynamicFrames.Count)
                throw new ArgumentException("Check skeleton compatibility and frame range.");
            player.Pause();
            player.IsEnabled = true;
            player.SetAnimation(motion.Clip, rig);
            player.CurrentFrame = r.Frame ?? 0;
        }
        else if (r.Query == "stop") player.Stop();
        else if (r.Query != "status")
        {
            if (player.AnimationClip == null) throw new ArgumentException("Load an animation first.");
            switch (r.Query)
            {
                case "play": player.Play(); break;
                case "pause": player.Pause(); break;
                case "seek" when r.Frame is int i && (uint)i < player.FrameCount():
                    player.IsEnabled = true;
                    player.Pause();
                    player.CurrentFrame = i;
                    break;
                default: throw new ArgumentException("Expected play, pause, seek with valid frame, load, stop or status.");
            }
        }
        if (r.Query != "status")
        {
            if (r.Options!.Value.TryGetProperty("loop", out var loop) && loop.ValueKind != JsonValueKind.Null)
                player.LoopAnimation = loop.GetBoolean();
            player.Refresh();
            if (player.TakePlaybackError() is Exception error) throw new InvalidOperationException(error.Message);
        }
        return new { r.TabId, rig!.SkeletonName, player.IsEnabled, player.IsPlaying, player.LoopAnimation,
            frame = player.CurrentFrame, frames = player.FrameCount(), fps = player.GetFps() };
    }

    private static void WriteExchange(string location, byte[] data, string sha256)
    {
        Paths.Local(location);
        using var stream = new FileStream(location, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        stream.Write(data);
        stream.Flush(true);
        stream.Position = 0;
        if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)) != sha256)
            throw new IOException("Exchange output readback mismatch.");
    }

    private object AnimationExportBatch(Request r)
    {
        var files = r.Options!.Value.Deserialize<AnimationExport[]>(Protocol.Json)!;
        if (files.Length == 0 || files.DistinctBy(x => x.FileName, StringComparer.OrdinalIgnoreCase).Count() != files.Length)
            throw new ArgumentException("Use distinct new file names.");
        var plan = files.Select(f =>
        {
            var location = Paths.Exchange(exchange, f.FileName, true);
            if (!location.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Use .anim filenames.");
            var bytes = SourceOfType(new("info", f.PackId, f.Path), ".anim");
            var frames = AnimationLayout.Parse(bytes).FrameCount;
            return new { f.PackId, f.Path, f.FileName, length = bytes.Length, frames, sha256 = AssetData.Hash(bytes) };
        }).ToArray();
        var planSha256 = GltfPlan(r, plan, exchange!);
        if (r.Confirm)
            foreach (var item in plan)
            {
                var data = SourceOfType(new("info", item.PackId, item.Path), ".anim");
                if (AssetData.Hash(data) != item.sha256) throw new IOException("Animation source changed.");
                WriteExchange(Paths.Exchange(exchange, item.FileName, true), data, item.sha256);
            }
        return new { plan, planSha256, applied = r.Confirm };
    }
}
