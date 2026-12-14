using System.Runtime.CompilerServices;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Never keep a closed editor (or its files) alive, or transfer ownership on re-selection.
    private sealed record OpenedTab(Guid SessionId, string[] FileIds);
    private readonly ConditionalWeakTable<IEditorInterface, OpenedTab> opened = new();

    private string[] FileIds(IEditorInterface tab) => tab is IHasOpenFiles files
        ? files.OpenFiles.Select(Id).Order(StringComparer.Ordinal).ToArray() : [];

    private object OpenTab(Request r, Func<IEditorInterface> create)
    {
        var previous = editors.GetAllEditors().ToHashSet(ReferenceEqualityComparer.Instance);
        var tab = create() ?? throw new InvalidOperationException("AE did not open a tab.");
        if (!previous.Contains(tab) && r.SessionId is { } sessionId && sessionId != Guid.Empty)
            opened.Add(tab, new(sessionId, FileIds(tab)));
        return TabInfo(tab);
    }

    private object OpenEditor(Request r)
    {
        var info = Editor(r.EditorId);
        if (!OpensWithoutFile(info))
            throw new InvalidOperationException("Only built-in Tools menu editors open without a file. Check ae_editor_capabilities or use ae_open_asset.");
        return OpenTab(r, () => editors.Create(info.Id));
    }

    private string? CloseBlock(IEditorInterface tab, Guid? sessionId)
    {
        if (!ui)
            return "UI access is required.";
        if (!opened.TryGetValue(tab, out var origin) || origin.SessionId != sessionId)
            return "This tab was not created by this MCP session.";
        if (tab is not ISaveableEditor tracked)
            return "AE does not report unsaved changes for this editor. Close it manually.";
        if (tracked.HasUnsavedChanges)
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
            canClose = reason == null, closeBlockReason = reason, canImport,
            canRequestImport = tab is IAcceptsImportedFile && ui && writes && canImport != false
        };
    }

    private object CloseTab(Request r)
    {
        if (!r.Confirm)
            throw new ArgumentException("Explicit confirm=true is required to close a tab.");
        var tab = Tab(r.TabId);
        if (CloseBlock(tab, r.SessionId) is { } reason)
            throw new InvalidOperationException(reason);

        var tabs = editors.GetAllEditors();
        var index = tabs.IndexOf(tab);
        var selected = tabs.ElementAtOrDefault(editors.GetCurrentEditor());
        editors.CloseTool(tab);
        if (tabs.Contains(tab))
            throw new InvalidOperationException("AE kept the tab open. Refresh ae_list_tabs.");
        opened.Remove(tab);
        // A visible WPF tab control normally updates the selection itself. Preserve an unrelated
        // active tab even when the host removed an earlier tab without adjusting the index.
        if (selected != null && tabs.Contains(selected))
            editors.SetEditorAsCurrent(selected);
        else if (tabs.Count != 0 && tabs.ElementAtOrDefault(editors.GetCurrentEditor()) == null)
            editors.SetEditorAsCurrent(tabs[Math.Min(index, tabs.Count - 1)]);
        var active = tabs.ElementAtOrDefault(editors.GetCurrentEditor());
        return new { r.TabId, closed = true, selectedTabId = active == null ? null : Id(active), remaining = tabs.Count };
    }
}
