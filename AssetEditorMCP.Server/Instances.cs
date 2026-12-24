using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;

namespace AssetEditorMCP;

// A binding belongs to one stdio process. A recycled PID must never inherit it.
internal sealed record Instance(int ProcessId, long Started, string Role, bool Local)
{
    internal string Id => $"{ProcessId}-{Started:x}";
    internal string Pipe => Protocol.Prefix + ProcessId;

    internal static bool IsCurrent(int pid, long started)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == started;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    private static readonly string? Folder = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))?.FullName;
    internal static string DefaultRole => Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_TARGET") switch
    {
        "work" => "work", "test" => "test",
        null or "" => Protocol.StandardPlugin(Folder) ? "work" : "local",
        _ => throw new InvalidDataException("ASSETEDITOR_MCP_TARGET must be work or test.")
    };

    internal static IEnumerable<int> Pids()
    {
        var prefix = Protocol.Prefix;
        foreach (var path in Directory.EnumerateFiles(@"\\.\pipe\"))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0)
                yield return pid;
        }
    }

    // Discovery only reads process metadata. Never send the client key to candidate instances.
    internal static Instance? Inspect(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var start = p.StartTime.ToUniversalTime().Ticks;
            string? folder = null;
            try
            {
                foreach (ProcessModule module in p.Modules)
                    if (module.ModuleName.Equals("Editors.AssetEditorMCP.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        folder = Path.GetDirectoryName(module.FileName);
                        break;
                    }
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            // Older plug-ins have no marker. Only a known installation can be classified automatically.
            var role = Protocol.Signalled(Protocol.RoleMarker(pid, start, "test")) ? "test" :
                Protocol.Signalled(Protocol.RoleMarker(pid, start, "work")) ? "work" :
                folder == null ? "unknown" : Protocol.StandardPlugin(folder) ? "work" : "test";
            return new(pid, start, role, folder != null && folder.Equals(Folder, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    internal static Instance[] Discover() =>
        Pids().Distinct().Order().Select(Inspect).OfType<Instance>().ToArray();

    internal void Check()
    {
        if (!IsCurrent(ProcessId, Started))
            throw new IOException($"Bound AE {ProcessId} exited. No failover. Use ae_session list and select, or reconnect with a new ASSETEDITOR_MCP_PID.");
    }

    internal static string? Pin => Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_PID") is { Length: > 0 } v ? v : null;

    internal static Instance Resolve()
    {
        if (Pin is string value)
        {
            if (!int.TryParse(value, out var pid) || pid <= 0)
                throw new InvalidDataException("ASSETEDITOR_MCP_PID must be a positive process ID.");
            return Inspect(pid) ?? throw new IOException($"Pinned AE {pid} is unavailable. Recheck ASSETEDITOR_MCP_PID.");
        }
        var instances = Discover();
        var role = DefaultRole;
        var candidates = instances.Where(x => role == "local" ? x.Local && x.Role == "test" : x.Role == role).ToArray();
        if (candidates.Length == 1) return candidates[0];
        var reason = candidates.Length > 1 ? "Multiple instances" : "No matching instance";
        throw new IOException($"{reason} for {role}. Use ae_session list, then select, or set ASSETEDITOR_MCP_PID. Available: " +
            string.Join(", ", instances.Select(x => $"{x.ProcessId} ({x.Role})")));
    }
}
