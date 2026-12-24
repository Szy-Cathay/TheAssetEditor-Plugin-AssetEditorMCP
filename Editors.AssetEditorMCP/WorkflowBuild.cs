using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shared.Core.Games;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Utility;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record ModelReview(string Path, int References, int Issues, string? FirstIssue, string? FirstPath);
    private sealed record FileReview(string Path, string Format, long Bytes, string Sha256, bool Excluded);
    private sealed record WorkflowReport(string PackId, string Game, bool Ready, bool UnsavedTabs, bool AddsIntegrityFiles,
        long Bytes, string ManifestSha256, ReceiptFile[] Receipt, FileReview[] Files, ModelReview[] Models);

    private static string HashFile(IPackFileContainer pack, string path, PackFile file)
    {
        if (pack.ContainerType != PackFileContainerType.SystemFolder)
            return AssetData.Hash(AssetData.Read(file));
        Paths.CheckProject(pack, path, file);
        using var input = File.OpenRead(Path.Combine(pack.SystemFilePath!, path));
        var hash = Convert.ToHexString(SHA256.HashData(input));
        Paths.CheckProject(pack, path, file);
        return hash;
    }

    private (Guid? Session, string Token, WorkflowReport Report)? lastReview;

    // Page the response, never the review. Build recomputes the complete manifest even for a one-row page.
    private object WorkflowPage(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 128)
            throw new ArgumentException("Use offset >= 0 and limit 1-128.");
        WorkflowReport report;
        string snapshot;
        if (r.SourceSha256 != null)
        {
            if (lastReview is not { } current || current.Token != r.SourceSha256 || current.Session != r.SessionId ||
                current.Report.PackId != r.PackId || Id(Pack(r.PackId)) != r.PackId)
                throw new InvalidOperationException("Review expired. Start a fresh workflow inspection.");
            (snapshot, report) = (current.Token, current.Report);
        }
        else
        {
            report = InspectWorkflow(r);
            snapshot = Guid.NewGuid().ToString("N");
            lastReview = (r.SessionId, snapshot, report);
        }
        var files = report.Files.Skip(r.Offset).Take(r.Limit).ToArray();
        var page = files.Select(f => f.Path).ToHashSet();
        return new
        {
            snapshot, report.PackId, report.Game, report.Ready, report.UnsavedTabs, report.AddsIntegrityFiles,
            report.Bytes, report.ManifestSha256, total = report.Files.Length, modelCount = report.Models.Length,
            blockers = report.Models.Count(m => m.Issues != 0), firstIssues = report.Models.Where(m => m.Issues != 0).Take(8).ToArray(),
            excluded = report.Files.Count(f => f.Excluded),
            r.Offset, files, models = report.Models.Where(m => page.Contains(m.Path)).ToArray(),
            receipt = report.Receipt.Where(e => page.Contains(e.Path)).ToArray(),
            nextOffset = r.Offset < report.Files.Length - files.Length ? (int?)(r.Offset + files.Length) : null
        };
    }

    private WorkflowReport InspectWorkflow(Request r)
    {
        var pack = Pack(r.PackId);
        if (pack.IsCaPackFile || pack.ContainerType is not (PackFileContainerType.Normal or PackFileContainerType.SystemFolder))
            throw new InvalidDataException("Select a mod pack or project folder.");
        if (pack.GetFileCount() < 1)
            throw new InvalidDataException("The project is empty.");
        var files = new List<FileReview>();
        var models = new List<ModelReview>();
        long bytes = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (raw, entry) in pack.GetAllFiles().OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var path = Paths.Asset(raw);
            if (!paths.Add(path))
                throw new InvalidDataException("Duplicate project path.");
            bytes += AssetData.Size(entry);
            var excluded = Excluded(pack, path);
            var format = path.EndsWith(".xml.material", StringComparison.Ordinal) ? ".xml.material" : Path.GetExtension(path);
            files.Add(new(path, format, AssetData.Size(entry), HashFile(pack, path, entry), excluded));
            if (!excluded && format is ".variantmeshdefinition" or ".wsmodel" or ".rigid_model_v2" or ".xml.material")
            {
                var check = ModelCheck(pack, path);
                var issue = check.Items.FirstOrDefault(item => item.Issue);
                models.Add(new(path, check.Items.Count, check.Items.Count(item => item.Issue), issue?.Status, SceneLabel(issue?.Path)));
            }
        }
        var receipt = files.Where(f => !f.Excluded).OrderBy(f => f.Path, StringComparer.Ordinal)
            .Select(f => new ReceiptFile(f.Path, f.Sha256)).ToArray();
        var ready = receipt.Length > 0 && !files.Any(f => f.Excluded) && models.All(m => m.Issues == 0);
        return new(Id(pack), pack.PackFileSettings.Game.ToString(), ready, editors.HasUnsavedChanges(),
            pack.PackFileSettings.EnablePackFileCorruptionDetection, bytes, ManifestHash(receipt), receipt, files.ToArray(), models.ToArray());
    }

    private object BuildWorkflow(Request r)
    {
        var target = Editable(r.PackId);
        var folder = target.ContainerType == PackFileContainerType.SystemFolder;
        var copy = !folder && !string.IsNullOrEmpty(target.SystemFilePath);
        var header = copy ? PackHeader(target) : null;
        var path = Paths.Exchange(exchange, r.FileName, true);
        if (!path.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)) ||
            packs.IsPackFileLoaded(path) || Path.Exists(path + "_temp"))
            throw new IOException("Use a new, unloaded .pack filename with an unused temporary path.");
        Paths.Local(path + "_temp");
        if (folder && path.StartsWith(Path.TrimEndingDirectorySeparator(target.SystemFilePath!) + "\\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The exchange folder must be outside the project.");
        var report = InspectWorkflow(r);
        var receipt = report.Receipt;
        if ((!report.Ready && (!r.AllowDependencyIssues || report.Files.Any(f => f.Excluded) || receipt.Length == 0)) || report.UnsavedTabs || (r.Receipt == null && r.SourceSha256 == null) ||
            (r.Receipt != null && !receipt.SequenceEqual(NormalizedReceipt(r))) ||
            (r.SourceSha256 != null && !string.Equals(r.SourceSha256, report.ManifestSha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Resolve blockers and supply the complete receipt or current manifestSha256 from ae_workflow_inspect.");
        // AE regenerates these three records. Accept an existing copy only if it is byte-identical.
        if (report.AddsIntegrityFiles)
            foreach (var entry in receipt.Where(e => IntegrityPaths.Contains(e.Path)))
            {
                var number = Path.GetFileNameWithoutExtension(entry.Path)[^1];
                var expected = Encoding.UTF8.GetBytes($"This file is here to validate that the packfile has not been corrupted while saving. This is check {number}");
                if (entry.Sha256 != AssetData.Hash(expected))
                    throw new InvalidOperationException($"Reserved integrity file differs from AE output: {entry.Path}.");
            }
        var plan = new { r.PackId, r.FileName, report.Game, report.ManifestSha256, report.Bytes, report.AddsIntegrityFiles,
            allowDependencyIssues = r.AllowDependencyIssues, unresolvedModels = report.Models.Count(m => m.Issues != 0),
            reviewSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(report.Models, Protocol.Json)),
            total = receipt.Length, modelCount = report.Models.Length, models = receipt.Length <= 128 ? report.Models : null,
            receipt = receipt.Length <= 128 ? receipt : null, folderBuild = folder, detachedCopy = copy,
            flags = header?.ByteMask, dependencies = header?.DependantFiles };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new { r.Tool, plan, path }, Protocol.Json));
        if (!r.Confirm) return new { plan, planSha256, applied = false };
        if (!string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale expectedSha256. Review the build again.");
        try
        {
            // Retain Save's checks for project paths, open tabs and pack changes.
            var saved = Save(new("save", PackId: r.PackId, FileName: r.FileName, Confirm: true));
            var loader = scopes.GetRequiredServiceRootScope<IPackFileContainerLoader>();
            var loaded = loader.CreateFromPackFile(PackFileContainerType.Normal, path, loadAsReadOnly: true);
            if (header != null && (PackHeader(loaded).ByteMask != header.ByteMask ||
                !PackHeader(loaded).DependantFiles.SequenceEqual(header.DependantFiles)))
                throw new IOException("Pack flags or dependencies changed during copy.");
            if (CheckReceipt(loaded, receipt).Any(row => row.Status != "matching"))
                throw new IOException("Pack readback did not match the reviewed manifest.");
            var extra = loaded.GetAllFiles().Keys.Select(Paths.Asset).Except(receipt.Select(e => e.Path), StringComparer.OrdinalIgnoreCase).ToList();
            if (extra.Count > 0 && (!report.AddsIntegrityFiles || extra.Any(file => !IntegrityPaths.Contains(file))))
                throw new IOException("The new pack has unexpected extra entries.");
            using var stream = File.OpenRead(path);
            var sha256 = Convert.ToHexString(SHA256.HashData(stream));
            return new { plan, planSha256, applied = true, saved, verified = receipt.Length, integrityFiles = extra,
                sha256, bytes = stream.Length };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            var error = $"Build not verified: {ex.Message}";
            var result = new { applied = false, verified = 0, r.FileName, outputExists = File.Exists(path), error,
                recovery = "Inspect the exchange output before retrying. No output was removed. Use ae_project_verify against a reloaded pack." };
            return new Reply(JsonSerializer.SerializeToElement(result, Protocol.Json), Error: error);
        }
    }

    // AE writes these optional diagnostic entries in addition to user content.
    private static readonly HashSet<string> IntegrityPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        @"!!!packfile_corruction_detection\packfile_corruction_detection_1.txt",
        @"packfile_corruction_detection\packfile_corruction_detection_2.txt",
        @"zzzz_packfile_corruction_detection\packfile_corruction_detection_3.txt"
    };
}
