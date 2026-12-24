using System.IO;
using System.Runtime.CompilerServices;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using System.Reflection;
using Shared.Core.PackFiles.Models.FileSources;
using Shared.Core.PackFiles.Utility;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Once every packed entry has been edited, AE has no source entries left to detect external changes.
    private readonly ConditionalWeakTable<IPackFileContainer, PackFileStamp> diskVersions = new();
    private readonly ConditionalWeakTable<IPackFileContainer, string> savedHere = new();

    private void RequireDirect()
    {
        if (!settings.CurrentSettings.EnableDirectPackEditing)
            throw new InvalidOperationException("Direct pack editing is disabled in AssetEditor.");
    }

    private IPackFileContainer Editable(string? id)
    {
        var p = Pack(id);
        if (p.IsCaPackFile || p.IsReadOnly || p != packs.GetEditablePack())
            throw new InvalidOperationException("Target must be the active editable non-game pack.");
        if (p.ContainerType == PackFileContainerType.Normal)
        {
            RequireDirect();
            if (p.SystemFilePath is { Length: > 0 } path)
            {
                var current = PackFileStamp.Read(path) ?? throw new IOException("Pack missing on disk.");
                if (packs.HasChangedOnDisk(p) || diskVersions.GetValue(p, _ => current) != current)
                    throw new IOException("Pack changed on disk. Review and reopen in AE before editing.");
            }
        }
        else if (p.ContainerType != PackFileContainerType.SystemFolder)
            throw new InvalidOperationException("Unsupported target pack type.");
        return p;
    }

    private object Create(Request r)
    {
        RequireDirect();
        var name = Paths.Leaf(r.FileName);
        if (name.EndsWith(".pack", StringComparison.OrdinalIgnoreCase))
            name = Paths.Leaf(name[..^5]);
        if (packs.GetEditablePack() != null && editors.HasUnsavedChanges())
            throw new InvalidOperationException("Finish unsaved tab edits before switching the editable pack.");
        if (packs.GetActiveGamePackFileContainers().Any(p => name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Pack name already in use.");
        return PackInfo(packs.CreateNewPackFileContainer(name, PackFileCAType.MOD, true));
    }

    private void CheckNewAsset(IPackFileContainer target, string targetPath, bool allowOverride = false)
    {
        if (target.ContainerType == PackFileContainerType.SystemFolder)
            Paths.CheckProject(target, targetPath, null);
        if (packs.IsPathTaken(target, targetPath) || (!allowOverride && packs.FindFile(targetPath) != null) ||
            target.PackFileSettings.IgnoredFilesWhenSerializing.Any(item => !string.IsNullOrWhiteSpace(item) &&
                string.Equals(PathNormalization.NormalizeFileName(item), targetPath, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose an unused targetPath that is included in the pack.");
        for (var dir = Path.GetDirectoryName(targetPath); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            if (target.ContainsFile(dir))
                throw new IOException("A parent path is already a file.");
    }

    private object Write(Request r, byte[]? generated = null)
    {
        var target = Editable(r.Tool == "copy" ? r.TargetPackId : r.PackId);
        var path = Paths.Asset(r.Tool == "copy" ? r.TargetPath : r.Path);
        var entry = target.FindFile(path);
        var folder = target.ContainerType == PackFileContainerType.SystemFolder;
        if (folder)
            Paths.CheckProject(target, path, entry);

        byte[]? original = null;
        if (entry != null)
        {
            if (generated != null)
                throw new IOException("Create a new asset at an unused path.");
            if (scopes.GetEditorHandles().OfType<IHasOpenFiles>().Any(t => t.OpenFiles.Contains(entry)))
                throw new InvalidOperationException("Asset is open in an editor. Close it before replacing.");
            original = AssetData.Read(entry);
            if (!string.Equals(r.ExpectedSha256, AssetData.Hash(original), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Missing or stale expectedSha256. Read the destination before replacing.");
        }
        else
        {
            if (r.Tool == "replace" || r.ExpectedSha256 != null || packs.IsPathTaken(target, path))
                throw new InvalidOperationException("Expected file missing or path is a folder.");
            for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                if (target.ContainsFile(dir))
                    throw new IOException("A parent path is already a file.");
        }
        var data = generated ?? r.Tool switch
        {
            "write" => AssetData.Encode(r.Text, original),
            "replace" => AssetData.Replace(original!, r.Find, r.Text),
            "import" => ReadExchange(Paths.Exchange(exchange, r.FileName, false)),
            "copy" => AssetData.Read(FileInPack(r)),
            _ => throw new InvalidOperationException()
        };

        if (entry != null)
            packs.SaveFile(entry, data);
        else
            packs.AddFilesToPack(target, [new NewPackFileEntry(Path.GetDirectoryName(path) ?? "",
                PackFile.CreateFromBytes(Path.GetFileName(path), data))]);
        var written = target.FindFile(path) ?? throw new IOException("Could not verify the written asset.");
        if (!AssetData.Read(written).AsSpan().SequenceEqual(data))
            throw new IOException("Asset readback mismatch. Inspect the destination.");
        return new { packId = Id(target), path, created = entry == null, bytes = data.Length,
            sha256 = AssetData.Hash(data), savedToFolder = folder, needsPackSave = !folder };
    }

    private static byte[] ReadExchange(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > AssetData.MaxSize)
            throw new InvalidDataException("Import exceeds the AE byte array limit.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    private object Export(Request r)
    {
        var path = Paths.Exchange(exchange, r.FileName, true);
        var data = AssetData.Read(FileInPack(r));
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            output.Write(data);
        return new { fileName = r.FileName, bytes = data.Length, sha256 = AssetData.Hash(data) };
    }

    // SaveToDisk rewrites the container header. Copy flags and dependencies without sharing mutable state.
    private static PFHeader PackHeader(IPackFileContainer pack) =>
        pack.GetType().GetProperty("Header")?.GetValue(pack) as PFHeader
            ?? throw new InvalidOperationException("AE cannot expose this pack header for a copy.");

    private object Save(Request r)
    {
        if (!r.Confirm)
            throw new ArgumentException("Explicit confirm=true is required for a pack save.");
        var target = Editable(r.PackId);
        var folder = target.ContainerType == PackFileContainerType.SystemFolder;
        var copy = !folder && !string.IsNullOrEmpty(target.SystemFilePath) && r.FileName != null;
        var newOutput = folder || copy || string.IsNullOrEmpty(target.SystemFilePath);
        if (newOutput && !current.Exchange)
            throw new UnauthorizedAccessException("Saving a new pack requires exchange folder access.");
        var excludedTabs = editors.HasUnsavedChanges();
        if (excludedTabs && !(r.PackFilesOnly && newOutput && ui))
            throw new InvalidOperationException("Finish unsaved editor changes first. For a NEW output with UI access, packFilesOnly=true explicitly excludes unsaved tabs.");
        var path = newOutput ? Paths.Exchange(exchange, r.FileName, true) : target.SystemFilePath!;
        if (!path.EndsWith(".pack", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A .pack filename is required.");
        Paths.Local(path);
        Paths.Local(path + "_temp");
        if (Path.Exists(path + "_temp"))
            throw new IOException("AE temporary save path is already in use.");
        if (newOutput && packs.IsPackFileLoaded(path))
            throw new IOException("Output path belongs to another loaded pack.");
        if (folder)
        {
            if (path.StartsWith(Path.TrimEndingDirectorySeparator(target.SystemFilePath!) + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Use an exchange folder outside the project.");
            foreach (var (relative, entry) in target.GetAllFiles())
                Paths.CheckProject(target, Paths.Asset(relative), entry);
        }
        else if (!newOutput)
        {
            var backup = SaveUtility.GetPackBackupPath(path);
            Paths.Local(backup);
            if (Path.Exists(backup) && (!savedHere.TryGetValue(target, out var savedPath) || savedPath != path))
                throw new IOException("An earlier .pack1 backup exists. Preserve it or save manually in AE.");
        }
        if (r.ModelPaths != null)
        {
            if (r.ModelPaths.Length == 0)
                throw new ArgumentException("Supply nonempty modelPaths or omit the dependency guard.");
            foreach (var model in r.ModelPaths.Select(Paths.Asset).Distinct())
            {
                var check = ModelCheck(target, model);
                if (check.Items.FirstOrDefault(item => item.Issue) is { } issue)
                    throw new InvalidDataException($"Pack save blocked for {model}: {issue.Status} {issue.Path}. Review ae_check_model_dependencies.");
            }
        }
        if (folder || copy)
        {
            // A folder's normal SaveToDisk duplicates the entire project in MemorySource objects.
            // Let AE serialize detached, disk-backed entries instead. Never repoint the live source.
            var game = GameInformationDatabase.GetGameById(target.PackFileSettings.Game);
            // 0.81 keeps the writable container internal. Bind only this known host API, never a client type or method.
            var type = typeof(IPackFileContainer).Assembly.GetType("Shared.Core.PackFiles.Models.Containers.PackFileContainer", true)!;
            var factory = type.GetMethods(BindingFlags.Public | BindingFlags.Static).Single(m =>
                m.Name == "CreatePackFile" && m.GetParameters().Length == 4 && m.GetParameters()[3].IsOptional);
            var output = (IPackFileContainer)factory.Invoke(null, [target.Name, game.Game, path, null])!;
            if (copy)
            {
                var original = PackHeader(target);
                var destination = PackHeader(output);
                destination.ByteMask = original.ByteMask;
                destination.DependantFiles = [.. original.DependantFiles];
            }
            var add = type.GetMethod("AddOrUpdateFile", [typeof(string), typeof(PackFile)])!
                .CreateDelegate<Action<string, PackFile>>(output);
            var save = type.GetMethod("SaveToDisk", [typeof(string), typeof(bool), typeof(GameInformation)])!
                .CreateDelegate<Action<string, bool, GameInformation>>(output);
            output.PackFileSettings.IgnoredFilesWhenSerializing = new(target.PackFileSettings.IgnoredFilesWhenSerializing);
            output.PackFileSettings.EnablePackFileCorruptionDetection = target.PackFileSettings.EnablePackFileCorruptionDetection;
            foreach (var (relative, entry) in target.GetAllFiles())
                add(relative, new PackFile(entry.Name, entry.DataSource));
            save(path, false, game);
        }
        else
            packs.SavePackContainer(target, path, createBackup: !newOutput);
        var stamp = PackFileStamp.Read(path) ?? throw new IOException("Saved pack missing after save.");
        if (!folder && !copy)
        {
            diskVersions.AddOrUpdate(target, stamp);
            savedHere.AddOrUpdate(target, path);
        }
        return new { packId = Id(target), output = current.Exchange ? path : Path.GetFileName(path), bytes = stamp.Length, folderBuild = folder, detachedCopy = copy,
            backupRequested = !newOutput, excludedUnsavedTabs = excludedTabs, checkedModels = r.ModelPaths,
            pendingPackChanges = packs.HasUnsavedChanges(target) };
    }
}
