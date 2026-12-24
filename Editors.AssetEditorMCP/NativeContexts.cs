using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Editors.Shared.Core.ImportExport.Importing;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.SceneNodes;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Events;
using Shared.Core.Misc;
using Shared.Core.PackFiles.Models;
using Shared.Core.ToolCreation;
using Shared.Ui.BaseDialogs.SelectionListDialog;
using Shared.Ui.Common.Timeline;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static object? Child(object? model, string name) =>
        model?.GetType().GetProperty(name,PublicInstance)?.GetValue(model);

    private static IEnumerable<object> Children(object? model,string property) =>
        Child(model,property) is IEnumerable rows ? rows.OfType<object>() : [];

    // Only traverse known AE models inside a window opened by this connection. Inactive
    // tabs in Settings and the two pin algorithms do not all have a live visual tree.
    private IEnumerable<(string Path,object Owner,string[] Names)> WindowPanels(Guid? sessionId)
    {
        if (nativeWindow is not { State:"open", Window.DataContext: { } model } d ||
            d.Session != sessionId) yield break;
        if (d.Type=="SettingsWindow")
        {
            foreach (var folder in Children(model,"StorageFolders"))
                yield return ("storage/"+Id(folder),folder,["OpenCommand","ClearCommand"]);
            if (Child(model,"PluginChanges") is {} changes)
                yield return ("changes",changes,["CancelCommand"]);
            if (Child(model,"PluginBrowser") is {} browser)
                yield return ("browser",browser,["RefreshCommand","OpenRepoCommand"]);
            if (Child(model,"PluginList") is {} list)
            {
                yield return ("installed",list,["RemoveSelectedCommand"]);
                foreach (var plugin in Children(list,"Plugins"))
                    yield return ("plugin/"+Id(plugin),plugin,["OpenFolderCommand","OpenHelpPageCommand"]);
            }
        }
        if (d.Type=="PinToolWindow")
        {
            if (Child(model,"PinMode") is {} pin)
                yield return ("pin",pin,["SetSelectionCommand"]);
            if (Child(model,"SkinWrapMode") is {} wrap)
                yield return ("wrap",wrap,["AddFromSelectionCommand","ClearSourceMeshesCommand"]);
        }
    }

    private object? ContextItem(Guid? sessionId, string id)
    {
        foreach (var (_,model,_) in WindowPanels(sessionId))
            foreach (var item in Children(model,"Items").Concat(Children(model,"Plugins")))
                if (Id(item)==id) return item;
        return null;
    }

    private IEnumerable<NativeEntry> AdditionalCommands(IEditorInterface? tab,Guid? sessionId)
    {
        if (tab == null)
        {
            yield return new("selection/open","OpenSelectionList","window",true,
                [new("items",typeof(string[]))],a =>
                {
                    var items = (string[])a[0]!;
                    if (items.Length is <1 or >500 || items.Any(string.IsNullOrWhiteSpace))
                        throw new ArgumentException("Use 1-500 nonempty items.");
                    SelectionListWindow.ShowDialog("MCP",items.Select(x =>
                        new SelectionListViewModel<string>.Item { ItemValue=x,DisplayName=x }));
                    return null;
                });
            foreach (var (path,owner,names) in WindowPanels(sessionId))
                foreach (var entry in ModelCommands(owner,"child/"+path,null).Where(c=>names.Contains(c.Name)))
                {
                    if (entry.Name!="RemoveSelectedCommand") { yield return entry; continue; }
                    yield return new(entry.Key,entry.Name,"binding",true,[new("plugin",typeof(string))],args =>
                    {
                        var item = Children(owner,"Plugins").Single(i=>Id(i)==(string)args[0]!);
                        if (Child(item,"Id") as string=="asset-editor-mcp") throw new ArgumentException("Cannot remove the executing server.");
                        owner.GetType().GetProperty("SelectedPlugin")!.SetValue(owner,item);
                        if (Child(owner,"CanRemoveSelected") is not true) throw new InvalidOperationException("Plugin cannot be removed.");
                        return entry.Run([null]);
                    },owner);
                }
            if (nativeWindow is not {State:"open",Window: {} dialog} window || window.Session!=sessionId) yield break;
            // TextInputWindow stores its value directly on the window and has no view model.
            var model=dialog.DataContext;
            if (model is SelectionListViewModel<string> selection)
                foreach (var name in new[]{"SelectAll","DeselectAll"})
                    yield return new("selection/"+name,name,"method",true,[],_ =>
                    {
                        if (name=="SelectAll") selection.SelectAll(); else selection.DeselectAll();
                        return new { selected=selection.ItemList.Where(i=>i.IsChecked.Value).Select(i=>i.ItemValue).ToArray() };
                    },model);
            if (window.Type=="MeshFitterWindow" && Child(model,"MeshBones") is {} bones)
                yield return new("meshFitter/selectBone","SelectMeshBone","method",true,[new("index",typeof(int))],a=>
                {
                    var index=(int)a[0]!;
                    var candidates=Children(bones,"PossibleValues").ToArray();
                    if ((uint)index>=candidates.Length) throw new ArgumentException("Invalid bone index.");
                    bones.GetType().GetProperty("SelectedItem")!.SetValue(bones,candidates[index]);
                    return new { index,count=candidates.Length };
                },model);
            if (model is ImporterCoreViewModel importer)
                yield return new("import/start","ImportAsync","method",true,[],_ =>
                {
                    if (importer.IsOperationActive || importer.SelectedImporter==null) throw new InvalidOperationException("Importer unavailable.");
                    window.Import = importer.ImportAsync();
                    return new { started=true,canCancel=importer.CancelImportCommand.CanExecute(null) };
                },model);
            if (window.Window is Shared.Ui.BaseDialogs.TextInputWindow input)
                yield return new("dialog/submit","SubmitName","dialog",true,[new("name",typeof(string))],args=>
                {
                    var name=(string)args[0]!;
                    Paths.Leaf(name);
                    input.TextValue=name;
                    input.DialogResult=true;
                    return new { submitted=name };
                },input);
            if (window.Type=="NewMetaDataEntryWindow")
                yield return new("dialog/submit","SubmitTag","dialog",true,[new("name",typeof(string))],args=>
                {
                    var name=(string)args[0]!;
                    if (!Children(model,"Items").Contains(name)) throw new ArgumentException("Use one of the listed metadata tags.");
                    model.GetType().GetProperty("SelectedItem")!.SetValue(model,name);
                    window.Window!.DialogResult=true;
                    return new { submitted=name };
                },model);
            yield break;
        }
        if (Kitbash(tab) is {} scene && Child(tab,"SceneNodeEditor") is {} inspector)
        {
            // Tree selection drives the inspector even for non-selectable scene roots.
            yield return new("scene/inspect","InspectSceneNode","method",true,[new("nodeId",typeof(string))],a =>
            {
                var node=scene.GetEnumeratorConditional(_=>true).Single(n=>Id(n)==(string)a[0]!);
                var eventType=tab.GetType().Assembly.GetType("Editors.KitbasherEditor.Events.SceneNodeSelectedEvent",true)!;
                var message=Activator.CreateInstance(eventType,new List<ISceneNode> { node });
                typeof(IEventHub).GetMethod(nameof(IEventHub.Publish))!.MakeGenericMethod(eventType)
                    .Invoke(scopes.GetRequiredService<IEventHub>(tab),[message]);
                return new { nodeId=Id(node),panel=Child(inspector,"CurrentEditor")?.GetType().Name };
            },inspector);
        }
        if (Kitbash(tab) is {} && Child(tab,"SceneNodeEditor") is {} sceneEditor &&
            Child(sceneEditor,"CurrentEditor") is {} current)
        {
            if (Child(current,"Mesh") is {} geometry)
                foreach (var e in ModelCommands(geometry,"mesh",tab).Where(e=>e.Name=="CopyPivotToAllMeshesCommand")) yield return e;
            if (current.GetType().Name=="MainEditableNodeViewModel")
                foreach (var e in ModelCommands(current,"mainNode",tab)
                    .Where(e=>e.Name is "CopyTexturesToOutputPack" or "ResetAttachmentPointListCommand")) yield return e;
        }
        foreach (var timeline in Timelines(tab))
        {
            if (timeline.ItemClickCommand is not {} cmd) continue;
            yield return new("timeline/"+Id(timeline)+"/click","ItemClickCommand","binding",true,
                [new("item",typeof(string))],args=>
                {
                    var item=timeline.ItemsSource!.OfType<ITimelineItem>().Single(i=>Id(i)==(string)args[0]!);
                    if (!cmd.CanExecute(item)) throw new InvalidOperationException("Timeline selection disabled.");
                    timeline.SelectedItem=item;
                    cmd.Execute(item);
                    return new { selected=Id(item) };
                },timeline);
        }
    }

    private IEnumerable<TimelineControl> Timelines(IEditorInterface tab)
    {
        if (Application.Current?.MainWindow is not {} window || editors.GetCurrentEditor()!=editors.GetAllEditors().IndexOf(tab)) yield break;
        var stack=new Stack<(DependencyObject,bool)>();
        stack.Push((window,false));
        while (stack.TryPop(out var pair))
        {
            var (view,inside)=pair;
            if (view is FrameworkElement element)
            {
                if (!element.IsVisible) continue;
                if (element.DataContext is IEditorInterface context) inside=ReferenceEquals(context,tab);
                if (inside && view is TimelineControl {ItemsSource:not null} control) yield return control;
            }
            if (view is not Visual && view is not System.Windows.Media.Media3D.Visual3D) continue;
            for (var i=0;i<VisualTreeHelper.GetChildrenCount(view);i++) stack.Push((VisualTreeHelper.GetChild(view,i),inside));
        }
    }

    private object NativeContext(Request r,IEditorInterface? tab)
    {
        if (tab==null)
        {
            var own=nativeWindow?.Session==r.SessionId ? nativeWindow : null;
            var model=own?.Window?.DataContext;
            return new {dialog=DialogState(r.SessionId),
                sourceMeshes=Children(Child(model,"SkinWrapMode"),"SourceMeshes").Select(Id).ToArray(),
                pinnedVertices=Children(Child(model,"PinMode"),"SelectedVertex").OfType<int>().ToArray(),
                meshBoneCount=Children(Child(model,"MeshBones"),"PossibleValues").Count(),
                panels=WindowPanels(r.SessionId).Select(p=>new {p.Path,id=Id(p.Owner),label=Child(p.Owner,"Name"),
                    key=Child(p.Owner,"Id"),clearable=Child(p.Owner,"CanClear"),
                    items=Children(p.Owner,"Items").Concat(Children(p.Owner,"Plugins")).Take(500)
                        .Select(i=>new {itemId=Id(i),name=Child(i,"Name")??Child(i,"Text"),key=Child(i,"Id")??Child(Child(i,"Plugin"),"Id")}).ToArray()}).ToArray(),
                tags=own?.Type=="NewMetaDataEntryWindow" ? Children(model,"Items").OfType<string>().ToArray():null,
                importActive=(model as ImporterCoreViewModel)?.IsOperationActive,
                importTask=own?.Import?.Status.ToString(),importError=own?.Import?.Exception?.GetBaseException().Message };
        }
        var scene=HasCamera(Registration(tab)?.Id.Value) ? scopes.GetRequiredService<SceneManager>(tab) : null;
        var nodes=scene?.GetEnumeratorConditional(_=>true).Skip(r.Offset).Take(r.Limit+1).ToArray();
        return new {r.TabId,items=nodes?.Take(r.Limit).Select(n=>new {nodeId=Id(n),n.Name,type=n.GetType().Name,
            parentId=n.Parent==null?null:Id(n.Parent),selectable=n is ISelectable,mesh=n is Rmv2MeshNode,
            vertices=(n as Rmv2MeshNode)?.Geometry.VertexCount()}).ToArray(),
            nextOffset=nodes?.Length>r.Limit?r.Offset+r.Limit:(int?)null,
            timelines=Timelines(tab).Select(t=>new {id=Id(t),items=t.ItemsSource!.OfType<ITimelineItem>().Skip(r.Offset).Take(r.Limit)
                .Select(i=>new {item=Id(i),type=i.GetType().Name}).ToArray()}).ToArray()};
    }

    private object? OpenImport(IServiceProvider provider, IPackFileContainer container, string path, string? folder, string file)
    {
        var input=Paths.Exchange(folder,file,false);
        if (path.Length>0) path=Paths.Asset(path);
        if (container!=packs.GetEditablePack() || container.IsReadOnly) throw new InvalidOperationException("Use the editable pack.");
        var window=provider.GetRequiredService<IAbstractFormFactory<ImportWindow>>().Create();
        var model=(ImporterCoreViewModel)window.DataContext;
        model.Initialize(container,path,input);
        if (model.SelectedImporter==null) throw new InvalidOperationException("No AE importer for this exchange file.");
        return window.ShowDialog();
    }
}
