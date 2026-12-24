using System.IO;
using System.Text;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Models.FileSources;
using Shared.Core.PackFiles.Utility;

namespace AssetEditorMCP;

internal static class Paths
{
    internal static string Asset(string? path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Encoding.UTF8.GetByteCount(path) >= 1024)
            throw new ArgumentException("Pack path too long.");
        foreach (var part in path.Replace('/', '\\').Split('\\'))
            Leaf(part);
        return PathNormalization.NormalizeFileName(path);
    }

    internal static string Leaf(string? name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name.Length > 255 || name != name.Trim() || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3])))
            throw new ArgumentException("Expected a plain, non-reserved filename without directory components.");
        return name;
    }

    internal static void Local(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\"))
            throw new ArgumentException("Use an absolute local path.");
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Links and junctions are not allowed.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static string Exchange(string? root, string? fileName, bool create)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            throw new InvalidOperationException("Choose an existing local exchange folder in AssetEditor plugin settings or set ASSETEDITOR_MCP_EXCHANGE on AE.");
        var path = Path.GetFullPath(Path.Combine(root, Leaf(fileName)));
        if (!Path.IsPathFullyQualified(root))
            throw new InvalidDataException("The exchange folder must be an absolute local path.");
        Local(path);
        if (create && Path.Exists(path))
            throw new IOException("Exchange output already exists. Use a new filename.");
        return path;
    }

    // Only a pack exclusion may refer to one of these control files. Do not relax content writes.
    internal static bool GitMetadata(string path) =>
        path is ".gitattributes" or ".gitignore" or ".gitmodules" or ".lfsconfig" ||
        path.StartsWith(@".github\",StringComparison.OrdinalIgnoreCase) && !path.Split('\\').Skip(1).Any(x=>x.StartsWith('.'));

    internal static void CheckProject(IPackFileContainer pack, string path, PackFile? existing, bool excludeGit = false)
    {
        if (path.Split('\\').Any(p => p.StartsWith('.')) && !(excludeGit && GitMetadata(path)) || path is "aeproject.json" or "project_ignore.json"
            || pack.PackFileSettings.IsExcluded(path))
            throw new InvalidDataException("Project metadata or excluded path.");
        var full = Path.Combine(pack.SystemFilePath!, path);
        Local(full);
        if (existing == null ? Path.Exists(full) :
            existing.DataSource is not FileSystemSource source || !source.MatchesFileOnDisk(full))
            throw new IOException("Folder entry changed on disk. Refresh AssetEditor.");
    }
}
