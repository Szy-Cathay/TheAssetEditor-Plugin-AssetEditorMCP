using System.Diagnostics;

namespace AssetEditorMCP;

internal sealed class CallHistory
{
    internal sealed record Entry(DateTime Time, string? Client, string Tool, string Outcome, long Milliseconds);
    private readonly Queue<Entry> entries = new();

    // Only accessed on AE's dispatcher. No arguments, exception messages, results or secrets.
    internal void Record(string? client, string tool, string outcome, long started)
    {
        if (entries.Count == 50)
            entries.Dequeue();
        entries.Enqueue(new(DateTime.Now, client, tool, outcome, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    internal IEnumerable<Entry> Latest() => entries.Reverse();
}

internal sealed partial class EditorTools
{
    private sealed record Permission(string? Name, bool Ui, bool Write, bool Exchange, string? Folder, string Source);
    private Permission current = null!;
    private bool ui => current.Ui;
    private bool writes => current.Write;
    private string? exchange => current.Exchange ? current.Folder : null;

    // With individual grants a developer launch may narrow access, never bypass the key.
    private Permission ResolvePermission(string? clientKey)
    {
        var access = Access;
        var useLaunch = session.Overrides && !access.RequireClientKey;
        if (!useLaunch && !access.Enabled)
            throw new InvalidOperationException(
                "MCP access is off. In AssetEditor open Settings > Plugin settings > AssetEditorMCP, enable local clients and save.");
        var folder = access.ExchangeFolder?.Trim();
        if (!access.RequireClientKey)
        {
            if (clientKey != null)
                throw new InvalidOperationException("This AE instance uses shared access. Check the instance and individual access settings.");
            return useLaunch ? new(null, session.Ui, session.Write, true, session.Folder, "environment")
                : new(null, access.AllowUi, access.AllowWrite, true, folder, "settings");
        }

        const string denied = "A valid enabled client key is required. Check the AssetEditorMCP settings and reconnect.";
        if (clientKey is not { Length: 64 } || access.Clients == null)
            throw new UnauthorizedAccessException(denied);
        var hash = ClientGrant.Hash(clientKey);
        var matches = access.Clients.Where(c => c != null && c.KeyHash == hash).Take(2).ToArray();
        if (matches.Length != 1 || !matches[0].Enabled)
            throw new UnauthorizedAccessException(denied);
        var client = matches[0];
        return new(client.Name, access.AllowUi && client.AllowUi && (!session.Overrides || session.Ui),
            access.AllowWrite && client.AllowWrite && (!session.Overrides || session.Write),
            client.AllowExchange, session.Overrides ? session.Folder : folder, "client");
    }

    internal static string PublicName(string operation) =>
        operation != null && Tools.TryGetValue(operation, out var tool) ? tool.Name : "unknown";

    internal object Execute(Request r)
    {
        // The pipe listener dispatches one request at a time. Never cache a grant between calls.
        var started = Stopwatch.GetTimestamp();
        var outcome = "Denied";
        string? name = null;
        try
        {
            current = ResolvePermission(r.ClientKey);
            name = current.Name;
            Authorize(r.Tool);
            outcome = "Failed";
            var result = Dispatch(r);
            if (result is not Reply { Error: not null })
                outcome = "Succeeded";
            return result;
        }
        finally
        {
            current = null!;
            history.Record(name, PublicName(r.Tool), outcome, started);
        }
    }
}
