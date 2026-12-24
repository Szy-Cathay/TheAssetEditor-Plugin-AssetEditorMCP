using System.IO;
using System.Text.Json;
using Shared.GameFormats.Bmd;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record StagedAsset(string SourceSha256, byte[] Data, object Details);
    private sealed record NoArguments();
    private sealed record PlacementArgs(string Kind, int Index, float[] Position);
    private sealed record CompositeArgs(float? Duration = null, float[]? FocusPoint = null);
    private sealed record LinkArgs(int Index, string ScenePath);
    private sealed record TrimArgs(int FirstFrame, int LastFrame);
    private sealed record EffectArgs(string Id, string Property, float Value, string Section = "emitters", int Tier = 0,
        string Field = "value", bool Linked = false);
    private sealed record ClipArgs(int StartFrame = 0, int? EndFrame = null, float GainDb = 0);
    private sealed record MediaArgs(uint Id);
    private sealed record EventArgs(uint Id, uint[] ActionIds);
    private sealed record BcArgs(string TextureType, bool ConvertSpecialTexture);
    private sealed record DataArgs(DataChange[] Changes);
    private sealed record MetaArgs(MetaChange[] Changes);
    private static readonly JsonSerializerOptions StepJson = new(Protocol.Json)
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };

    private object RunWorkflow(Request r)
    {
        var target = Editable(r.TargetPackId);
        if (r.Steps is not { Length: > 0 } steps || steps.Any(s => s == null))
            throw new ArgumentException("Supply one or more workflow steps.");
        var destinations = new Dictionary<string, WorkflowStep>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
            if (!destinations.TryAdd(Paths.Asset(step.TargetPath), step))
                throw new ArgumentException("Use each workflow destination only once.");

        var selected = new Dictionary<string, CopySource>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var reports = new List<object>();
        long total = 0;
        foreach (var (destination, step) in destinations)
        {
            try
            {
                var input = new Request("stage", step.PackId, Paths.Asset(step.Path), TargetPackId: r.TargetPackId,
                    TargetPath: destination, SourceSha256: step.SourceSha256) { StageOnly = true };
                var source = FileInPack(input);
                var asset = StageStep(input, step, destinations);
                RequireSource(input, asset.SourceSha256);
                if (asset.Data.Length > AssetData.MaxSize || (total += asset.Data.Length) > GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 3)
                    throw new InvalidDataException("Staged data exceeds available memory. Split this operation.");
                var hash = AssetData.Hash(asset.Data);
                selected.Add(destination, new(step.PackId, input.Path!, hash, asset.Data));
                references.Add(destination, 1);
                reports.Add(new { step.Tool, input.PackId, input.Path, asset.SourceSha256, targetPath = destination,
                    sha256 = hash, asset.Details });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                throw new InvalidDataException($"Step {reports.Count + 1} ({step.Tool}): {ex.Message}", ex);
            }
        }
        // The ordered list of normalized actions, parameters and digests binds the approval.
        return ApplySelection(r, target, selected, references, new { r.Tool, reports }, steps.Length, total, steps: reports);
    }

    private StagedAsset StageStep(Request input, WorkflowStep step, Dictionary<string, WorkflowStep> destinations)
    {
        T Options<T>() where T : class
        {
            var json = step.Options?.GetRawText() ?? "{}";
            return JsonSerializer.Deserialize<T>(json, StepJson) ?? throw new ArgumentException("Expected a step options object.");
        }

        // No user-selected dispatch. Only operations returning a staged byte buffer can run.
        switch (step.Tool)
        {
            case "ae_copy_asset":
                Options<NoArguments>();
                var data = AssetData.Read(FileInPack(input));
                return new(AssetData.Hash(data), data, new { byteExact = true });
            case "ae_texture_compress":
                var bc = Options<BcArgs>();
                return (StagedAsset)TextureBc(input with { Tool = "textureBc", Query = bc.TextureType, Rebuild = bc.ConvertSpecialTexture });
            case "ae_animation_keyframes":
                return (StagedAsset)AnimationKeys(input with { Tool = "animationKeys", Options = JsonSerializer.SerializeToElement(Options<MotionEdits>(), Protocol.Json) });
            case "ae_meta_edit":
                return (StagedAsset)ReadMeta(input with { Tool = "metaEdit", Options = JsonSerializer.SerializeToElement(Options<MetaArgs>().Changes, Protocol.Json) });
            case "ae_data_edit":
                return (StagedAsset)StructuredData(input with { Tool = "dataEdit", Options = JsonSerializer.SerializeToElement(Options<DataArgs>().Changes, Protocol.Json) });
            case "ae_soundbank_event":
                var ev = Options<EventArgs>();
                return (StagedAsset)BankEvent(input with { Tool = "bankEvent", Audio = new(Id: ev.Id),
                    Options = JsonSerializer.SerializeToElement(ev.ActionIds, Protocol.Json) });
            case "ae_soundbank_extract_raw":
                return (StagedAsset)SoundBank(input with { Tool = "bankRaw", Audio = new(Id: Options<MediaArgs>().Id) });
            case "ae_texture_convert":
                Options<NoArguments>();
                return (StagedAsset)ConvertTexture(input with { Tool = "textureConvert" });
            case "ae_animation_trim":
                var cut = Options<TrimArgs>();
                return (StagedAsset)TrimAnimation(input with { Tool = "animTrim", Frame = cut.FirstFrame, LastFrame = cut.LastFrame });
            case "ae_csc_edit":
                var scene = Options<CompositeArgs>();
                return (StagedAsset)CompositeScene(input with { Tool = "cscEdit", Translation = scene.FocusPoint, Duration = scene.Duration });
            case "ae_bmd_move":
                var placement = Options<PlacementArgs>();
                return (StagedAsset)BmdScene(input with { Tool = "bmdMove", Offset = placement.Index, Query = placement.Kind, Translation = placement.Position });
            case "ae_vfx_edit":
                var effect = Options<EffectArgs>();
                return (StagedAsset)Vfx(input with { Tool = "vfxEdit", Vfx = new(effect.Section, effect.Tier, effect.Id,
                    effect.Property, effect.Field, effect.Value, effect.Linked) });
            case "ae_soundbank_extract":
                return (StagedAsset)SoundBank(input with { Tool = "bankExtract", Audio = new(Id: Options<MediaArgs>().Id) });
            case "ae_audio_convert":
                var clip = Options<ClipArgs>();
                return (StagedAsset)AudioAsset(input with { Tool = "audioConvert", Audio = new(clip.StartFrame, clip.EndFrame, clip.GainDb) });
            case "link_csc":
                var link = Options<LinkArgs>();
                var relative = Paths.Asset(link.ScenePath);
                if (!destinations.TryGetValue(relative, out var other) || other.Tool != "ae_csc_edit")
                    throw new ArgumentException("scenePath must be the destination of an ae_csc_edit step in this workflow.");
                return LinkComposite(input, link.Index, relative);
            default:
                throw new ArgumentException("Unsupported workflow step. Only the tools listed in ae_workflow_run are allowed.");
        }
    }

    private StagedAsset LinkComposite(Request input, int index, string relative)
    {
        var bytes = SourceOfType(input, ".bmd");
        var hash = AssetData.Hash(bytes);
        RequireSource(input, hash);
        if (Path.GetExtension(input.TargetPath) != ".bmd" || bytes.Length < 10 ||
            !bytes.AsSpan().StartsWith("FASTBIN0"u8) || BitConverter.ToUInt16(bytes, 8) is < 11 or > 27)
            throw new InvalidDataException("link_csc requires a supported BMD prefab and a new .bmd path.");
        var file = BmdParser.Parse(bytes);
        if (index < 0 || index >= file.CscInfos.Count || !BmdWriter.Write(file).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Check the CSC index and BMD roundtrip support.");
        var before = file.CscInfos[index].SceneFile;
        var after = before.Contains('/') ? relative.Replace('\\', '/') : relative;
        if (before == after)
            throw new ArgumentException("The BMD already points to this scene.");
        file.CscInfos[index].SceneFile = after;
        var output = BmdWriter.Write(file);
        var copy = BmdParser.Parse(output);
        if (copy.CscInfos[index].SceneFile != after)
            throw new InvalidDataException("Could not persist the new scene path.");
        copy.CscInfos[index].SceneFile = before;
        if (!BmdWriter.Write(copy).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Unexpected BMD changes outside the selected link.");
        return new(hash, output, new { index, before = SceneLabel(before), after });
    }
}
