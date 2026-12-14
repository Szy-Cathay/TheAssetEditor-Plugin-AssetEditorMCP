using System.Collections;
using System.IO;
using System.Reflection;
using Microsoft.Xna.Framework;
using Shared.GameFormats.Bmd;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private const string CscPlugin = "csc-editor";

    private static void CheckPage(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 100)
            throw new ArgumentException("Use offset >= 0 and limit 1-100.");
    }

    private static void RequireSource(Request r, string hash)
    {
        if (!string.Equals(r.SourceSha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale sourceSha256. Inspect the source again.");
    }

    private static string? SceneLabel(string? value) => value is { Length: > 512 } ? value[..511] + "…" : value;

    private sealed record Placement(string Kind, int Index, string? Reference, Vector3? Position, Action<Vector3>? Set);
    private static IEnumerable<Placement> Placements(BmdFile file)
    {
        static Matrix At(Matrix matrix, Vector3 value)
        {
            matrix.Translation = value;
            return matrix;
        }

        return file.PropInfos.Select((e, i) => new Placement("prop", i, e.Rmv2Path,
                e.Transform.Translation, v => e.Transform = At(e.Transform, v)))
            .Concat(file.BmdInfos.Select((e, i) => new Placement("prefab", i, e.BmdString,
                e.Transform.Translation, v => e.Transform = At(e.Transform, v))))
            .Concat(file.VfxInfos.Select((e, i) => new Placement("vfx", i, e.VfxString,
                e.Transform.Translation, v => e.Transform = At(e.Transform, v))))
            .Concat(file.CscInfos.Select((e, i) => new Placement("csc", i, e.SceneFile,
                e.Transform.Translation, v => e.Transform = At(e.Transform, v))))
            .Concat(file.PointLights.Select((e, i) => new Placement("pointLight", i, null,
                e.Position.ToVector3(), v => e.Position = new(v))))
            .Concat(file.SpotLights.Select((e, i) => new Placement("spotLight", i, null,
                e.Position.ToVector3(), v => e.Position = new(v))))
            .Concat(file.Sounds.Select((e, i) => new Placement("sound", i, e.SoundString,
                e.CoordList.Length == 1 ? e.CoordList[0].ToVector3() : null, null)));
    }

    private object BmdScene(Request r)
    {
        CheckPage(r);
        var path = Paths.Asset(r.Path);
        if (!BmdFileNames.IsBmd(path) || r.Query is not (null or "prop" or "prefab" or "vfx" or "csc" or "pointLight" or "spotLight" or "sound"))
            throw new ArgumentException("Specify an AE BMD filename and a supported kind.");
        var ext = Path.GetExtension(path);
        var bytes = SourceOfType(r, ext, 4 * 1024 * 1024);
        if (bytes.Length < 10 || !bytes.AsSpan().StartsWith("FASTBIN0"u8) || BitConverter.ToUInt16(bytes, 8) is < 11 or > 27)
            throw new InvalidDataException("Expected a FASTBIN0 scene, versions 11 through 27.");
        var sourceSha256 = AssetData.Hash(bytes);
        var file = BmdParser.Parse(bytes);
        var version = file.Header.FastBinVersion;
        if (r.Tool == "bmdInfo")
        {
            var all = Placements(file).ToList();
            var matches = all.Where(p => r.Query == null || p.Kind == r.Query).ToList();
            var items = matches.Skip(r.Offset).Take(r.Limit).Select(p => new
            {
                p.Kind, p.Index, reference = SceneLabel(p.Reference), movable = p.Set != null,
                position = p.Position is Vector3 v ? Values(v) : null
            }).ToList();
            return new
            {
                r.PackId, path, sourceSha256, version, counts = all.CountBy(p => p.Kind).ToDictionary(),
                total = matches.Count, items, nextOffset = r.Offset < matches.Count - items.Count ? r.Offset + items.Count : (int?)null
            };
        }

        RequireSource(r, sourceSha256);
        if (!BmdFileNames.IsBmd(Paths.Asset(r.TargetPath)) || r.Query == null || r.Translation == null)
            throw new ArgumentException("Specify kind, index, absolute position and a new BMD filename.");
        Placement Select(BmdFile f) => Placements(f).FirstOrDefault(p => p.Kind == r.Query && p.Index == r.Offset)
            ?? throw new ArgumentException("Unknown BMD object. Check kind and index.");
        var selected = Select(file);
        var after = Vector(r.Translation, default, "position");
        if (selected.Set == null || selected.Position is not Vector3 before || before == after || !Values(before).All(float.IsFinite))
            throw new ArgumentException("Use a movable object and a different finite position.");
        if (!BmdWriter.Write(file).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("AE cannot reproduce this BMD exactly.");
        selected.Set(after);
        var output = BmdWriter.Write(file);
        var restored = BmdParser.Parse(output);
        var moved = Select(restored);
        if (moved.Position != after || moved.Set == null)
            throw new InvalidDataException("Object did not retain the position.");
        moved.Set(before);
        if (!BmdWriter.Write(restored).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Unexpected change outside the chosen position.");
        return NewAssetPlan(r, ext, bytes, output, new { version, selected.Kind, selected.Index,
            reference = SceneLabel(selected.Reference), before = Values(before), after = Values(after) });
    }

    private object CompositeScene(Request r)
    {
        CheckPage(r);
        var bytes = SourceOfType(r, ".csc", 4 * 1024 * 1024);
        var layout = CscLayout.Check(bytes);
        var assembly = BuiltinAssembly(CscPlugin) ?? throw new InvalidOperationException("Enable AE's built-in CSC editor and restart.");
        const string ns = "Editors.CscEditor.Data.";
        var type = assembly.GetType(ns + "CscScene", true)!;
        object Load(byte[] data) => type.GetMethod("Load")!.Invoke(null, [data])!;
        static object? Get(object item, string key) => item.GetType().GetProperty(key)!.GetValue(item);
        static float Duration(object doc) => (float)Get(doc, "Duration")!;
        static Vector3 Focus(object doc) => (Vector3)Get(doc, "FocusPoint")!;
        try
        {
            var scene = Load(bytes);
            var sourceSha256 = AssetData.Hash(bytes);
            var version = Get(scene, "RootVersion");
            var oldDuration = Duration(scene);
            var oldFocus = Focus(scene);
            if (r.Tool == "cscInfo")
            {
                var elements = ((IEnumerable)type.GetMethod("AllElementsIncludingNested")!.Invoke(scene, null)!).Cast<object>().ToList();
                var items = elements.Skip(r.Offset).Take(r.Limit).Select(e => new
                {
                    id = Get(e, "Id"), kind = Get(e, "Kind")?.ToString(), nested = Get(e, "IsNested"),
                    parentId = Get(e, "Parent") is { } parent ? Get(parent, "Id") : null,
                    assetPath = SceneLabel(Get(e, "AssetPath") as string),
                    begin = Get(e, "Begin"), end = Get(e, "End"), timingMode = SceneLabel(Get(e, "TimingMode") as string)
                }).ToList();
                return new
                {
                    r.PackId, path = Paths.Asset(r.Path), sourceSha256, version, duration = oldDuration,
                    focusPoint = Values(oldFocus), total = elements.Count, items,
                    nextOffset = r.Offset < elements.Count - items.Count ? r.Offset + items.Count : (int?)null
                };
            }
            RequireSource(r, sourceSha256);
            var duration = r.Duration ?? oldDuration;
            var focus = Vector(r.Translation, oldFocus, "focusPoint");
            if (!float.IsFinite(duration) || duration <= 0 || (duration == oldDuration && focus == oldFocus))
                throw new ArgumentException("Change the focus point or set a different positive duration.");
            var output = layout.Patch(bytes, oldDuration, oldFocus, duration, focus);
            var restored = Load(output);
            if (Duration(restored) != duration || Focus(restored) != focus)
                throw new InvalidDataException("Modified header was not preserved.");
            return NewAssetPlan(r, ".csc", bytes, output, new { version,
                before = new { duration = oldDuration, focusPoint = Values(oldFocus) },
                after = new { duration, focusPoint = Values(focus) }, retimedTracks = false });
        }
        catch (TargetInvocationException ex) { throw new InvalidDataException($"AE CSC editor: {ex.GetBaseException().Message}"); }
    }
}
