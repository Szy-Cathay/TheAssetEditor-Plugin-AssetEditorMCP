using System.Text.Json;
using System.Text.RegularExpressions;
using GameWorld.Core.Rendering.Materials.Capabilities;
using GameWorld.Core.SceneNodes;
using Shared.Core.Events;
using Shared.Core.PackFiles.Utility;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static int LevelOf(Rmv2MeshNode mesh) =>
        Ancestors(mesh).OfType<Rmv2LodNode>().FirstOrDefault()?.LodValue ?? -1;

    private static string? Family(Rmv2MeshNode mesh) => mesh.Material.LoadedFrom?.Path is { Length: > 0 } path
        ? Regex.Replace(PathNormalization.NormalizeFileName(path), @"_weighted[24](?=_alpha_(on|off)\.xml\.material$)", "_weighted")
        : null;

    private Rmv2MeshNode[] MatchLevels(MainEditableNode main, Rmv2MeshNode source)
    {
        var sourceId = Id(source);
        var levels = main.GetLodNodes().OrderBy(l => l.LodValue).ToArray();
        if (levels.Length < 2 || levels.Where((l, i) => l.LodValue != i).Any())
            throw new ArgumentException("Automatic matching requires consecutive levels starting at LOD 0.");
        var family = Family(source);
        var unique = family != null && levels[0].GetAllModels(false).Count(m => Family(m) == family) == 1;
        var matches = new List<Rmv2MeshNode>();
        foreach (var level in levels.Skip(1))
        {
            var meshes = level.GetAllModels(false);
            var candidates = meshes.Where(m => generatedFrom.TryGetValue(m, out var origin) && origin == sourceId).ToList();
            if (candidates.Count == 0 && unique)
                candidates = meshes.Where(m => !generatedFrom.TryGetValue(m, out _) && Family(m) == family).ToList();
            if (candidates.Count != 1)
                throw new ArgumentException($"No unique material match in LOD {level.LodValue}. Inspect the scene and supply explicit targetNodeIds.");
            matches.Add(candidates[0]);
        }
        return matches.ToArray();
    }

    private object SyncMaterial(Request r, MainEditableNode main, Rmv2MeshNode[] nodes, KitbashHistory history)
    {
        var options = r.Sync ?? throw new ArgumentException("Expected sync options.");
        var source = nodes[0];
        if (LevelOf(source) != 0 || source.Material.TryGetCapability<MetalRoughCapability>()?.BuildingBlend != null)
            throw new ArgumentException("Use an editable LOD 0 source without building blend.");
        var targets = options.Automatic ? MatchLevels(main, source) : nodes[1..];
        if (targets.Length is 0 or > 127 || targets.Any(m => LevelOf(m) <= 0 || !m.IsSelectable ||
            !Ancestors(m).Contains(main) || !Ancestors(m).All(n => n.IsEditable)))
            throw new ArgumentException("Expected 1-127 editable lower LOD targets.");
        if (options.Automatic && targets.Sum(m => (long)m.Geometry.VertexCount()) + source.Geometry.VertexCount() > 500_000)
            throw new ArgumentException("Edit at most 500000 vertices in one operation.");
        if (targets.Any(m => m.Material.Type != source.Material.Type ||
            m.Material.TryGetCapability<MetalRoughCapability>()?.BuildingBlend != null))
            throw new ArgumentException("Source and target shaders must be compatible.");

        var available = Slots(source.Material).Where(s => s.UseTexture && !string.IsNullOrWhiteSpace(s.TexturePath))
            .ToDictionary(s => s.Type.ToString(), s => s.TexturePath, StringComparer.OrdinalIgnoreCase);
        var textures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in options.Slots ?? available.Keys.ToArray())
            if (string.IsNullOrEmpty(slot) || !available.TryGetValue(slot, out var path) || !textures.TryAdd(slot, path))
                throw new ArgumentException("Select distinct, enabled texture slots from ae_kitbash_material.");
        var glow = source.Material.TryGetCapability<EmissiveCapability>();
        if (options.IncludeEmissive && glow == null)
            throw new ArgumentException("Source is not an emissive material.");
        var patch = new MaterialPatch(textures,
            options.IncludeAlpha ? source.Material.GetCapability<MaterialBaseCapability>().UseAlpha : null,
            options.IncludeEmissive ? glow!.EmissiveStrength : null,
            options.IncludeEmissive ? Values(glow!.EmissiveTint) : null);

        var items = targets.Select(m =>
        {
            var existing = Slots(m.Material).Where(s => textures.ContainsKey(s.Type.ToString()))
                .ToDictionary(s => s.Type.ToString(), s => s.UseTexture ? s.TexturePath : "", StringComparer.OrdinalIgnoreCase);
            var previous = new MaterialPatch(existing,
                options.IncludeAlpha ? m.Material.GetCapability<MaterialBaseCapability>().UseAlpha : null,
                options.IncludeEmissive ? m.Material.GetCapability<EmissiveCapability>().EmissiveStrength : null,
                options.IncludeEmissive ? Values(m.Material.GetCapability<EmissiveCapability>().EmissiveTint) : null);
            var willChange = patch.UseAlpha != previous.UseAlpha || patch.EmissiveStrength != previous.EmissiveStrength ||
                patch.EmissiveTint != null && !patch.EmissiveTint.SequenceEqual(previous.EmissiveTint!) ||
                textures.Any(t => !existing.TryGetValue(t.Key, out var path) || string.IsNullOrWhiteSpace(path) ||
                    PathNormalization.NormalizeFileName(path) != PathNormalization.NormalizeFileName(t.Value));
            return new
            {
                nodeId = Id(m), lod = LevelOf(m), m.Name, material = m.Material.LoadedFrom?.Path,
                match = !options.Automatic ? "explicit" : generatedFrom.TryGetValue(m, out _) ? "generated" : "material",
                previous, willChange
            };
        }).ToArray();
        var changed = targets.Where((_, i) => items[i].willChange).ToArray();
        var edit = ChangeMaterial(changed, patch);
        var sourceNodeId = Id(source);
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new { r.TabId, sourceNodeId, items, patch }, Protocol.Json));
        if (r.Confirm)
        {
            if (!string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Missing or stale expectedSha256. Review the material sync plan again.");
            if (changed.Length > 0)
                history.Apply(r, edit);
        }
        var applied = r.Confirm && changed.Length > 0;
        return new { r.TabId, sourceNodeId, items, patch, planSha256, changeCount = changed.Length,
            applied, undoId = applied ? edit.UndoId : null };
    }
}
