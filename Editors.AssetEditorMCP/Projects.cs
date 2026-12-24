using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Models.FileSources;
using Shared.Core.PackFiles.Utility;
using Shared.Core.Services;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private const string ProjectFileName = "aeproject.json";
    private static string DiskPath(string? path, bool pack = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':')
            throw new ArgumentException("Use an absolute local drive path.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length <= 3) throw new ArgumentException("A drive root is not a project.");
        foreach (var part in full[3..].Split('\\')) Paths.Leaf(part);
        Paths.Local(full);
        if (pack && !full.EndsWith(".pack", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .pack path.");
        return full;
    }

    private static string DiskHash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static int InspectDirectory(string root)
    {
        int count = 0;
        var folders = new Stack<DirectoryInfo>();
        folders.Push(new DirectoryInfo(root));
        while (folders.TryPop(out var folder))
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Project contains a link or junction. AE would follow it during scanning.");
                if (entry is DirectoryInfo child) folders.Push(child);
                else if (entry is FileInfo file && file.Length > FileSystemSource.MaxFileSize)
                    throw new IOException("A project file exceeds AE's size limit: " + file.Name);
                count++;
            }
        return count;
    }

    private object ProjectAction(Request r)
    {
        var action = r.Tool == "openProject" ? "open" : r.Query;
        var recent = settings.CurrentSettings.RecentPackFiles;
        if (action is "recent" or "clearRecent")
        {
            var items = recent.Reverse().Select(f => new { f.Path, type = f.ContainerType.ToString(),
                f.IsReadOnly, loaded = packs.IsPackFileLoaded(f.Path) }).ToArray();
            if (action == "recent") return new { items };
            var digest = DigestPlan(items);
            if (!r.Confirm) return new { plan = items, planSha256 = digest, applied = false };
            ConfirmPlan(r,digest);
            recent.Clear();
            settings.Save();
            return new { applied = true, cleared = items.Length };
        }
        if (action == "build") return BuildProject(r);
        if (action is "settings" or "configure") return ProjectSettings(r);
        if (action == "openGame") return OpenGame(r);
        if (action is not ("open" or "reopen" or "create" or "importPack" or "openPack" or "reference"))
            throw new ArgumentException("Expected recent, reopen, clearRecent, openGame, create, importPack, openPack, reference, settings or configure.");
        var path = DiskPath(r.Path);
        if (action == "reopen")
        {
            var record = recent.FirstOrDefault(f => string.Equals(path, Path.TrimEndingDirectorySeparator(f.Path), StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException("Not a recent pack or project.");
            action = record.ContainerType == PackFileContainerType.SystemFolder ? "open" : record.IsReadOnly || !settings.CurrentSettings.EnableDirectPackEditing ? "reference" : "openPack";
        }
        var folder = action is "open" or "create" or "importPack";
        var create = action is "create" or "importPack";
        var select = action != "reference" && r.Activate;
        var active = packs.GetEditablePack();
        var all = packs.GetAllPackfileContainers();
        var existing = all.FirstOrDefault(p => p.SystemFilePath is { Length: > 0 } s &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(s)),path,StringComparison.OrdinalIgnoreCase));
        if (existing != null && (create || existing.IsCaPackFile ||
            (existing.ContainerType == PackFileContainerType.SystemFolder) != folder ||
            existing.IsReadOnly != (action == "reference") || !packs.GetActiveGamePackFileContainers().Contains(existing)))
            throw new InvalidOperationException("Path is already loaded with a different mode. Check ae_list_packs.");
        if (select && (existing == null || existing != active) && (editors.HasUnsavedChanges() || active != null && packs.HasUnsavedChanges(active)))
            throw new InvalidOperationException("Save pending changes before switching the editable project.");
        if (action == "openPack") RequireDirect();
        var game = settings.GameInformation.Game;
        var gamePath = GameLoadPath(game);
        var meta = Path.Combine(path,ProjectFileName);
        string? metadataHash = null, source = null, output = null;
        int? entries = null;
        if (!folder)
        {
            source = DiskPath(path,true);
            if (!File.Exists(source)) throw new FileNotFoundException("Pack file missing.");
        }
        else if (!create)
        {
            if (!File.Exists(meta))
                throw new FileNotFoundException("Missing aeproject.json. Supply the existing project directory. Use ae_project_action create only for a new project.");
            Paths.Local(meta);
            var info = ReadProjectSettings(meta);
            if (info.Game != Game.Unknown) GameInformationDatabase.ValidateGame(settings.GameInformation,info.Game);
            metadataHash = DiskHash(meta);
            output = info.SaveLocationPath;
            if (existing == null) entries = InspectDirectory(path);
        }
        else
        {
            if (File.Exists(path) || File.Exists(meta) || File.Exists(Path.Combine(path,"project_ignore.json")))
                throw new IOException("An existing project or file cannot be initialized. Use ae_open_project.");
            if (Directory.Exists(path)) entries = InspectDirectory(path);
            if (action == "importPack")
            {
                if (entries > 0) throw new IOException("Import requires a new or empty destination folder.");
                source = DiskPath(r.FileName,true);
                if (!File.Exists(source)) throw new FileNotFoundException("Source pack missing.");
            }
            output = DiskPath(r.TargetPath ?? path + ".pack",true);
        }
        if (!create && (r.TargetPath != null || r.Options != null) || action != "importPack" && r.FileName != null ||
            r.PackId != null || r.Text != null)
            throw new ArgumentException("Unexpected argument for this project action.");
        var plan = new { action, path, game = game.ToString(), loadGameFrom = gamePath, activate = select,
            editablePackId = active == null ? null : Id(active), existingPackId = existing == null ? null : Id(existing),
            entries, metadataHash, writesProjectSettings = folder && existing == null, source,
            sourceSha256 = source == null ? null : DiskHash(source), outputPath = output,
            corruptionDetection = create ? r.Options?.GetBoolean() ?? true : (bool?)null };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        var loader = scopes.GetRequiredServiceRootScope<IPackFileContainerLoader>();
        if (gamePath != null) LoadGame(loader,game);
        var container = existing;
        if (container == null)
        {
            if (create)
            {
                Directory.CreateDirectory(path);
                Paths.Local(path);
                if (action == "importPack") ExtractProject(loader,source!,path);
            }
            container = folder ? loader.CreateFromSystemFolder(path)
                : loader.CreateFromPackFile(PackFileContainerType.Normal,path,action == "reference");
            try
            {
                if (create)
                {
                    container.PackFileSettings.SaveLocationPath = output;
                    container.PackFileSettings.EnablePackFileCorruptionDetection = plan.corruptionDetection!.Value;
                    SaveProjectSettings(container);
                }
                if (packs.AddContainer(container) == null) throw new IOException("AE rejected the project.");
            }
            catch
            {
                if (!packs.GetAllPackfileContainers().Contains(container)) (container as IDisposable)?.Dispose();
                throw;
            }
        }
        if (select && !container.IsReadOnly && packs.GetEditablePack() != container) packs.SetEditablePack(container);
        return new { applied = true, planSha256 = hash, packId = Id(container), pack = PackInfo(container),
            reused = existing != null, selected = packs.GetEditablePack() == container, container.IsReadOnly };
    }

    private PackFileSettings ReadProjectSettings(string path) =>
        PackFileSettings.Load(path,scopes.GetRequiredServiceRootScope<IFileSystemAccess>())
            ?? throw new InvalidDataException("Invalid project settings.");

    private void SaveProjectSettings(IPackFileContainer pack)
    {
        var file = Path.Combine(pack.SystemFilePath!,ProjectFileName);
        Paths.Local(file);
        pack.SaveSettings();
        var persisted = ReadProjectSettings(file);
        if (persisted.SaveLocationPath != pack.PackFileSettings.SaveLocationPath ||
            persisted.EnablePackFileCorruptionDetection != pack.PackFileSettings.EnablePackFileCorruptionDetection)
            throw new IOException("AE did not persist project settings.");
    }

    private object BuildProject(Request r)
    {
        var pack = Editable(r.PackId);
        if (pack.ContainerType != PackFileContainerType.SystemFolder || editors.HasUnsavedChanges())
            throw new InvalidOperationException("Select a folder project and finish unsaved tabs first.");
        var path = DiskPath(r.TargetPath ?? pack.PackFileSettings.SaveLocationPath,true);
        var root = DiskPath(pack.SystemFilePath);
        if (path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase) || packs.IsPackFileLoaded(path))
            throw new IOException("Output must be outside the project and not loaded by AE.");
        Paths.Local(path+"_temp");
        if (Path.Exists(path+"_temp") || !Directory.Exists(Path.GetDirectoryName(path))) throw new IOException("Check output folder or temporary file.");
        if (File.Exists(path) && r.FileName == null)
            throw new ArgumentException("Output exists. Provide a new .bak backupFileName in the exchange folder.");
        var backup = File.Exists(path) ? Paths.Exchange(exchange,r.FileName,true) : null;
        if (backup != null && (!backup.EndsWith(".bak",StringComparison.OrdinalIgnoreCase) || backup.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Use a new .bak in the exchange directory outside this project.");
        var ignored = pack.PackFileSettings.IgnoredFilesWhenSerializing.Where(x=>!string.IsNullOrWhiteSpace(x))
            .Select(PathNormalization.NormalizeFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = pack.GetAllFiles().Where(kv => !ignored.Contains(kv.Key)).OrderBy(x => x.Key,StringComparer.Ordinal).Select(kv =>
        {
            var name = Paths.Asset(kv.Key);
            if (Paths.GitMetadata(name))
                throw new InvalidOperationException($"Exclude {name} from this Pack with Git Manager before building.");
            Paths.CheckProject(pack,name,kv.Value);
            var file = new FileInfo(Path.Combine(root,name));
            return new { name,file.Length,file.LastWriteTimeUtc };
        }).ToArray();
        var plan = new { r.PackId, outputPath = path, backup, before = backup == null ? null : DiskHash(path), files = files.Length,
            manifest = DigestPlan(files), metadata = DiskHash(Path.Combine(root,ProjectFileName)) };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        if (backup != null)
        {
            File.Copy(path,backup,false);
            if (DiskHash(backup) != plan.before || DiskHash(path) != plan.before) throw new IOException("Output changed while backing up.");
        }
        packs.SavePackContainer(pack,path,false);
        return new { applied = true, plan, sha256 = DiskHash(path), bytes = new FileInfo(path).Length };
    }

    private object ProjectSettings(Request r)
    {
        var p = Pack(r.PackId);
        var options = p.PackFileSettings;
        var state = new { options.SaveLocationPath, options.EnablePackFileCorruptionDetection, options.ExcludedPaths,
            options.IgnoredFilesWhenSerializing, game = options.Game.ToString() };
        if (r.Query == "settings") return state;
        if (Editable(r.PackId).ContainerType != PackFileContainerType.SystemFolder || r.TargetPath == null && r.Options == null)
            throw new ArgumentException("Choose an editable folder and outputPath and/or corruptionDetection.");
        var file = Path.Combine(p.SystemFilePath!,ProjectFileName);
        Paths.Local(file);
        var plan = new { r.PackId, before = state, metadataHash = DiskHash(file),
            outputPath = r.TargetPath == null ? options.SaveLocationPath : DiskPath(r.TargetPath,true),
            corruptionDetection = r.Options?.GetBoolean() ?? options.EnablePackFileCorruptionDetection };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        options.SaveLocationPath = plan.outputPath;
        options.EnablePackFileCorruptionDetection = plan.corruptionDetection;
        try { SaveProjectSettings(p); }
        catch
        {
            options.SaveLocationPath = state.SaveLocationPath;
            options.EnablePackFileCorruptionDetection = state.EnablePackFileCorruptionDetection;
            throw;
        }
        return new { applied = true, plan };
    }

    private string? GameLoadPath(Game game)
    {
        if (packs.GetAllPackfileContainers().Any(p => p.IsCaPackFile && p.PackFileSettings.Game == game)) return null;
        var path = settings.GetGamePathForGame(game);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"Configure an existing game directory for {game} in AE.");
        return path;
    }

    private object OpenGame(Request r)
    {
        var game = settings.GameInformation.Game;
        if (r.Text != null && (!Enum.TryParse(r.Text,true,out game) || !Enum.IsDefined(game) || game == Game.Unknown))
            throw new ArgumentException("Unknown AE game.");
        var path = GameLoadPath(game);
        var plan = new { game = game.ToString(), path, alreadyLoaded = path == null };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        var container = path == null ? packs.GetAllPackfileContainers().Single(p => p.IsCaPackFile && p.PackFileSettings.Game == game)
            : LoadGame(scopes.GetRequiredServiceRootScope<IPackFileContainerLoader>(),game);
        return new { applied = true, packId = Id(container), pack = PackInfo(container), plan };
    }

    private IPackFileContainer LoadGame(IPackFileContainerLoader loader,Game game)
    {
        var pack = loader.CreateFromGame(PackFileContainerType.Database,game) ?? throw new IOException("Game load failed.");
        return packs.AddContainer(pack) ?? throw new IOException("AE rejected the game container.");
    }

    private static void ExtractProject(IPackFileContainerLoader loader, string source, string path)
    {
        var pack = loader.CreateFromPackFile(PackFileContainerType.Normal,source,false);
        try
        {
            if (Directory.EnumerateFileSystemEntries(path).Any()) throw new IOException("Destination is no longer empty.");
            var files = pack.GetAllFiles().Select(kv => (name:Paths.Asset(kv.Key),file:kv.Value)).ToArray();
            var names = files.Select(f => f.name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (files.Length != names.Count) throw new IOException("Duplicate pack paths.");
            foreach (var (name,_) in files)
            {
                if (name is ProjectFileName or "project_ignore.json" || name.Split('\\').Any(part => part.StartsWith('.')))
                    throw new IOException("Pack contains project metadata or hidden files.");
                for (var parent = Path.GetDirectoryName(name); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                    if (names.Contains(parent)) throw new IOException("Pack contains a file/folder collision.");
            }
            foreach (var (name,file) in files)
            {
                var full = Path.Combine(path,name);
                Paths.Local(full);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                using var dest = new FileStream(full, FileMode.CreateNew,FileAccess.Write,FileShare.None);
                dest.Write(file.DataSource.ReadData());
            }
        }
        finally { (pack as IDisposable)?.Dispose(); }
    }
}
