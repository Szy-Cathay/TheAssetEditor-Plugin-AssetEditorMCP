using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Utility;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object FolderAction(Request r,IPackFileContainer pack,string path,PackFile[] handles)
    {
        var disk = pack.ContainerType == PackFileContainerType.SystemFolder;
        if (pack.ContainsFile(path) || path.Split('\\').Any(p => p.StartsWith('.')) || pack.PackFileSettings.IsExcluded(path))
            throw new ArgumentException("Choose a project subdirectory.");
        var files = pack.GetAllFiles().Where(kv => kv.Key.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase))
            .OrderBy(kv => kv.Key,StringComparer.Ordinal).ToArray();
        if (files.Length == 0 || files.Any(kv => handles.Contains(kv.Value)) || editors.HasUnsavedChanges())
            throw new InvalidOperationException("Choose a nonempty folder and close its files first.");
        var ignored = pack.PackFileSettings.IgnoredFilesWhenSerializing;
        if (ignored.Any(item => !string.IsNullOrWhiteSpace(item) &&
            PathNormalization.NormalizeFileName(item).StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Include excluded entries before changing this folder.");
        var source = disk ? DiskPath(Path.Combine(pack.SystemFilePath!,path)) : null;
        string? target = null, backup = null;
        if (r.Query == "renameFolder")
        {
            target = Paths.Asset(r.TargetPath);
            if (r.FileName != null || target == path || Path.GetDirectoryName(path) != Path.GetDirectoryName(target))
                throw new ArgumentException("Specify an unused sibling folder.");
            CheckNewAsset(pack,target);
        }
        else
        {
            if (!current.Exchange || r.TargetPath != null) throw new InvalidOperationException("Use exchange access and a .zip backupFileName.");
            backup = Paths.Exchange(exchange,r.FileName,true);
            if (!backup.EndsWith(".zip",StringComparison.OrdinalIgnoreCase) ||
                disk && backup.StartsWith(Path.TrimEndingDirectorySeparator(pack.SystemFilePath!)+"\\",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose a .zip file outside the project.");
        }

        var hashes = files.ToDictionary(f => Paths.Asset(f.Key),f =>
        {
            if (disk) Paths.CheckProject(pack,Paths.Asset(f.Key),f.Value);
            return AssetData.Hash(AssetData.Read(f.Value));
        },StringComparer.OrdinalIgnoreCase);
        void VerifyDirectory()
        {
            if (source == null) return;
            Paths.Local(source);
            InspectDirectory(source);
            var actual = Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)
                .Select(file => Paths.Asset(Path.GetRelativePath(pack.SystemFilePath!,file))).ToArray();
            if (actual.Length != hashes.Count || actual.Any(name => !hashes.TryGetValue(name,out var sha) ||
                DiskHash(Path.Combine(pack.SystemFilePath!,name)) != sha))
                throw new IOException("Untracked, excluded or changed files in this folder. Refresh the project first.");
        }
        VerifyDirectory();
        var plan = new { action = r.Query, r.PackId, path, target, backup, files = files.Length, writesImmediately = disk,
            sample = hashes.Keys.Take(20), manifest = DigestPlan(hashes) };
        var digest = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = digest, applied = false };
        ConfirmPlan(r,digest);
        if (backup != null)
        {
            using (var archive = ZipFile.Open(backup,ZipArchiveMode.Create))
                foreach (var (name,file) in files)
                {
                    using var entry = archive.CreateEntry(name.Replace('\\','/'),CompressionLevel.Fastest).Open();
                    entry.Write(AssetData.Read(file));
                }
            using (var archive = ZipFile.OpenRead(backup))
            {
                if (archive.Entries.Count != hashes.Count) throw new IOException("Incomplete backup.");
                foreach (var entry in archive.Entries)
                {
                    using var data = entry.Open();
                    if (Convert.ToHexString(SHA256.HashData(data)) != hashes[Paths.Asset(entry.FullName)])
                        throw new IOException("Backup content mismatch.");
                }
            }
            VerifyDirectory();
            packs.DeleteFolder(pack,path);
        }
        else packs.RenameDirectory(pack,path,Path.GetFileName(target)!);
        foreach (var (name,hash) in hashes)
        {
            if (pack.ContainsFile(name)) throw new IOException("Source still present after operation.");
            if (target != null && (pack.FindFile(target+name[path.Length..]) is not { } moved || AssetData.Hash(AssetData.Read(moved)) != hash))
                throw new IOException("Renamed file could not be verified.");
        }
        return new { plan, applied = true, planSha256 = digest, pack = PackInfo(pack) };
    }
}
