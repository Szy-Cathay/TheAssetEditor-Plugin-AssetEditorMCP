using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // All access is on Listener's serialized dispatcher, after authorization. No keys or owner IDs are returned.
    private sealed record Reservation(Guid Owner, string Scope, string? Id, long Start, int Seconds, DiskReservation? Disk);
    // The name contains no user paths. A kernel handle disappears even after an AE crash.
    private sealed class DiskReservation : IDisposable
    {
        private readonly object gate = new();
        private readonly Timer expiry;
        private readonly Guid owner;
        private readonly long start;
        private readonly int seconds;
        private EventWaitHandle? marker;
        internal readonly string Name;

        internal DiskReservation(string name, Guid owner, int seconds)
        {
            Name = name;
            this.owner = owner;
            this.seconds = seconds;
            start = Stopwatch.GetTimestamp();
            marker = Take(name);
            expiry = new(_ => Expire(), null, 1000, 1000);
        }

        internal static EventWaitHandle Take(string name)
        {
            var handle = new EventWaitHandle(true, EventResetMode.ManualReset, name, out var created);
            if (created) return handle;
            handle.Dispose();
            throw Conflict();
        }

        private void Expire()
        {
            lock (gate)
            {
                if (Stopwatch.GetElapsedTime(start).TotalSeconds >= seconds || !Connected(owner)) Dispose();
            }
        }

        internal EventWaitHandle Retain()
        {
            lock (gate)
            {
                if (marker == null) throw Conflict();
                // A running operation must hold the resource even past its reservation deadline.
                return EventWaitHandle.OpenExisting(Name);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                expiry.Dispose();
                marker?.Dispose();
                marker = null;
            }
        }
    }

    private static string? DiskName(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return null;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();
        return $@"Local\{Protocol.Prefix}edit.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))}";
    }
    private readonly List<Reservation> reservations = [];

    private static bool Connected(Guid owner) => Protocol.Signalled(Protocol.ClientMarker(owner));

    private void PruneReservations()
    {
        reservations.RemoveAll(x =>
        {
            var stale = Stopwatch.GetElapsedTime(x.Start).TotalSeconds >= x.Seconds ||
                !Connected(x.Owner) || (x.Scope == "tab" && !editors.GetAllEditors().Any(t => Id(t) == x.Id)) ||
                (x.Scope == "pack" && !packs.GetActiveGamePackFileContainers().Any(p => Id(p) == x.Id));
            if (stale) x.Disk?.Dispose();
            return stale;
        });
    }

    private object SessionAction(Request r)
    {
        PruneReservations();
        if (r.SessionId is not { } owner || owner == Guid.Empty)
            throw new InvalidOperationException("A client session is required.");
        if (r.Query == "locks")
            return new { reservations = reservations.Select(x => new
            {
                x.Scope, x.Id, ownedBySession = x.Owner == owner,
                secondsLeft = Math.Max(0, x.Seconds - (int)Stopwatch.GetElapsedTime(x.Start).TotalSeconds)
            }).ToArray() };
        if (r.Query is not ("reserve" or "release") || (r.TabId != null && r.PackId != null))
            throw new ArgumentException("Use reserve or release with one tabId, one packId, or neither for the whole editor.");
        if (r.Query == "reserve" && !writes) throw new UnauthorizedAccessException("Write access is required to reserve edits.");
        if (!Connected(owner)) throw new InvalidOperationException("Reconnect using a session-aware MCP server.");
        var scope = r.TabId != null ? "tab" : r.PackId != null ? "pack" : "editor";
        var id = r.TabId ?? r.PackId;
        var mine = reservations.Find(x => x.Owner == owner && x.Scope == scope && x.Id == id);
        if (r.Query == "release")
        {
            if (mine == null) throw new InvalidOperationException("No matching reservation owned by this MCP session.");
            if (r.Confirm)
            {
                reservations.Remove(mine);
                mine.Disk?.Dispose();
            }
            return new { applied = r.Confirm, scope, id };
        }
        if (r.Limit is < 15 or > 600) throw new ArgumentException("seconds must be 15-600.");
        var disk = r.PackId == null ? null : DiskName(Editable(r.PackId).SystemFilePath);
        if (r.TabId != null)
        {
            if (!ui) throw new UnauthorizedAccessException("UI access is required to reserve a tab.");
            CheckTabOwner(r);
        }
        if (reservations.Any(x => x.Owner != owner && (scope == "editor" || x.Scope == "editor" ||
            (scope == x.Scope && id == x.Id)))) throw Conflict();
        if (r.Confirm)
        {
            if (mine != null)
            {
                reservations.Remove(mine);
                mine.Disk?.Dispose();
            }
            var handle = disk == null ? null : new DiskReservation(disk, owner, r.Limit);
            reservations.Add(new(owner, scope, id, Stopwatch.GetTimestamp(), r.Limit, handle));
        }
        return new { applied = r.Confirm, scope, id, seconds = r.Limit };
    }

    private static InvalidOperationException Conflict() =>
        new("Another MCP session reserved this resource. Check ae_session locks and retry only after release or expiry.");

    private void CheckTabOwner(Request r)
    {
        if (opened.TryGetValue(Tab(r.TabId), out var origin) && origin.SessionId != r.SessionId && Connected(origin.SessionId))
            throw new InvalidOperationException("This tab belongs to another active MCP session. Use a tab created by this MCP session.");
    }

    private IDisposable? CheckReservations(Request r)
    {
        if (r.Tool is "session" or "nativeList" or "controls" or "viewport" or "gitPanel" or "exchangePrepare" ||
            Tools[r.Tool].Requires == Grant.Read) return null;
        // A borrowed tab can be inspected, never silently edited by another live client.
        if (r.TabId != null && r.Tool is not ("closeTab" or "select")) CheckTabOwner(r);

        PruneReservations();
        foreach (var item in reservations)
        {
            if (item.Owner == r.SessionId) continue;
            if (item.Scope == "editor") throw Conflict();
            // Commands can affect multiple tabs/packs including IDs in nested parameters.
            if (r.Tool is "nativeCall" or "openProject" or "projectAction" or "packAction" or "create" or "load")
                throw Conflict();
            if (item.Scope == "tab")
            {
                if (item.Id == r.TabId) throw Conflict();
            }
            else if (r.Tool is "gitAction" || item.Id == r.PackId || item.Id == r.TargetPackId ||
                     r.Steps?.Any(s => s.PackId == item.Id) == true ||
                     (r.Project?.Files?.Any(f => f.PackId == item.Id) == true))
                throw Conflict();
        }
        // Protect the same on-disk pack or project in different AE processes, including legacy clients.
        string? path = null;
        if (r.Tool is "openProject" or "projectAction" && r.Path != null && r.Confirm) path = r.Path;
        else if (r.Tool is "nativeCall" or "gitAction" or "projectAction" or "packAction")
            path = packs.GetEditablePack()?.SystemFilePath;
        else if (Tools[r.Tool].Requires.HasFlag(Grant.Write) && (r.TargetPackId ?? r.PackId) is { } target)
        {
            var pack = packs.GetActiveGamePackFileContainers().FirstOrDefault(p => Id(p) == target);
            if (pack is { IsCaPackFile: false, IsReadOnly: false }) path = pack.SystemFilePath;
        }
        if (DiskName(path) is not { } name) return null;
        var held = reservations.Find(x => x.Owner == r.SessionId && x.Disk?.Name == name);
        return held?.Disk?.Retain() ?? DiskReservation.Take(name);
    }
}
