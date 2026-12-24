using System.Runtime.CompilerServices;
using Shared.Core.ToolCreation;
using Shared.Core.Events;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Never keep a closed editor (or its files) alive, or transfer ownership on re-selection.
    private sealed record OpenedTab(Guid SessionId, string[] FileIds, string? OriginalVfx);
    private readonly ConditionalWeakTable<IEditorInterface, OpenedTab> opened = new();

    private string[] FileIds(IEditorInterface tab) => tab is IHasOpenFiles files
        ? files.OpenFiles.Select(Id).Order(StringComparer.Ordinal).ToArray() : [];

    private object OpenTab(Request r, Func<IEditorInterface> create)
    {
        var previous = editors.GetAllEditors().ToHashSet(ReferenceEqualityComparer.Instance);
        var tab = create() ?? throw new InvalidOperationException("AE did not open a tab.");
        if (!previous.Contains(tab) && r.SessionId is { } sessionId && sessionId != Guid.Empty)
        {
            var vfx = Registration(tab)?.Id.Value == "Vfx_Editor" && tab is IFileEditor { CurrentFile: { } source }
                ? AssetData.Hash(AssetData.Read(source)) : null;
            opened.Add(tab, new(sessionId, FileIds(tab), vfx));
            if (Kitbash(tab) != null)
                histories.GetValue(scopes.GetRequiredService<CommandManager>(tab),
                    native => new KitbashHistory(native, scopes.GetRequiredService<IEventHub>(tab))).WatchOpening(tab, sessionId);
        }
        return TabInfo(tab);
    }

    private object OpenEditor(Request r)
    {
        var info = Editor(r.EditorId);
        if (!OpensWithoutFile(info))
            throw new InvalidOperationException("Only built-in Tools menu editors open without a file. Check ae_editor_capabilities or use ae_open_asset.");
        return OpenTab(r, () => editors.Create(info.Id));
    }

    private bool Reverted(IEditorInterface tab, Guid? sessionId)
    {
        if (!writes || sessionId is not Guid id || tab is not ISaveableEditor { HasUnsavedChanges: true } ||
            !opened.TryGetValue(tab,out var origin) || origin.SessionId != id) return false;
        // VFX marks Undo as a new edit. Only accept the exact opening bytes with an unchanged backing file.
        if (origin.OriginalVfx is { } sha && tab is IFileEditor { CurrentFile: { } file })
        {
            try { return AssetData.Hash(AssetData.Read(file)) == sha &&
                AssetData.Hash(EditorBytes(tab,"Vfx_Editor","")) == sha; }
            catch { return false; }
        }
        return Kitbash(tab) != null && histories.TryGetValue(scopes.GetRequiredService<CommandManager>(tab), out var tracked) &&
            tracked.IsReverted(id);
    }

    private string? CloseBlock(IEditorInterface tab, Guid? sessionId, bool allowUntracked = false, bool closeReverted = false)
    {
        if (!ui)
            return "UI access is required.";
        if (!opened.TryGetValue(tab, out var origin) || origin.SessionId != sessionId)
            return "This tab was not created by this MCP session.";
        if (tab is not ISaveableEditor && (!allowUntracked || !writes))
            return "AE does not report unsaved changes for this editor. Review before explicitly allowing untracked close with write access.";
        if (tab is ISaveableEditor { HasUnsavedChanges: true } && !(closeReverted && Reverted(tab, sessionId)))
            return "Tab has unsaved changes. Finish editing in AE first.";
        if (!origin.FileIds.SequenceEqual(FileIds(tab)))
            return "The files in this tab have changed since it was opened. Close it manually.";
        return null;
    }

    private object EditorState(Request r)
    {
        var tab = Tab(r.TabId);
        if ((r.PackId == null) != (r.Path == null))
            throw new ArgumentException("Provide both packId and path to check import compatibility.");
        bool? canImport = null;
        if (r.PackId != null)
        {
            var file = FileInPack(r);
            canImport = tab is IAcceptsImportedFile target && target.CanImport(file);
        }
        var reason = CloseBlock(tab, r.SessionId);
        return new
        {
            tab = TabInfo(tab),
            ownedBySession = opened.TryGetValue(tab, out var origin) && origin.SessionId == r.SessionId,
            canCloseReverted = tab is ISaveableEditor { HasUnsavedChanges: true } && CloseBlock(tab, r.SessionId, closeReverted: true) == null,
            canClose = reason == null, canCloseUntracked = tab is not ISaveableEditor && CloseBlock(tab, r.SessionId, true) == null, closeBlockReason = reason, canImport,
            canRequestImport = tab is IAcceptsImportedFile && ui && writes && canImport != false
        };
    }

    private object CloseTab(Request r)
    {
        if (!r.Confirm)
            throw new ArgumentException("Explicit confirm=true is required to close a tab.");
        var tab = Tab(r.TabId);
        if (CloseBlock(tab, r.SessionId, r.AllowUntracked, r.CloseReverted) is { } reason)
            throw new InvalidOperationException(reason);

        var tabs = editors.GetAllEditors();
        var index = tabs.IndexOf(tab);
        var selected = tabs.ElementAtOrDefault(editors.GetCurrentEditor());
        var reverted = tab as ISaveableEditor;
        var closingReverted = reverted?.HasUnsavedChanges == true;
        try
        {
            if (closingReverted) reverted!.HasUnsavedChanges = false;
            editors.CloseTool(tab);
            if (tabs.Contains(tab))
                throw new InvalidOperationException("AE kept the tab open. Refresh ae_list_tabs.");
        }
        finally
        {
            if (closingReverted && tabs.Contains(tab)) reverted!.HasUnsavedChanges = true;
        }
        opened.Remove(tab);
        // A visible WPF tab control normally updates the selection itself. Preserve an unrelated
        // active tab even when the host removed an earlier tab without adjusting the index.
        if (selected != null && tabs.Contains(selected))
            editors.SetEditorAsCurrent(selected);
        else if (tabs.Count != 0 && tabs.ElementAtOrDefault(editors.GetCurrentEditor()) == null)
            editors.SetEditorAsCurrent(tabs[Math.Min(index, tabs.Count - 1)]);
        var active = tabs.ElementAtOrDefault(editors.GetCurrentEditor());
        return new { r.TabId, closed = true, closingReverted, selectedTabId = active == null ? null : Id(active), remaining = tabs.Count };
    }
}
