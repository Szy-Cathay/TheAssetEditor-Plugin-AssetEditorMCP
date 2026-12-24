using System.IO;
using System.Text.Json;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object SaveVariantComposition(Request r)
    {
        var target = Editable(r.TargetPackId);
        var targetPath = VmdPath(r.TargetPath);
        var stem = Path.GetFileNameWithoutExtension(targetPath);
        if (string.IsNullOrWhiteSpace(stem))
            throw new ArgumentException("Choose a named .variantmeshdefinition file.");
        CheckNewVariantPath(target, targetPath);

        var resolution = new VariantResolution(this, packs);
        var entries = resolution.Resolve(r);
        if (!entries.Any(e => e.Asset != null) || entries.Any(e => e.Status == "unresolved"))
            throw new InvalidDataException("Cannot save an empty composition or an unresolved slot. Check ae_vmd_issues.");

        // Preserve both model= references and VARIANT_MESH_REFERENCE nodes. An occurrence
        // needs its own file even if another branch uses the very same source document.
        var roots = entries.Where(e => e.Slot == null).ToArray();
        var budget = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 3;
        if (roots.Sum(e => resolution.Source(e.Scope).LongLength) > budget)
            throw new InvalidDataException("VMD composition exceeds available memory.");
        var folder = Path.Combine(Path.GetDirectoryName(targetPath) ?? "", stem + "_parts");
        var destinations = new Dictionary<VariantScope, string> { [roots[0].Scope] = targetPath };
        var links = new Dictionary<VariantScope, Dictionary<int, string>>();
        for (var i = 1; i < roots.Length; i++)
        {
            var child = roots[i];
            var parent = entries[child.ParentEntryId - 1].Scope;
            var relative = VmdPath(Path.Combine(folder, $"part_{i:D3}.variantmeshdefinition"));
            CheckNewVariantPath(target, relative);
            destinations.Add(child.Scope, relative);
            if (!links.TryGetValue(parent, out var rewrites))
                links[parent] = rewrites = [];
            rewrites.Add(child.Scope.Route[^1], relative);
        }
        var outputs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var slots = entries.Where(e => e.Slot != null).ToLookup(e => e.Scope);
        long bytes = 0;
        foreach (var root in roots)
        {
            var source = resolution.Source(root.Scope);
            var document = VariantDocument.Parse(source);
            var nodes = VariantDocument.Nodes(document);
            foreach (var slot in slots[root.Scope])
                foreach (var id in slot.CandidateNodeIds!)
                    if (id != slot.SelectedNodeId)
                        nodes[id - 1].Remove();
            if (links.TryGetValue(root.Scope, out var rewrites))
                foreach (var (id, path) in rewrites)
                {
                    var node = nodes[id - 1];
                    var attribute = node.Name == "VARIANT_MESH_REFERENCE" ? "definition" : "model";
                    node.SetAttributeValue(attribute, path);
                }
            var data = VariantDocument.Encode(document, source);
            bytes += data.Length;
            if (bytes > budget)
                throw new InvalidDataException("Combined VMD outputs exceed available memory.");
            outputs.Add(destinations[root.Scope], data);
        }

        if (resolution.ReferencesOutput(outputs))
            throw new IOException("An output would fill a missing source reference. Choose another target path.");
        var files = roots.Select(root =>
        {
            var path = destinations[root.Scope];
            var data = outputs[path];
            return new { path, bytes = data.Length, sha256 = AssetData.Hash(data), source = root.Definition, route = root.Scope.Route };
        }).ToArray();
        var check = ModelCheck(target, targetPath, outputs);
        var canWrite = !check.Items.Any(i => i.Status is "missing" or "invalid" or "shadowed" or "ignored");
        var selections = entries.Where(e => e.SelectedNodeId != null).Select(e => new { e.SlotKey, e.SelectedNodeId, e.Status }).ToArray();
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            r.Tool, r.TargetPackId, files, selections, check.Items
        }, Protocol.Json));
        if (r.Confirm)
        {
            if (!planSha256.Equals(r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Missing or stale expectedSha256. Review the composition plan again.");
            if (!canWrite)
                throw new InvalidOperationException("Fix blocked dependencies in the composition plan before saving.");
            // Dependency scans can be slow. Check the folder again immediately before handing files to AE.
            if (target.ContainerType == PackFileContainerType.SystemFolder)
                foreach (var file in files)
                    Paths.CheckProject(target, file.path, null);
            // Every descendant follows its parent in traversal order. Publish children first
            // so a folder I/O failure cannot expose a new root that points to unwritten files.
            try
            {
                packs.AddFilesToPack(target, files.Reverse().Select(f => new NewPackFileEntry(Path.GetDirectoryName(f.path) ?? "",
                    PackFile.CreateFromBytes(Path.GetFileName(f.path), outputs[f.path]))).ToList());
                foreach (var file in files)
                    if (target.FindFile(file.path) is not { } written || !AssetData.Read(written).AsSpan().SequenceEqual(outputs[file.path]))
                        throw new IOException($"Readback failed: {file.path}.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new IOException($"Composition export incomplete. Inspect planned paths for partial output. {ex.Message}", ex);
            }
        }
        var immediate = target.ContainerType == PackFileContainerType.SystemFolder;
        return new
        {
            r.PackId, roots[0].Definition.Path, roots[0].Definition.SourceSha256, r.TargetPackId, targetPath, files, bytes,
            selectedSlots = selections.Length, fallbacks = selections.Count(e => e.Status == "fallback"),
            sourceIssueCount = resolution.Issues.Count, dependencies = check.Summary(), canWrite, planSha256,
            written = r.Confirm, savedToFolder = immediate && r.Confirm, needsPackSave = !immediate && r.Confirm
        };
    }
}
