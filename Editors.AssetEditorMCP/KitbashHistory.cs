using System.ComponentModel;
using System.Runtime.CompilerServices;
using Shared.Core.ToolCreation;
using Shared.Core.Events;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private readonly ConditionalWeakTable<CommandManager, KitbashHistory> histories = new();
}

// AE exposes the current undo hint and scoped notifications, but no redo hint. Only replay
// a chain of our own observed undos, never a guessed native entry or a private stack.
internal sealed class KitbashHistory
{
    private sealed record Ticket(Guid Session, string Id, string Hint);
    private readonly CommandManager native;
    private readonly Stack<Ticket?> observed = new();
    private readonly Stack<Ticket> undone = new();
    private Ticket? applying;
    private Ticket? expectingUndo;
    private Ticket? expectingRedo;
    private Guid? owner;
    private Guid? editing;

    // AE raises HasUnsavedChanges on every mutating undo, even when back at the opening state.
    // Never guess about edits made in a panel, by another client, or across an intervening save.
    internal void WatchOpening(IEditorInterface tab, Guid session)
    {
        if (tab is not ISaveableEditor { HasUnsavedChanges: false } || tab is not INotifyPropertyChanged changes ||
            native.CanUndo() || native.CanRedo)
            return;
        owner = session;
        changes.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ISaveableEditor.HasUnsavedChanges) && editing != owner)
                owner = null;
        };
    }

    internal bool IsReverted(Guid session) => owner == session && observed.Count == 0 && !native.CanUndo() &&
        native.CanRedo && undone.TryPeek(out var last) && last.Session == session;


    internal KitbashHistory(CommandManager native, IEventHub events)
    {
        this.native = native;
        events.Register<CommandReplayFailedEvent>(this, _ =>
        {
            // A mismatched entry can have been discarded by the host without an undo event.
            owner = null;
            observed.Clear();
            applying = null;
            Invalidate();
        });
        events.Register<CommandStackChangedEvent>(this, e =>
        {
            var ticket = applying;
            applying = null;
            // Even a native command reusing our exact hint instance must occupy its own slot.
            observed.Push(ticket != null && ReferenceEquals(e.HintText, ticket.Hint) ? ticket : null);
            if (expectingRedo != null && ReferenceEquals(observed.Peek(), expectingRedo))
            {
                undone.Pop();
                expectingRedo = null;
            }
            else
                Invalidate();
        });
        events.Register<CommandStackUndoEvent>(this, _ =>
        {
            observed.TryPop(out var command);
            if (expectingUndo != null && ReferenceEquals(command, expectingUndo) && native.CanRedo)
            {
                undone.Push(expectingUndo);
                expectingUndo = null;
            }
            else
                Invalidate();
        });
    }

    private void Invalidate()
    {
        expectingUndo = expectingRedo = null;
        undone.Clear();
    }

    private static Guid Session(Request r) => r.SessionId is { } id && id != Guid.Empty ? id
        : throw new InvalidOperationException("Restart the matching AssetEditorMCP server to edit meshes.");

    internal void Apply(Request r, MeshEdit edit)
    {
        var ticket = new Ticket(Session(r), edit.UndoId, edit.HintText);
        editing = ticket.Session;
        try
        {
            edit.Execute();
            edit.Replayed = () => applying = ticket;
            applying = ticket;
            if (native.TryRegisterApplied(edit, true))
                return;
            edit.Undo();
            throw new InvalidOperationException("AssetEditor history is busy.");
        }
        catch { owner = null; throw; }
        finally { applying = null; editing = null; }
    }

    internal void Replay(Request r)
    {
        var session = Session(r);
        if (!native.CanRedo)
            undone.Clear(); // A non-undoable AE command can silently clear the redo stack.
        var redo = r.Tool == "meshRedo";
        if (redo)
        {
            if (!undone.TryPeek(out var ticket) || ticket.Session != session || ticket.Id != r.UndoId)
                throw new InvalidOperationException("Redo refused. No matching next undoId from this session. Inspect the scene.");
            expectingRedo = ticket;
        }
        else
        {
            if (!observed.TryPeek(out var ticket) || ticket == null || !ReferenceEquals(native.GetUndoHint(), ticket.Hint)
                || ticket.Session != session || ticket.Id != r.UndoId)
                throw new InvalidOperationException("Undo refused. The latest command is not this session's specified MCP edit.");
            expectingUndo = ticket;
        }
        editing = session;
        try
        {
            if (!(redo ? native.TryRedo() : native.TryUndo()))
                throw new InvalidOperationException("AssetEditor declined the history operation. Inspect the scene.");
        }
        catch { owner = null; throw; }
        finally
        {
            editing = null;
            // A missing or unexpected notification must never authorize a future redo.
            if (expectingUndo != null || expectingRedo != null)
                Invalidate();
        }
    }
}
