using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using GameWorld.Core.Services;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record VariantOrigin(string Path, string PackId, string PackName, bool Game, string? SourceSha256 = null);

    // A cached XML document may occur in several branches. Bind each occurrence to the
    // source hashes, active packs and reference node numbers along that particular route.
    private sealed class VariantScope(VariantOrigin origin, VariantScope? parent = null, int? viaNodeId = null)
    {
        public VariantOrigin Origin { get; } = origin;
        public int[] Route { get; } = viaNodeId is int id ? [.. parent!.Route, id] : [];
        public string[] Files { get; } = [.. parent?.Files ?? [], origin.Path];
        private string Key { get; } = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(
            new { parent = parent?.Key, viaNodeId, origin.Path, origin.PackId, origin.SourceSha256 }));
        public string SlotKey(int id) => AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new { Key, id }));
    }

    private sealed class VariantEntry(int entryId, int parentEntryId, VariantScope scope, int nodeId,
        string? slot, string? attachPoint, bool hidden, int depth)
    {
        public int EntryId { get; } = entryId;
        public int ParentEntryId { get; } = parentEntryId;
        internal VariantScope Scope { get; } = scope;
        public VariantOrigin Definition => Scope.Origin;
        public string? SlotKey { get; } = slot == null ? null : scope.SlotKey(nodeId);
        public int[] NodePath { get; } = [.. scope.Route, nodeId];
        public int NodeId { get; } = nodeId;
        public string? Slot { get; } = slot;
        public string? AttachPoint { get; } = attachPoint;
        public bool Hidden { get; } = hidden;
        public string Status { get; set; } = "root";
        public int[]? CandidateNodeIds { get; set; }
        public int? SelectedNodeId { get; set; }
        public VariantOrigin? Reference { get; set; }
        public VariantOrigin? Geometry { get; set; }
        public List<string> Warnings { get; } = [];
        public int? LodCount => Asset?.PartsByLod.Count;
        public string? Skeleton => Asset?.Model.Header.SkeletonName;
        internal ResolvedModelAsset? Asset { get; set; }
        internal int Depth { get; } = depth;

        public void Warn(string message)
        {
            if (Warnings.Count < 8)
                Warnings.Add(message.Length > 320 ? message[..320] : message);
        }
    }

    private object DescribeVariant(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 100)
            throw new ArgumentException("Use offset >= 0 and limit 1-100.");
        var resolution = new VariantResolution(this, packs);
        var entries = resolution.Resolve(r);
        var root = entries[0].Definition;
        var page = entries.Skip(r.Offset).Take(r.Limit).ToArray();
        return new
        {
            r.PackId, root.Path, root.SourceSha256, total = entries.Count,
            issueCount = resolution.Issues.Count, firstIssues = resolution.FirstIssues(),
            summary = new
            {
                slots = entries.Count(e => e.Slot != null), models = entries.Count(e => e.Asset != null),
                visibleModels = entries.Count(e => e.Asset != null && !e.Hidden),
                empty = entries.Count(e => e.Status == "empty"), unresolved = entries.Count(e => e.Status == "unresolved"),
                fallbacks = entries.Count(e => e.Status == "fallback"), withWarnings = entries.Count(e => e.Warnings.Count != 0)
            },
            items = page, nextOffset = r.Offset + page.Length < entries.Count ? r.Offset + page.Length : (int?)null
        };
    }

    // Follow VariantMeshCompositionResolver's inline-first order while retaining XML node numbers,
    // including when multiple candidates point to the same file. Choices live only for this request.
    private sealed class VariantResolution(EditorTools editor, IPackFileService service)
    {
        private sealed record Definition(VariantOrigin Origin, XElement[] Elements, Dictionary<XElement, int> Ids);
        private readonly Dictionary<string, Definition> definitions = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, byte[]>? sources;
        internal byte[] Source(VariantScope scope) => sources![scope.Origin.Path];

        internal bool ReferencesOutput(IReadOnlyDictionary<string, byte[]> outputs)
        {
            // Even an unchosen candidate could become the default if an export filled its missing path.
            foreach (var doc in definitions.Values)
                foreach (var element in doc.Elements)
                    foreach (var attribute in element.Attributes())
                        if ((attribute.Name == "model" || attribute.Name == "definition" || attribute.Name == "imposter_model") &&
                            outputs.ContainsKey(attribute.Value.Replace("//", "/").Replace('/', '\\').Trim().TrimStart('\\')))
                            return true;
            return false;
        }

        private readonly Dictionary<string, ModelResult> assets = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> active = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> choices = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> encountered = new(StringComparer.OrdinalIgnoreCase);
        private bool diagnosing;
        internal List<VariantIssue> Issues { get; } = [];
        internal object[] FirstIssues() => Issues.Take(3).Select(i => i.Describe(null)).ToArray();
        private readonly List<VariantEntry> entries = [];
        private readonly ModelAssetResolver resolver = new(service);
        private readonly List<IPackFileContainer> containers = service.GetActiveGamePackFileContainers();
        private int visits;
        private long bytes;

        internal List<VariantEntry> Resolve(Request r)
        {
            if (r.Tool == "vmdSaveComposition")
                sources = new(StringComparer.OrdinalIgnoreCase);
            var path = VmdPath(r.Path);
            var root = ReadDefinition(editor.FileInPack(r), path, editor.Pack(r.PackId));
            var scope = new VariantScope(root.Origin);
            diagnosing = r.Tool == "vmdIssues";
            if ((sources != null || r.SourceSha256 != null || r.CandidateNodeIds is { Length: > 0 }) &&
                !string.Equals(r.SourceSha256, root.Origin.SourceSha256, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Missing or stale sourceSha256. Read ae_vmd_tree again.");
            if ((r.CandidateNodeIds?.Length ?? 0) + (r.Choices?.Length ?? 0) > 128)
                throw new ArgumentException("Choose up to 128 candidates.");
            foreach (var choice in r.Choices ?? [])
                if (choice?.SlotKey is not { Length: 64 } key || choice.CandidateNodeId <= 0 ||
                    !choices.TryAdd(key, choice.CandidateNodeId))
                    throw new ArgumentException("Use one slotKey and positive candidateNodeId per choice from ae_vmd_composition.");
            foreach (var id in r.CandidateNodeIds ?? [])
            {
                var node = id >= 1 && id <= root.Elements.Length ? root.Elements[id - 1] : null;
                if (node?.Parent?.Name != "SLOT" || !choices.TryAdd(scope.SlotKey(root.Ids[node.Parent]), id))
                    throw new ArgumentException("Choose one child mesh or reference per slot from this VMD.");
            }
            Expand(root, scope, null);
            var applied = diagnosing ? encountered : entries.Where(e => e.Status == "explicit")
                .Select(e => e.SlotKey!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (choices.Keys.Any(k => !applied.Contains(k)))
                throw new ArgumentException("Stale or unreachable slotKey. Refresh ae_vmd_composition and include the parent choices.");
            var retained = entries.ToHashSet();
            foreach (var issue in Issues)
                issue.Selected = retained.Contains(issue.Entry) &&
                    (issue.Entry.SlotKey == null || issue.Entry.SelectedNodeId == issue.SourceNodeId);
            return entries;
        }

        private void Consume(long count)
        {
            bytes += count;
            if (bytes > 128 * 1024 * 1024 || ++visits > 4096)
                throw new IOException("VMD composition exceeds the read or traversal budget.");
        }

        private VariantOrigin Origin(PackFile file, string path, string? hash = null, IPackFileContainer? owner = null)
        {
            // As in PackFileService.FindFile, the last active provider wins. Avoid reverse scans
            // of the entire game database by file offset when the referenced path is known.
            owner ??= containers.LastOrDefault(c => c.ContainsFile(path)) ?? throw new InvalidDataException("Asset no longer loaded.");
            if (owner.ContainerType == PackFileContainerType.SystemFolder)
                Paths.CheckProject(owner, path, file);
            return new(path, editor.Id(owner), owner.Name, owner.IsCaPackFile, hash);
        }

        private Definition ReadDefinition(PackFile file, string path, IPackFileContainer? owner = null)
        {
            if (definitions.TryGetValue(path, out var known))
                return known;
            Consume(AssetData.Size(file));
            var data = AssetData.Read(file);
            var nodes = VariantDocument.Nodes(VariantDocument.Parse(data));
            var ids = nodes.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i + 1);
            sources?.Add(path, data);
            return definitions[path] = new(Origin(file, path, AssetData.Hash(data), owner), nodes, ids);
        }

        private bool Expand(Definition doc, VariantScope scope, VariantEntry? parent)
        {
            if (active.Count >= 32 || !active.Add(doc.Origin.Path))
            {
                var reason = $"Cyclic or too deep VMD reference to {doc.Origin.Path}.";
                Report(parent!, scope.Route[^1], "variant", doc.Origin.Path, "invalid", reason);
                return false;
            }
            try
            {
                var entry = new VariantEntry(entries.Count + 1, parent?.EntryId ?? 0, scope, 1,
                    null, parent?.AttachPoint, parent?.Hidden ?? false, (parent?.Depth ?? 0) + 1);
                entries.Add(entry);
                return Mesh(doc, doc.Elements[0], entry);
            }
            finally { active.Remove(doc.Origin.Path); }
        }

        private bool Mesh(Definition doc, XElement mesh, VariantEntry entry)
        {
            if (entry.Depth > 96)
                throw new InvalidDataException("Combined slot and VMD depth exceeds 96.");
            Consume(0);
            var loaded = false;
            if (mesh.Attribute("model") is { } attr && !string.IsNullOrWhiteSpace(attr.Value))
                loaded = Reference(attr.Value, entry, doc.Ids[mesh]);
            foreach (var slot in mesh.Elements("SLOT"))
            {
                Consume(0);
                var name = ((string?)slot.Attribute("name") ?? "").ToLowerInvariant();
                var attach = (string?)slot.Attribute("attach_point");
                var child = new VariantEntry(entries.Count + 1, entry.EntryId, entry.Scope, doc.Ids[slot], name,
                    string.IsNullOrWhiteSpace(attach) ? entry.AttachPoint : attach,
                    entry.Hidden || name.Contains("stump_", StringComparison.OrdinalIgnoreCase), entry.Depth + 1);
                entries.Add(child);
                var candidates = slot.Elements("VARIANT_MESH").Concat(slot.Elements("VARIANT_MESH_REFERENCE")).ToArray();
                child.CandidateNodeIds = candidates.Select(c => doc.Ids[c]).ToArray();
                child.Status = candidates.Length == 0 ? "empty" : "unresolved";
                var explicitChoice = choices.TryGetValue(child.SlotKey!, out var chosenId);
                if (explicitChoice)
                {
                    if (!child.CandidateNodeIds.Contains(chosenId))
                        throw new ArgumentException($"Candidate {chosenId} does not belong to slot '{name}'.");
                    encountered.Add(child.SlotKey!);
                    candidates = [doc.Elements[chosenId - 1]];
                }
                foreach (var candidate in candidates)
                {
                    var start = entries.Count;
                    var issuesBefore = Issues.Count;
                    var ok = candidate.Name == "VARIANT_MESH"
                        ? Mesh(doc, candidate, child)
                        : Reference((string?)candidate.Attribute("definition") ?? "", child, doc.Ids[candidate]);
                    if (ok)
                    {
                        child.SelectedNodeId = doc.Ids[candidate];
                        child.Status = explicitChoice ? "explicit" : candidate == candidates[0] ? "default" : "fallback";
                        loaded = true;
                        break;
                    }
                    // Discard the failed branch, never leave its models mixed into the fallback.
                    if (explicitChoice && !diagnosing)
                        throw new InvalidDataException($"Selected candidate {doc.Ids[candidate]} cannot be resolved for slot '{name}'. Run ae_vmd_issues with the same choices.");
                    if (Issues.Count == issuesBefore)
                        Report(child, doc.Ids[candidate], "candidate", doc.Origin.Path, "invalid",
                            $"Candidate {doc.Ids[candidate]} has no renderable content.");
                    foreach (var warning in entries.Skip(start).SelectMany(e => e.Warnings).Take(2))
                        child.Warn(warning);
                    entries.RemoveRange(start, entries.Count - start);
                    child.Reference = child.Geometry = null;
                    child.Asset = null;
                }
            }
            return loaded;
        }

        private bool Reference(string raw, VariantEntry entry, int sourceNodeId)
        {
            Consume(0);
            string path;
            try { path = Paths.Asset(raw.Replace("//", "/").Trim().TrimStart('/', '\\')); }
            catch (ArgumentException)
            {
                Report(entry, sourceNodeId, "candidate", raw.Length > 256 ? raw[..256] : raw, "invalid", "Invalid VMD candidate path.");
                return false;
            }
            var file = service.FindFile(path);
            if (file == null)
            {
                var kind = Path.GetExtension(path) switch
                {
                    ".variantmeshdefinition" => "variant", ".wsmodel" => "model", ".rigid_model_v2" => "geometry", _ => "candidate"
                };
                Report(entry, sourceNodeId, kind, path, "missing", $"Missing candidate {path}.");
                return false;
            }
            entry.Reference = Origin(file, path);
            if (path.EndsWith(".variantmeshdefinition", StringComparison.OrdinalIgnoreCase))
            {
                Definition doc;
                try { doc = ReadDefinition(file, path); }
                catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException or InvalidDataException or ArgumentException)
                {
                    Report(entry, sourceNodeId, "variant", path, "invalid", $"Unreadable VMD {path}.");
                    return false;
                }
                entry.Reference = doc.Origin;
                return Expand(doc, new(doc.Origin, entry.Scope, sourceNodeId), entry);
            }
            if (Path.GetExtension(path) is not (".rigid_model_v2" or ".wsmodel"))
            {
                Report(entry, sourceNodeId, "candidate", path, "invalid", $"Unsupported candidate {path}.");
                return false;
            }
            if (!assets.TryGetValue(path, out var result))
            {
                result = ReadModel(file, entry.Reference);
                assets.Add(path, result);
            }
            foreach (var error in result.Errors)
                AddIssue(new(entry, sourceNodeId, path, error));
            if (result.Errors.Length != 0)
                entry.Warn($"{result.Errors.Length} issue(s) in {path}. See ae_vmd_issues.");
            if (result.Asset is not { } asset || asset.FirstLod.Count == 0)
                return false;
            entry.Asset = asset;
            var geometryPath = path.EndsWith(".wsmodel", StringComparison.OrdinalIgnoreCase)
                ? Paths.Asset(asset.WsModel!.GeometryPath) : path;
            entry.Geometry = Origin(asset.GeometryFile, geometryPath);
            foreach (var diagnostic in asset.Diagnostics.Take(4))
                entry.Warn(diagnostic);
            return true;
        }

        private sealed record ModelResult(ResolvedModelAsset? Asset, ModelDependencyCheck.Item[] Errors);

        private ModelResult ReadModel(PackFile file, VariantOrigin origin)
        {
            var scan = editor.ModelCheck(editor.Pack(origin.PackId), origin.Path, useActiveDependencies: true);
            Consume(scan.BytesRead);
            var errors = scan.Items.Where(i => i.Status is "invalid" or "missing").ToArray();
            if (errors.Any(i => i.Kind is "geometry" or "model"))
                return new(null, errors);
            try { return new(resolver.Resolve(file), errors); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new(null, [.. errors, new("model", origin.Path, "invalid", Detail: ex.Message)]);
            }
        }

        private void Report(VariantEntry entry, int nodeId, string kind, string path, string status, string reason)
        {
            entry.Warn(reason);
            AddIssue(new(entry, nodeId, null, new(kind, path, status, entry.Definition.Path, Detail: reason)));
        }

        private void AddIssue(VariantIssue issue)
        {
            if (Issues.Count >= 16384)
                throw new InvalidDataException("Too many VMD diagnostic entries.");
            Issues.Add(issue);
        }
    }
}
