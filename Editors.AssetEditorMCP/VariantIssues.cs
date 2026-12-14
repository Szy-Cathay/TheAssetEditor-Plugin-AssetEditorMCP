using System.IO;
using Shared.Core.PackFiles.Utility;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Retain the entry object, not its transient entryId. Failed candidates are rolled back
    // and a successful fallback may reuse the same number for a different nested file.
    private sealed record VariantIssue(VariantEntry Entry, int SourceNodeId, string? Model, ModelDependencyCheck.Item Problem)
    {
        public bool Selected { get; set; }

        public object Describe(object? sameName)
        {
            var trace = new List<string>(Entry.Scope.Files);
            if (Model != null)
            {
                trace.Add(Model);
                if (Problem.From is { } from && !string.Equals(from, trace[^1], StringComparison.OrdinalIgnoreCase))
                    trace.Add(from);
            }
            if (Model == null || !string.Equals(Problem.Path, trace[^1], StringComparison.OrdinalIgnoreCase))
                trace.Add(Problem.Path);
            return new
            {
                Entry.Definition, Entry.Slot, Entry.SlotKey, Entry.NodePath, SourceNodeId, Selected, Entry.Hidden,
                Problem.Kind, Problem.Status, Problem.Path, from = Problem.From ?? Entry.Definition.Path,
                Problem.Lod, Problem.Part, textureSlot = Problem.Slot, trace,
                detail = Problem.Detail is { Length: > 384 } message ? message[..384] : Problem.Detail,
                sameName
            };
        }
    }

    private object DescribeVariantIssues(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 50 || r.FindMatches && r.Limit > 10)
            throw new ArgumentException("Use offset >= 0 and limit 1-50, or 1-10 with findMatches.");
        var resolution = new VariantResolution(this, packs);
        var root = resolution.Resolve(r)[0].Definition;
        var issues = resolution.Issues;
        var lookups = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var page = issues.Skip(r.Offset).Take(r.Limit).Select(i =>
        {
            object? matches = null;
            if (r.FindMatches && i.Problem.Status == "missing")
            {
                var name = Path.GetFileName(i.Problem.Path);
                if (!lookups.TryGetValue(name, out matches))
                    lookups[name] = matches = FindVariantMatches(name);
            }
            return i.Describe(matches);
        }).ToArray();
        return new
        {
            root.PackId, root.Path, root.SourceSha256, total = issues.Count,
            missing = issues.Count(i => i.Problem.Status == "missing"), selected = issues.Count(i => i.Selected),
            items = page, nextOffset = r.Offset + page.Length < issues.Count ? r.Offset + page.Length : (int?)null
        };
    }

    private object FindVariantMatches(string name)
    {
        var matches = new List<VariantOrigin>();
        if (Path.GetFileNameWithoutExtension(name).Count(char.IsLetterOrDigit) < 3)
            return new { items = matches, skipped = "Filename stem is too short for a library search." };
        var containers = packs.GetActiveGamePackFileContainers();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Traverse providers in AE priority order and return only the effective copy of each path.
        foreach (var pack in containers.AsEnumerable().Reverse())
        {
            foreach (var (path, file) in pack.SearchFiles(name, null))
            {
                if (!string.Equals(file.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                var normalized = PathNormalization.NormalizeFileName(path);
                if (!seen.Add(normalized))
                    continue;
                if (matches.Count == 5)
                    return new { items = matches, truncated = true };
                matches.Add(new(normalized, Id(pack), pack.Name, pack.IsCaPackFile));
            }
        }
        return new { items = matches, truncated = false };
    }
}
