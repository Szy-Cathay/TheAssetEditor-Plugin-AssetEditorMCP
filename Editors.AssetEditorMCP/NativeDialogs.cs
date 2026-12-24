using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed class DialogCall(Guid session,string type,IEditorInterface? editor)
    {
        public IEditorInterface? Editor { get; set; } = editor;
        public Guid Session { get; } = session;
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string Type { get; } = type;
        public string State { get; set; } = "queued";
        public Task? Import { get; set; }
        public Window? Window { get; set; }
        public string? Error { get; set; }
    }

    private DialogCall? nativeWindow;

    private static string? DialogType(NativeEntry entry) => (entry.Kind,entry.Name) switch
    {
        ("service","OpenAboutWindowCommand") => "AboutWindow",
        ("service","OpenSettingsDialogCommand") => "SettingsWindow",
        ("service","OpenNewAudioProjectWindowCommand") => "NewAudioProjectWindow",
        ("service","OpenAudioProjectConverterWindowCommand") => "AudioProjectConverterWindow",
        ("service","OpenAudioProjectMergerWindowCommand") => "AudioProjectMergerWindow",
        ("service","OpenDialogueEventMergerWindowCommand") => "DialogueEventMergerWindow",
        ("service","CreateNewProjectCommand") => "NewPackFileWindow",
        ("service","OpenRenderSettingsWindowCommand") => "RenderSettingsWindow",
        ("service","OpenPhotoStudioCommand") => "PhotoStudioWindow",
        ("service","OpenPinToolCommand") => "PinToolWindow",
        ("service","OpenVertexDebuggerCommand") => "VertexDebuggerWindow",
        ("service","OpenMeshFitterToolCommand") => "MeshFitterWindow",
        ("service","OpenReriggingToolCommand") => "ReRiggingWindow",
        ("service","DisplayExportFileToolCommand") => "ExportWindow",
        ("service","SaveAsCommand") when entry.Key.Contains(".KitbasherEditor.") => "SaveDialogWindow",
        ("binding","ShowBoneMappingWindowCommand") => "BoneMappingWindow",
        ("binding","ShowSaveSettingsCommand") => "SaveWindow",
        ("window","OpenSelectionList") => "SelectionListWindow",
        ("service","OpenUpdaterWindowCommand") => "UpdaterWindow",
        ("service","CreateEmptyWarhammer3AnimSetFileCommand" or "RenameSelectedFileCommand") => "TextInputWindow",
        ("service","NewEntryCommand") => "NewMetaDataEntryWindow",
        ("service","DisplayImportFileToolCommand") => "ImportWindow",
        ("editor","CreateWindow") => "Window",
        _ => null
    };

    private object? DialogState(Guid? sessionId) =>
        nativeWindow is { } d && d.Session == sessionId ? new { d.Id,d.Type,d.State,d.Error } : null;

    private object DispatchWindow(Request r, NativeEntry entry, object?[] args, string windowType, IEditorInterface? tab)
    {
        if (Application.Current?.MainWindow == null || r.SessionId is not Guid sessionId || sessionId == Guid.Empty)
            throw new InvalidOperationException("A running AE window and session are required.");
        if (nativeWindow?.State is "queued" or "opening" or "open")
            throw new InvalidOperationException("Finish the pending native dialog first.");

        // ShowDialog pumps AE's dispatcher until the window closes. Do not keep the listener's
        // request lock during that nested loop. Only explicitly listed window launchers use this path.
        var call = new DialogCall(sessionId,windowType,tab);
        nativeWindow = call;
        var app = Application.Current;
        var dispatcher = app.Dispatcher;
        dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(() =>
        {
            try
            {
                var grant = ResolvePermission(r.ClientKey);
                if (!grant.Write || !grant.Ui || !grant.Exchange) throw new UnauthorizedAccessException();
                var before = app.Windows.OfType<Window>().ToHashSet();
                if (before.Any(w => w.GetType().Name == windowType && w.IsVisible))
                    throw new InvalidOperationException("An existing instance of this window is already open.");
                call.State = "opening";
                void AttachNewWindow()
                {
                    if (call.State != "opening") return;
                    var created = app.Windows.OfType<Window>().Where(w => w != app.MainWindow && !before.Contains(w) &&
                        w.IsVisible && (windowType!="Window" || w.DataContext is IEditorInterface) && w.GetType().Name == windowType && w.Dispatcher == dispatcher).Take(2).ToArray();
                    if (created.Length != 1) return;
                    call.Window = created[0];
                    call.State = "open";
                    created[0].Closed += (_,_) =>
                    {
                        call.State = "closed";
                        call.Window = null;
                        call.Editor = null;
                    };
                }
                // A modal runs a nested dispatcher. A modeless window is available when Execute returns.
                dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(AttachNewWindow));
                entry.Run(args);
                AttachNewWindow();
                if (call.State == "opening")
                    throw new InvalidOperationException("The command did not open the expected window. Check its prerequisites.");
            }
            catch (Exception error)
            {
                call.State = "failed";
                call.Error = (error as TargetInvocationException)?.InnerException?.Message ?? error.Message;
            }
            finally { if (call.State != "open") { call.Window = null; call.Editor = null; } }
        }));
        return new { queued = true, id = entry.Key, dialogId = call.Id, windowType };
    }
}
