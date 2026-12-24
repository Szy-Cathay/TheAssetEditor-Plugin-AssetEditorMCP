using System.IO;
using System.Text;
using System.Text.Json;
using Shared.Core.Games;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Utility;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Copies keep source identity and digest, not the whole content of a multi-GiB project.
    private sealed record CopySource(string PackId, string Path, string Sha256, byte[]? Data, long Size = 0)
    {
        public long Length => Data?.LongLength ?? Size;
    }

    private byte[] ReadCopy(CopySource source)
    {
        if (source.Data != null) return source.Data;
        var data = AssetData.Read(FileInPack(new("projectCopy", source.PackId, source.Path)));
        if (AssetData.Hash(data) != source.Sha256) throw new IOException($"Source changed: {source.Path}.");
        return data;
    }

    private sealed record CopyEntry(string PackId, string SourcePath, string Path, string Sha256, long Bytes,
        string Action, string? ExistingSha256, int References, bool Overrides, int? DuplicateOfIndex);
    private sealed record Verification(string Path, string Status, string? Sha256 = null);

    private static string ManifestHash(ReceiptFile[] receipt) =>
        AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(receipt, Protocol.Json));

    private static bool Excluded(IPackFileContainer pack, string path) =>
        pack.PackFileSettings.IgnoredFilesWhenSerializing.Any(s => !string.IsNullOrWhiteSpace(s) &&
            string.Equals(PathNormalization.NormalizeFileName(s), path, StringComparison.OrdinalIgnoreCase)) ||
        pack.ContainerType == PackFileContainerType.SystemFolder && pack.PackFileSettings.IsExcluded(path);

    private static Verification[] CheckReceipt(IPackFileContainer target, ReceiptFile[] receipt)
    {
        var result = new List<Verification>();
        foreach (var item in receipt)
        {
            var file = target.FindFile(item.Path);
            if (Excluded(target, item.Path))
                result.Add(new(item.Path, "excluded"));
            else
            {
                if (target.ContainerType == PackFileContainerType.SystemFolder)
                    Paths.CheckProject(target, item.Path, file);
                if (file == null)
                {
                    result.Add(new(item.Path, "missing"));
                    continue;
                }
                var actual = HashFile(target, item.Path, file);
                result.Add(new(item.Path, item.Sha256 == actual ? "matching" : "changed", actual));
            }
        }
        return result.ToArray();
    }

    private static ReceiptFile[] NormalizedReceipt(Request r)
    {
        if (r.Receipt is not { Length: >= 1 } entries ||
            entries.Any(e => e == null || e.Sha256 is not { Length: 64 } || !e.Sha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("Use a receipt with nonempty paths and their SHA-256 values.");
        var receipt = entries.Select(e => new ReceiptFile(Paths.Asset(e.Path), e.Sha256.ToUpperInvariant()))
            .OrderBy(e => e.Path, StringComparer.Ordinal).ToArray();
        if (receipt.Select(e => e.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new ArgumentException("Each receipt path must be unique.");
        return receipt;
    }

    private object VerifyProject(Request r)
    {
        var target = Pack(r.PackId);
        var receipt = NormalizedReceipt(r);
        var items = CheckReceipt(target, receipt);
        var matching = items.Count(i => i.Status == "matching");
        if (r.Offset < 0 || r.Limit is < 1 or > 256) throw new ArgumentException("Use offset >= 0, limit 1-256.");
        return new { r.PackId, manifestSha256 = ManifestHash(receipt), complete = matching == items.Length,
            matching, missing = items.Count(i => i.Status == "missing"), changed = items.Count(i => i.Status == "changed"),
            excluded = items.Count(i => i.Status == "excluded"), total = items.Length,
            items = items.Skip(r.Offset).Take(r.Limit).ToArray(),
            nextOffset = r.Offset < items.Length - r.Limit ? (int?)(r.Offset + r.Limit) : null };
    }

    private object CopyProject(Request r)
    {
        var target = Editable(r.TargetPackId);
        var options = r.Project ?? throw new ArgumentException("Supply files to copy.");
        if (options.Files is not { Length: >= 1 } || options.Files.Any(f => f == null))
            throw new ArgumentException("Supply at least one file selection.");
        if (options.IncludeExternal && !options.IncludeDependencies)
            throw new ArgumentException("includeExternal requires includeDependencies.");

        var sources = new Dictionary<(string, string), CopySource>();
        var selected = new Dictionary<string, CopySource>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var scanned = new HashSet<(string, string)>();
        var gamePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var externalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        void Select(string packId, string sourcePath, string destination)
        {
            if (!sources.TryGetValue((packId, sourcePath), out var source))
            {
                var file = FileInPack(new("projectCopy", packId, sourcePath));
                source = new(packId, sourcePath, HashFile(Pack(packId), sourcePath, file), null, AssetData.Size(file));
                sources.Add((packId, sourcePath), source);
            }
            if (selected.TryGetValue(destination, out var previous))
            {
                if (source.Sha256 != previous.Sha256)
                    throw new InvalidDataException($"Different sources require the same destination: {destination}.");
                references[destination]++;
                return;
            }
            totalBytes += source.Length;
            selected.Add(destination, source);
            references.Add(destination, 1);
        }

        foreach (var file in options.Files)
        {
            var root = Pack(file.PackId);
            var path = Paths.Asset(file.Path);
            var output = file.TargetPath == null ? path : Paths.Asset(file.TargetPath);
            Select(file.PackId, path, output);
            if (!options.IncludeDependencies)
                continue;
            if (output != path)
                throw new ArgumentException("Keep the original pack paths when copying model dependencies.");
            if (!scanned.Add((file.PackId, path)))
                continue;
            var check = ModelCheck(root, path);
            foreach (var item in check.Items)
            {
                if (item.Status is not ("game" or "local" or "external" or "shadowed") || item.PackId == null)
                    throw new InvalidDataException($"Resolve dependency {item.Path} ({item.Status}) before copying.");
                if (item.From == null && item.Path == path)
                    continue;
                if (item.Status == "game")
                {
                    gamePaths.Add(item.Path);
                    continue;
                }
                if (item.Status == "external" && item.PackId != r.TargetPackId)
                {
                    if (!options.IncludeExternal)
                        throw new InvalidDataException($"Dependency {item.Path} comes from another pack ({item.PackName}). Review before using includeExternal.");
                    externalPaths.Add(item.Path);
                }
                var dependency = Paths.Asset(item.Path);
                Select(item.PackId, dependency, dependency);
            }
        }

        return ApplySelection(r, target, selected, references, options, options.Files.Length,
            totalBytes, gamePaths.Count, externalPaths.Count);
    }

    private object ApplySelection(Request r, IPackFileContainer target, Dictionary<string, CopySource> selected,
        Dictionary<string, int> references, object options, int inputs, long totalBytes,
        int gameDependencies = 0, int externalDependencies = 0, List<object>? steps = null)
    {
        bool allowOverride = r.Tool == "projectCopy";
        var byHash = new Dictionary<string, int>(StringComparer.Ordinal);
        var items = new List<CopyEntry>();
        var writesImmediately = target.ContainerType == PackFileContainerType.SystemFolder;
        if (r.Offset < 0 || r.Limit is < 1 or > 256) throw new ArgumentException("Use offset >= 0, limit 1-256.");
        var active = packs.GetActiveGamePackFileContainers();
        foreach (var (path, source) in selected.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                if (selected.ContainsKey(dir))
                    throw new InvalidDataException($"Output {dir} is also required as a directory.");
            var file = target.FindFile(path);
            string action;
            string? previous = null;
            if (Excluded(target, path))
                action = "excluded";
            else if (file == null)
            {
                CheckNewAsset(target, path, allowOverride);
                action = "create";
            }
            else
            {
                if (writesImmediately) Paths.CheckProject(target, path, file);
                previous = HashFile(target, path, file);
                action = previous == source.Sha256 ? "same" : "conflict";
            }
            var duplicate = byHash.TryGetValue(source.Sha256, out var index) ? index : (int?)null;
            byHash.TryAdd(source.Sha256, items.Count);
            var overrides = action == "create" && active.Any(p => p != target && p.ContainsFile(path));
            items.Add(new(source.PackId, source.Path, path, source.Sha256, source.Length, action, previous,
                references[path], overrides, duplicate));
        }

        var receipt = items.Select(i => new ReceiptFile(i.Path, i.Sha256)).ToArray();
        var manifestSha256 = ManifestHash(receipt);
        if (r.SourceSha256 != null && !string.Equals(manifestSha256, r.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The files or their content changed since the original manifest. Review a new plan.");
        var canApply = items.All(i => i.Action is "create" or "same");
        var pending = items.Where(i => i.Action == "create").ToArray();
        var summary = new
        {
            selected = inputs, destinations = items.Count, create = pending.Length,
            same = items.Count(i => i.Action == "same"), conflicts = items.Count(i => i.Action == "conflict"),
            excluded = items.Count(i => i.Action == "excluded"), overrides = items.Count(i => i.Overrides),
            repeatedReferences = items.Sum(i => i.References - 1), distinctContents = byHash.Count,
            gameDependenciesSkipped = gameDependencies, otherPackDependencies = externalDependencies,
            totalBytes, bytesToWrite = pending.Sum(i => i.Bytes)
        };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            r.TargetPackId, options, writesImmediately, manifestSha256, summary, items
        }, Protocol.Json));
        if (r.Confirm && (!canApply || !string.Equals(r.ExpectedSha256, planSha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Conflicts, excluded files or stale expectedSha256. Review the plan again.");

        var completed = new List<string>();
        string? failedPath = null, error = null;
        var state = canApply ? "planned" : "blocked";
        if (r.Confirm)
        {
            try
            {
                foreach (var item in pending)
                {
                    failedPath = item.Path;
                    // Events between writes can change the active pack or create the next destination.
                    if (Editable(r.TargetPackId) != target)
                        throw new InvalidOperationException("Target pack changed.");
                    CheckNewAsset(target, item.Path, allowOverride);
                    Write(new(r.Tool, r.TargetPackId, item.Path), ReadCopy(selected[item.Path]));
                    completed.Add(item.Path);
                }
                failedPath = null;
                var mismatch = CheckReceipt(target, receipt).FirstOrDefault(i => i.Status != "matching");
                if (mismatch != null)
                {
                    failedPath = mismatch.Path;
                    throw new IOException("The final receipt does not match the destination.");
                }
                state = "complete";
            }
            catch (Exception failure) when (failure is not OutOfMemoryException and not OperationCanceledException)
            {
                // A folder write may already have reached disk. Never remove a file on an uncertain write.
                state = "interrupted";
                error = failure.Message;
            }
        }
        var result = new
        {
            r.TargetPackId, planSha256, manifestSha256, canApply, state, applied = state == "complete", writesImmediately,
            needsPackSave = r.Confirm && !writesImmediately && pending.Length > 0, summary,
            items = items.Skip(r.Offset).Take(r.Limit).ToArray(), receipt = receipt.Skip(r.Offset).Take(r.Limit).ToArray(),
            nextOffset = r.Offset < items.Count - r.Limit ? (int?)(r.Offset + r.Limit) : null,
            completed = completed.Skip(r.Offset).Take(r.Limit).ToArray(), completedCount = completed.Count, steps = steps?.Skip(r.Offset).Take(r.Limit).ToArray(),
            failedPath, error, recovery = error == null ? null :
                "Verify receipt with ae_project_verify. Replan with the original inputs and resumeSha256=manifestSha256. Review and confirm the new plan."
        };
        return error == null ? result : new Reply(JsonSerializer.SerializeToElement(result, Protocol.Json), Error: error);
    }
}
