using System.IO;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Models.FileSources;
using Shared.Core.PackFiles.Utility;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object PackAction(Request r)
    {
        var pack = Pack(r.PackId);
        if (pack.IsCaPackFile || pack.ContainerType is not (PackFileContainerType.Normal or PackFileContainerType.SystemFolder))
            throw new ArgumentException("Only non-game packs and folder projects are supported.");
        var active = packs.GetEditablePack();
        var folder = pack.ContainerType == PackFileContainerType.SystemFolder;
        var handles = scopes.GetEditorHandles().OfType<IHasOpenFiles>().SelectMany(t => t.OpenFiles).ToArray();
        if (r.Query is "activate" or "release" or "reload" or "unload")
        {
            if (r.Path != null || r.TargetPath != null || r.FileName != null) throw new ArgumentException("Do not specify an entry.");
            if (editors.HasUnsavedChanges() || packs.HasUnsavedChanges(pack) ||
                r.Query == "activate" && active != null && packs.HasUnsavedChanges(active) ||
                handles.Any(f => packs.GetPackFileContainer(f) == pack))
                throw new InvalidOperationException("Save pending changes and close editors using this pack first.");
            if (r.Query == "activate")
            {
                if (!folder) RequireDirect();
                if (pack.IsReadOnly || active == pack) throw new InvalidOperationException("Choose a different writable pack.");
            }
            if (r.Query == "release" && active != pack) throw new ArgumentException("Only the active pack can be released.");
            if (r.Query == "reload" && string.IsNullOrEmpty(pack.SystemFilePath))
                throw new ArgumentException("Only disk-backed packs and projects can be reloaded.");
            var reloadFolder = folder && r.Query == "reload";
            string? metadata = null;
            if (reloadFolder)
            {
                var root = DiskPath(pack.SystemFilePath);
                InspectDirectory(root);
                metadata = DiskHash(Path.Combine(root,ProjectFileName));
            }
            var state = new { r.PackId, metadata, action = r.Query, pack.Name, count = pack.GetFileCount(),
                selected = active == null ? null : Id(active), stamp = !folder && pack.SystemFilePath is { Length: > 0 } file
                    ? PackFileStamp.Read(file) : null };
            var digest = DigestPlan(state);
            if (!r.Confirm) return new { plan = state, planSha256 = digest, applied = false };
            ConfirmPlan(r,digest);
            switch (r.Query)
            {
                case "activate": packs.SetEditablePack(pack); break;
                case "release": packs.SetEditablePack(null); break;
                case "reload" when reloadFolder:
                    // The native .pack reload operation does not accept SystemFolderContainer.
                    // Prepare the replacement and watcher while the old project is still live.
                    var fresh = scopes.GetRequiredServiceRootScope<IPackFileContainerLoader>().CreateFromSystemFolder(pack.SystemFilePath!);
                    try
                    {
                        packs.UnloadPackContainer(pack);
                        if (packs.GetAllPackfileContainers().Contains(pack)) throw new InvalidOperationException("Reload cancelled.");
                        if (packs.AddContainer(fresh,active == pack) == null) throw new IOException("AE rejected the refreshed folder.");
                        pack = fresh;
                    }
                    catch
                    {
                        if (!packs.GetAllPackfileContainers().Contains(fresh)) (fresh as IDisposable)?.Dispose();
                        throw;
                    }
                    break;
                case "reload":
                    packs.ReloadPackContainer(pack);
                    diskVersions.Remove(pack);
                    break;
                case "unload":
                    packs.UnloadPackContainer(pack);
                    if (packs.GetActiveGamePackFileContainers().Contains(pack)) throw new InvalidOperationException("Unload cancelled.");
                    break;
            }
            return new { planSha256 = digest, applied = true, editablePackId = packs.GetEditablePack() is { } currentPack ? Id(currentPack) : null,
                packId = r.Query == "unload" ? null : Id(pack), unloaded = r.Query == "unload" };
        }
        _ = Editable(r.PackId);
        var path = Paths.Asset(r.Path);
        if (r.Query is "removeFolder" or "renameFolder") return FolderAction(r,pack,path,handles);
        var source = pack.FindFile(path) ?? throw new ArgumentException("Missing file.");
        if (handles.Contains(source)) throw new InvalidOperationException("Close this file first.");
        var gitFile = folder && r.Query == "exclude" && Paths.GitMetadata(path);
        if (folder) Paths.CheckProject(pack,path,source,gitFile);
        if (gitFile)
        {
            if (r.TargetPath != null || r.FileName != null || editors.HasUnsavedChanges() || packs.HasUnsavedChanges(pack))
                throw new InvalidOperationException("Save changes first and supply only the Git file path.");
            var bridge = new GitManagerBridge(catalog,services);
            var settings = Path.Combine(pack.SystemFilePath!,"aeproject.json");
            Paths.Local(settings);
            var fingerprint = bridge.MetadataFingerprint(pack,path);
            var preview = new { r.PackId,action=r.Query,path,settings,settingsSha256=fingerprint,packOnly=true };
            var stamp = DigestPlan(preview);
            if (!r.Confirm) return new { plan=preview,planSha256=stamp,applied=false };
            ConfirmPlan(r,stamp);
            bridge.ExcludeMetadata(pack,path,fingerprint);
            return new { plan=preview,planSha256=stamp,applied=true,excluded=true,pack=PackInfo(pack) };
        }
        var ignored = pack.PackFileSettings.IgnoredFilesWhenSerializing;
        var hidden = ignored.Where(x => !string.IsNullOrWhiteSpace(x) &&
            PathNormalization.NormalizeFileName(x).Equals(path,StringComparison.OrdinalIgnoreCase)).ToArray();
        if (hidden.Length > 0 && r.Query != "include" || hidden.Length == 0 && r.Query == "include")
            throw new InvalidOperationException("Include an excluded file before other actions.");
        var destination = r.TargetPath == null ? null : Paths.Asset(r.TargetPath);
        string? backup = null;
        if (r.Query is "duplicate" or "move" or "rename")
        {
            if (destination == null || Path.GetExtension(destination) != Path.GetExtension(path) ||
                r.Query == "move" && Path.GetFileName(destination) != Path.GetFileName(path) ||
                r.Query == "rename" && Path.GetDirectoryName(destination) != Path.GetDirectoryName(path))
                throw new ArgumentException("Keep the extension. Change only the folder for move or the filename for rename.");
            CheckNewAsset(pack,destination);
        }
        else if (destination != null || r.Query is not ("remove" or "exclude" or "include"))
            throw new ArgumentException("Invalid pack action or target.");
        if (r.Query == "remove")
        {
            if (!current.Exchange) throw new InvalidOperationException("Removal needs exchange access.");
            backup = Paths.Exchange(exchange,r.FileName,true);
            if (folder && backup.StartsWith(Path.TrimEndingDirectorySeparator(pack.SystemFilePath!)+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a backup outside the project.");
            if (!backup.EndsWith(".bak",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose a new .bak file.");
        }
        else if (r.FileName != null) throw new ArgumentException("Only remove accepts a backupFileName.");
        var bytes = AssetData.Read(source);
        var sha = AssetData.Hash(bytes);
        var plan = new { r.PackId, action = r.Query, path, destination, backup, bytes = bytes.Length, sourceSha256 = sha,
            writesImmediately = folder, excluded = hidden.Length > 0 };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        switch (r.Query)
        {
            case "exclude": ignored.Add(path); pack.SaveSettings(); break;
            case "include":
                foreach (var item in hidden) ignored.Remove(item);
                pack.SaveSettings();
                break;
            case "duplicate": Write(r with { Tool = "copy", TargetPackId = r.PackId, ExpectedSha256 = null },bytes); break;
            case "rename": packs.RenameFile(pack,source,Path.GetFileName(destination!)); break;
            case "move": packs.MoveFile(pack,source,Path.GetDirectoryName(destination!) ?? ""); break;
            case "remove":
                WriteExchange(backup!,bytes,sha);
                if (AssetData.Hash(ReadExchange(backup!)) != sha) throw new IOException("Backup verification failed.");
                packs.DeleteFile(pack,source);
                break;
        }
        if (r.Query is "remove" or "rename" or "move" && pack.ContainsFile(path))
            throw new IOException("The old file still exists. Recheck this pack.");
        if (destination != null && (pack.FindFile(destination) is not { } result || AssetData.Hash(AssetData.Read(result)) != sha))
            throw new IOException("Destination verification failed. Inspect the pack.");
        return new { plan, planSha256 = hash, applied = true, excluded = ignored.Contains(path), pack = PackInfo(pack) };
    }
}
