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

    private WorkflowReport InspectWorkflow(Request r)
    {
        var pack = Pack(r.PackId);
        if (pack.IsCaPackFile || pack.ContainerType is not (PackFileContainerType.Normal or PackFileContainerType.SystemFolder))
            throw new InvalidDataException("Select a mod pack or project folder.");
        if (pack.GetFileCount() is < 1 or > MaxBatchFiles)
            throw new InvalidDataException("Review a project containing 1-128 files.");
        var files = new List<FileReview>();
        var models = new List<ModelReview>();
        long bytes = 0, checkedBytes = 0;
        int pathBytes = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (raw, entry) in pack.GetAllFiles().OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var path = Paths.Asset(raw);
            if (!paths.Add(path) || (pathBytes += Encoding.UTF8.GetByteCount(path)) > 64 * 1024 || paths.Count > MaxBatchFiles)
                throw new InvalidDataException("Duplicate paths or project manifest too large.");
            if (pack.ContainerType == PackFileContainerType.SystemFolder)
                Paths.CheckProject(pack, path, entry);
            Charge(ref bytes, entry);
            var excluded = Excluded(pack, path);
            var format = path.EndsWith(".xml.material", StringComparison.Ordinal) ? ".xml.material" : Path.GetExtension(path);
            files.Add(new(path, format, AssetData.Size(entry), AssetData.Hash(AssetData.Read(entry)), excluded));
            if (!excluded && format is ".variantmeshdefinition" or ".wsmodel" or ".rigid_model_v2" or ".xml.material")
            {
                if (models.Count >= 16) throw new InvalidDataException("Review up to 16 model and material roots at once.");
                var check = ModelCheck(pack, path);
                if ((checkedBytes += check.BytesRead) > BatchBudget)
                    throw new InvalidDataException("Model dependency scans exceeded 128 MiB.");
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
        if (!folder && !string.IsNullOrEmpty(target.SystemFilePath))
            throw new InvalidOperationException("Build accepts a new unsaved pack or folder only. Existing packs cannot be overwritten.");
        var path = Paths.Exchange(exchange, r.FileName, true);
        if (!path.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)) ||
            packs.IsPackFileLoaded(path) || Path.Exists(path + "_temp"))
            throw new IOException("Use a new, unloaded .pack filename with an unused temporary path.");
        Paths.Local(path + "_temp");
        if (folder && path.StartsWith(Path.TrimEndingDirectorySeparator(target.SystemFilePath!) + "\\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The exchange folder must be outside the project.");
        var receipt = NormalizedReceipt(r);
        var report = InspectWorkflow(r);
        if (!report.Ready || report.UnsavedTabs || !report.Receipt.SequenceEqual(receipt))
            throw new InvalidOperationException("Finish unsaved editor changes, resolve blockers and supply the current complete receipt from ae_workflow_inspect.");
        if (report.AddsIntegrityFiles && receipt.Any(e => IntegrityPaths.Contains(e.Path)))
            throw new InvalidOperationException("A project path is reserved for AE pack integrity checks.");
        var plan = new { r.PackId, r.FileName, report.Game, report.ManifestSha256, report.Bytes, report.AddsIntegrityFiles,
            report.Models, report.Receipt, folderBuild = folder };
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
