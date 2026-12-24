using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Selection;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Events;
using Shared.Core.PackFiles.Models;
using Shared.Core.Plugins;
using Shared.Core.ToolCreation;
using Shared.Ui.BaseDialogs.PackFileTree;
using Shared.Ui.BaseDialogs.PackFileTree.ContextMenu;
using Shared.Ui.BaseDialogs.PackFileTree.ContextMenu.Commands;
using HistoryManager = Shared.Core.Events.CommandManager;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record NativeArg(string Name, Type Type, bool Optional = false, object? Default = null);
    private sealed record NativeEntry(string Key, string Name, string Kind, bool Interactive, NativeArg[] Args,
        Func<object?[],object?> Run, object? Owner = null);
    private static object? MainModel => Application.Current?.MainWindow?.DataContext;
    private static readonly BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;
    private static readonly Lazy<Dictionary<string,HashSet<string>>> BoundMethods = new(() =>
    {
        using var input = typeof(EditorTools).Assembly.GetManifestResourceStream("NativeBindings.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,HashSet<string>>>(input,Protocol.Json)!;
    });
    private readonly Dictionary<Assembly,Type[]> commandTypes = new();

    // No client-selected assembly, CLR method, constructor or private member. Only AE registrations
    // and the command properties of the actual model attached to the requested panel are eligible.
    private IEnumerable<NativeEntry> NativeEntries(IEditorInterface? tab, string path, Guid? sessionId)
    {
        if (path.Length == 0)
        {
            if (tab == null)
            {
                if (nativeWindow is { Window: { IsVisible:true } dialog } pending && pending.Session == sessionId)
                    yield return new($"dialog/{pending.Id}/close","CloseOwnedDialog","dialog",true,[],
                        _ => { dialog.Close(); return new { closed = !dialog.IsVisible }; },dialog);
                var menus = scopes.GetRequiredServiceRootScope<MainMenuRegistry>();
                foreach (var menu in menus.Menus)
                    foreach (var entry in menus.Get(menu).Select((item,i) => (item,i)))
                    {
                        var item = entry.item;
                        yield return new($"menu/{menu}/{entry.i}/{item.LanguageKey}",item.CommandType.Name,"menu",true,[],
                            _ => { item.Execute(scopes.GetRequiredServiceRootScope<IUiCommandFactory>()); return null; });
                    }
                var contexts = scopes.GetRequiredServiceRootScope<PackFileContextMenuRegistry>();
                foreach (var mode in Enum.GetValues<ContextMenuType>())
                    foreach (var entry in contexts.Get(mode).Select((item,i) => (item,i)))
                    {
                        var item = entry.item;
                        var key = $"tree/{mode}/{entry.i}/{item.CommandType.Name}";
                        yield return new(key,item.CommandType.Name,"tree",item.CommandType.Name is not ("ExpandNodeCommand" or "CollapseNodeCommand"),
                            [new("packId",typeof(string)),new("path",typeof(string),true,"")],
                            args => RunTreeCommand(item,(string)args[0]!, (string)args[1]!));
                    }
                foreach (var template in services.GetServices<NewFileTemplate>())
                    yield return new($"template/{template.PluginId}/{template.LanguageKey}",template.LanguageKey,"template",false,
                        [new("packId",typeof(string)),new("path",typeof(string))],args =>
                        {
                            var name = Paths.Asset((string)args[1]!);
                            if (!name.EndsWith(template.Extension,StringComparison.OrdinalIgnoreCase)) name += template.Extension;
                            return Write(new("write",(string)args[0]!,name),template.CreateContent());
                        });
                if (MainModel is { } model)
                {
                    foreach (var item in ModelCommands(model,"main",null)) yield return item;
                    foreach (var name in new[]{"MenuBar","FileTree"})
                        if (model.GetType().GetProperty(name)?.GetValue(model) is { } child)
                            foreach (var item in ModelCommands(child,name,null)) yield return item;
                }
            }
            else
            {
                foreach (var item in ModelCommands(tab,"panel",tab)) yield return item;
                var history = scopes.GetRequiredService<HistoryManager>(tab);
                yield return new("history/undo","Undo","history",false,[],_ => history.TryUndo());
                yield return new("history/redo","Redo","history",false,[],_ => history.TryRedo());
            }

            foreach (var item in AdditionalCommands(tab,sessionId)) yield return item;
            foreach (var item in EditorServiceEntries(tab)) yield return item;
            foreach (var item in ServiceCommands(tab)) yield return item;
            if (tab != null || nativeWindow?.Session == sessionId)
                foreach (var model in AttachedModels(tab))
                    foreach (var item in ModelCommands(model,"view/"+Id(model),tab ?? nativeWindow?.Editor)) yield return item;
        }
        else
        {
            if (tab == null) throw new ArgumentException("Use a tabId with a panel path.");
            var (editor,bindings) = PanelFor(tab);
            var parent = ResolvePanel(tab,editor,bindings,path);
            foreach (var item in ModelCommands(parent,"panel",tab)) yield return item;
        }
    }

    // Data contexts attached to the selected editor and AE-owned dialogs. Never create a view
    // just to inspect it, or expose controls from inactive documents as part of the current tab.
    private IEnumerable<object> AttachedModels(IEditorInterface? tab)
    {
        if (Application.Current is not { } app || app.MainWindow == null) yield break;
        if (tab != null && editors.GetCurrentEditor() != editors.GetAllEditors().IndexOf(tab)) yield break;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        if (tab != null) seen.Add(tab);
        foreach (Window window in app.Windows)
        {
            if (!window.IsVisible || window != (tab == null ? nativeWindow?.Window : app.MainWindow)) continue;
            var pending = new Stack<(DependencyObject View,bool Inside)>();
            pending.Push((window,tab == null));
            while (pending.TryPop(out var currentView))
            {
                var (view,inside) = currentView;
                if (view is FrameworkElement element)
                {
                    if (!element.IsVisible) continue;
                    var model = element.DataContext;
                    if (model is IEditorInterface) inside = model == tab;
                    if (inside && model != null && seen.Add(model) && !model.GetType().IsValueType &&
                        (PanelObject(model) || model.GetType().Assembly == MainModel?.GetType().Assembly) &&
                        model is not IList && model is not string)
                        yield return model;
                }
                if (view is not Visual && view is not System.Windows.Media.Media3D.Visual3D) continue;
                for (var i = VisualTreeHelper.GetChildrenCount(view)-1; i >= 0; i--)
                    pending.Push((VisualTreeHelper.GetChild(view,i),inside));
            }
        }
    }

    private TreeNode TreeTarget(string packId,string path)
    {
        var model = MainModel;
        var tree = model?.GetType().GetProperty("FileTree")?.GetValue(model) as PackFileBrowserViewModel
            ?? throw new InvalidOperationException("AE file tree is not available.");
        var pack = Pack(packId);
        TreeNode node = tree.Files.SingleOrDefault(n => n.Owner == pack) ?? throw new ArgumentException("Pack not in file tree.");
        if (path.Length > 0)
            foreach (var part in Paths.Asset(path).Split('\\'))
                node = node.Children.SingleOrDefault(n => n.Name.Equals(part,StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException("Node not in AE file tree.");
        return node;
    }

    private object RunTreeCommand(PackFileContextMenuItemRegistration item,string packId,string path)
    {
        var node = TreeTarget(packId,path);
        var command = item.Factory?.Invoke(scopes.MainScope) ?? (IContextMenuCommand)scopes.MainScope.GetRequiredService(item.CommandType);
        if (!command.ShouldAdd(node) || !command.IsEnabled(node))
            throw new InvalidOperationException("Context menu command is unavailable for this node.");
        command.Configure(node);
        command.Execute();
        return new { node.Name, node.IsNodeExpanded };
    }

    private IEnumerable<NativeEntry> ModelCommands(object model,string prefix,IEditorInterface? tab)
    {
        foreach (var prop in model.GetType().GetProperties(PublicInstance).Where(p =>
            p.GetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0 && typeof(ICommand).IsAssignableFrom(p.PropertyType)))
        {
            if (model.GetType().Name=="UpdaterViewModel" && prop.Name=="UpdateCommand") continue;
            if (model.GetType().Name=="PluginListViewModel" && prop.Name=="RemoveSelectedCommand" && !prefix.StartsWith("child/")) continue;
            // The stock menu's Extract hard-codes a destination. Use an exchange output instead.
            if (prop.Name == "TouchedFileRecorderExtractCommand")
            {
                yield return new($"{prefix}/{prop.Name}",prop.Name,"recorder",false,[new("fileName",typeof(string))],
                    a => ExtractTouched((string)a[0]!));
                continue;
            }
            var interactive = prop.Name is not ("TogglePackFileExplorerCommand" or "TouchedFileRecorderStartCommand" or
                "TouchedFileRecorderPrintCommand" or "TouchedFileRecorderStopCommand" or "PrintScopeCommand");
            var generic = prop.PropertyType.GetInterfaces().Append(prop.PropertyType)
                .FirstOrDefault(t => t.IsGenericType && t.Name is "IRelayCommand`1" or "IAsyncRelayCommand`1");
            var arg = generic?.GetGenericArguments()[0] ?? typeof(object);
            yield return new($"{prefix}/{prop.Name}",prop.Name,"binding",interactive,[new("parameter",arg,true)],
                args =>
                {
                    if (prop.GetValue(model) is not ICommand cmd || !cmd.CanExecute(args[0]))
                        throw new InvalidOperationException("Command disabled for the current selection.");
                    cmd.Execute(args[0]);
                    return null;
                },model);
        }
        if (tab != null)
        {
            var (editor,_) = PanelFor(tab);
            var direct = Methods(editor,model).ToHashSet();
            var bindings = BoundMethods.Value[editor];
            foreach (var group in model.GetType().GetMethods(PublicInstance)
                .Where(m => !m.ContainsGenericParameters && !m.IsSpecialName && (bindings.Contains(m.Name) || direct.Contains(m.Name)) &&
                    (m.ReturnType == typeof(void) || m.ReturnType == typeof(Task)) && m.GetParameters().All(p => !p.ParameterType.IsByRef))
                .GroupBy(m => m.Name))
            {
                var index = 0;
                foreach (var method in group.OrderBy(m => m.GetParameters().Length).ThenBy(m => m.ToString(),StringComparer.Ordinal))
                {
                    var suffix = index == 0 ? "" : "/"+index;
                    index++;
                    var args = method.GetParameters().Select(p => new NativeArg(p.Name!,p.ParameterType,p.HasDefaultValue,
                        p.HasDefaultValue ? p.DefaultValue : null)).ToArray();
                    yield return new($"{prefix}/@{method.Name}{suffix}",method.Name,"method",true,args,
                        values => { method.Invoke(model,values); return null; },model);
                }
            }
        }
    }

    private object ExtractTouched(string fileName)
    {
        var path = Paths.Exchange(exchange,fileName,true);
        if (!path.EndsWith(".pack",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Use a new .pack filename.");
        Paths.Local(path+"_temp");
        if (Path.Exists(path+"_temp") || packs.IsPackFileLoaded(path)) throw new IOException("Output is already in use.");
        var type = MainModel!.GetType().Assembly.GetType("AssetEditor.Services.TouchedFilesRecorder",true)!;
        type.GetMethod("ExtractFilesToPack",[typeof(string)])!.Invoke(services.GetRequiredService(type),[path]);
        return new { path, sha256 = DiskHash(path) };
    }

    private IEnumerable<NativeEntry> ServiceCommands(IEditorInterface? tab)
    {
        var provider = tab == null ? scopes.MainScope : scopes.GetRequiredService<IServiceProvider>(tab);
        var registered = provider.GetRequiredService<IServiceProviderIsService>();
        var assembly = tab?.GetType().Assembly ?? MainModel?.GetType().Assembly;
        var assemblies = tab == null
            ? catalog.Plugins.Where(p => p.Source == PluginSource.BuiltIn && p.Status == PluginStatus.Loaded && p.Editors.Count == 0)
                .Select(p => p.Assembly).Append(assembly).Append(typeof(IAeCommand).Assembly)
            : [assembly,typeof(IAeCommand).Assembly,typeof(Editors.Shared.Core.Common.SceneObject).Assembly];
        if (tab != null && HasCamera(Registration(tab)?.Id.Value))
            assemblies = assemblies.Append(typeof(SceneManager).Assembly);
        foreach (var source in assemblies.OfType<Assembly>().Distinct())
        {
            if (!commandTypes.TryGetValue(source,out var types))
            {
                try { types = source.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.OfType<Type>().ToArray(); }
                commandTypes[source] = types = types.Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters &&
                    typeof(IAeCommand).IsAssignableFrom(t) && !typeof(IContextMenuCommand).IsAssignableFrom(t)).ToArray();
            }
            foreach (var type in types.Where(registered.IsService))
            {
                // Use the fixed help/menu targets instead of accepting an executable path.
                if (type.Name is "OpenWebpageCommand" or "OpenEditorCommand") continue;
                var configs = type.GetMethods(PublicInstance).Where(m => m.Name == "Configure" && !m.ContainsGenericParameters)
                    .OrderBy(m => m.ToString(),StringComparer.Ordinal).ToArray();
                for (var i=0; i<Math.Max(1,configs.Length); i++)
                {
                    var config = configs.ElementAtOrDefault(i);
                    var args = config?.GetParameters().Select(p => new NativeArg(p.Name!,p.ParameterType,p.HasDefaultValue,
                        p.HasDefaultValue ? p.DefaultValue : null)).ToArray() ?? [];
                    // The dialog is dispatched after the client permission scope is released.
                    var folder=type.Name=="DisplayImportFileToolCommand" ? exchange : null;
                    if (type.Name=="DisplayImportFileToolCommand")
                        args=[..args,new("exchangeFile",typeof(string),true)];
                    yield return new($"service/{type.FullName}/{i}",type.Name,"service",type.Name != "PrintScopesCommand",args,
                        values =>
                        {
                            if (type.Name=="DisplayImportFileToolCommand")
                            {
                                if (values[2] is string file)
                                    return OpenImport(provider,(IPackFileContainer)values[0]!, (string)values[1]!,folder,file);
                                values=values[..2];
                            }
                            var command = (IAeCommand)provider.GetRequiredService(type);
                            config?.Invoke(command,values);
                            // AE registers the undo record separately from an actual gizmo drag.
                            // Never leave a zero, noninvertible transform in native history.
                            if (command is GameWorld.Core.Commands.Vertex.TransformVertexCommand vertex)
                                vertex.Transform=Microsoft.Xna.Framework.Matrix.Identity;
                            if (command is IAeUndoCommandCommand undoable)
                            {
                                // AE handles exceptions inside ExecuteCommand. Only a committed history
                                // entry proves that the command returned successfully.
                                var hub=provider.GetRequiredService<IEventHub>();
                                var observer=new object();
                                CommandStackChangedEvent? recorded=null;
                                hub.Register<CommandStackChangedEvent>(observer,e=>recorded=e);
                                try { provider.GetRequiredService<HistoryManager>().ExecuteCommand(undoable); }
                                finally { hub.UnRegister(observer); }
                                if (recorded==null) throw new InvalidOperationException("AE did not record this command. Check selection and input types.");
                                return new { recorded=true, recorded.HintText, recorded.IsMutation };
                            }
                            command.Execute();
                            return null;
                        });
                }
            }
        }
    }

    private object NativeCommands(Request r)
    {
        CheckPage(r);
        var tab = r.TabId == null ? null : Tab(r.TabId);
        if (tab != null) _ = PanelFor(tab);
        if (r.Query=="@context") return NativeContext(r,tab);
        var entries = NativeEntries(tab,r.Path ?? "",r.SessionId).Where(e => string.IsNullOrWhiteSpace(r.Query) ||
            e.Key.Contains(r.Query,StringComparison.OrdinalIgnoreCase) || e.Name.Contains(r.Query,StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Key,StringComparer.Ordinal).ToArray();
        var items = entries.Skip(r.Offset).Take(r.Limit).Select(e => new
        {
            id = e.Key, e.Name, e.Kind, opensDialog = DialogType(e), model = e.Owner?.GetType().FullName, modelId = e.Owner == null ? null : Id(e.Owner), requiresInteractive = e.Interactive,
            parameters = e.Args.Select(p => new { p.Name, type = p.Type.ToString(), p.Optional,
                choices = p.Type.IsEnum ? Enum.GetNames(p.Type) : null })
        });
        return new { dialog = DialogState(r.SessionId), total = entries.Length, items, nextOffset = r.Offset+r.Limit < entries.Length ? r.Offset+r.Limit : (int?)null,
            references = new[] { "packId", "packId + path", "tabId", "panelPath", "nodeId", "modelId", "selection", "slot", "slot + frame", "slot + startFrame + endFrame", "audioRow", "itemId", "original + replacement", "audioFile", "releaseVersion" } };
    }

    private object? NativeValue(Type type,JsonElement value,IEditorInterface? tab,Guid? sessionId)
    {
        if (value.ValueKind == JsonValueKind.Null && (!type.IsValueType || Nullable.GetUnderlyingType(type) != null)) return null;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value.ValueKind == JsonValueKind.Object)
        {
            object? item = null;
            if (value.TryGetProperty("itemId",out var id)) item=ContextItem(sessionId,id.GetString()!);
            else if (value.TryGetProperty("tabId",out id))
            {
                item=Tab(id.GetString());
                // Both fragment views expose these commands, but the batch exporter needs
                // an explicit, live AnimPackViewModel from the same MCP connection.
                var sibling = tab!=null && Registration(tab)?.Id.Value=="AnimationBatchExporter_Editor"
                    && type.FullName=="Editors.AnimationFragmentEditor.AnimationPack.AnimPackViewModel"
                    && item is IEditorInterface other && opened.TryGetValue(other,out var origin)
                    && origin.SessionId==sessionId && Registration(other)?.Id.Value=="AnimationPack_Editor";
                if (item!=tab && type!=typeof(IEditorInterface) && type!=typeof(object) && !sibling)
                    throw new ArgumentException("Use the current editor instance.");
            }
            else if (tab != null && value.TryGetProperty("selection",out id) && id.ValueKind == JsonValueKind.True)
                item = scopes.GetRequiredService<SelectionManager>(tab).GetState();
            else if ((tab != null || nativeWindow?.Session == sessionId) && value.TryGetProperty("modelId",out id)) item = AttachedModels(tab).SingleOrDefault(m => Id(m) == id.GetString());
            else if (type == typeof(TreeNode) && value.TryGetProperty("packId",out id))
                item = TreeTarget(id.GetString()!,value.TryGetProperty("path",out var rel) ? rel.GetString()! : "");
            else if (value.TryGetProperty("packId",out id))
                item = value.TryGetProperty("path",out var file) ? FileInPack(new("nativeCall",id.GetString(),file.GetString())) : Pack(id.GetString());
            else if (tab != null && value.TryGetProperty("panelPath",out id))
            {
                var (editor,table) = PanelFor(tab);
                item = ResolvePanel(tab,editor,table,id.GetString()!);
            }
            else if (tab != null && value.TryGetProperty("nodeId",out id))
                item = scopes.GetRequiredService<SceneManager>(tab).GetEnumeratorConditional(_ => true).SingleOrDefault(n => Id(n) == id.GetString());
            if (item==null) item=ExtendedReference(tab,type,value);
            if (item == null && tab != null) item = NativeEditorReference(tab,type,value);
            if (item is GameWorld.Core.SceneNodes.Rmv2MeshNode mesh)
            {
                if (type==typeof(GameWorld.Core.Animation.AnimationFrame)) return mesh.AnimationPlayer?.GetCurrentAnimationFrame()
                    ?? throw new ArgumentException("Bind and pause the mesh animation.");
                if (type.IsInstanceOfType(mesh.Geometry) && type != typeof(object)) return mesh.Geometry;
                if (type.IsInstanceOfType(mesh.Material) && type != typeof(object)) return mesh.Material;
            }
            if (item != null && type.IsInstanceOfType(item)) return item;
            throw new ArgumentException($"A live AE reference of type {type.Name} is required.");
        }
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (type == typeof(Microsoft.Xna.Framework.Vector3) && value.GetArrayLength() == 3)
                return new Microsoft.Xna.Framework.Vector3(value[0].GetSingle(),value[1].GetSingle(),value[2].GetSingle());
            var element = type.IsArray ? type.GetElementType() : type.IsGenericType ? type.GenericTypeArguments[0] : null;
            if (element != null)
            {
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
                foreach (var child in value.EnumerateArray()) list.Add(NativeValue(element,child,tab,sessionId));
                if (type.IsInstanceOfType(list)) return list;
                if (type.IsArray) { var array = Array.CreateInstance(element,list.Count); list.CopyTo(array,0); return array; }
            }
        }
        if (type == typeof(object) && value.ValueKind == JsonValueKind.String) return value.GetString();
        if (type.IsEnum && value.ValueKind == JsonValueKind.String && Enum.GetNames(type).Contains(value.GetString()))
            return Enum.Parse(type,value.GetString()!);
        if (IsScalar(type) && !type.IsEnum) return value.Deserialize(type,Protocol.Json);
        throw new ArgumentException($"Unsupported or invalid {type.Name} parameter. Use a listed enum name or a compatible live reference.");
    }

    private object NativeCall(Request r)
    {
        var tab = r.TabId == null ? null : ActiveTab(r,true);
        if (tab != null) _ = PanelFor(tab);
        var entry = NativeEntries(tab,r.Path ?? "",r.SessionId).SingleOrDefault(e => e.Key == r.Query)
            ?? throw new ArgumentException("Unknown command. Refresh ae_native_commands in this context.");
        var inputs = r.Options?.EnumerateObject().ToDictionary(p => p.Name,p => p.Value) ?? [];
        var args = entry.Args.Select(p => inputs.Remove(p.Name,out var value) ? NativeValue(p.Type,value,tab,r.SessionId)
            : p.Optional ? p.Default : throw new ArgumentException($"Missing argument: {p.Name}")).ToArray();
        for (int i = 0; i < args.Length; i++)
            if (args[i] == null && !entry.Args[i].Optional) throw new ArgumentException($"Missing argument: {entry.Args[i].Name}");
        if (inputs.Count > 0) throw new ArgumentException("Unknown native argument.");
        var plan = new { id = entry.Key, entry.Kind, opensDialog = DialogType(entry), r.TabId, r.Path, arguments = r.Options, requiresInteractive = entry.Interactive,
            exchangeSha256 = entry.Name=="DisplayImportFileToolCommand" && args[2] is string f ? DiskHash(Paths.Exchange(exchange,f,false)):null,
            owner = entry.Owner == null ? null : Id(entry.Owner),
            selection = entry.Owner == null ? null : entry.Owner.GetType().GetProperties(PublicInstance)
                .Where(p => p.Name.StartsWith("Selected") && p.GetIndexParameters().Length == 0 && p.GetMethod?.IsPublic == true)
                .Select(p => { object? v; try { v = p.GetValue(entry.Owner); } catch (TargetInvocationException) { v = null; }
                    return new { p.Name, value = v == null ? null : PanelValue(v) ?? Id(v) }; }).ToArray(),
            editable = packs.GetEditablePack() is { } p ? Id(p) : null,
            tabs = editors.GetAllEditors().Select(Id).ToArray(), files = tab == null ? null : FileIds(tab),
            unsaved = editors.HasUnsavedChanges() };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        if (entry.Interactive && !r.Interactive) throw new InvalidOperationException("Native UI or side effects possible. Explicit interactive=true required.");
        if (entry.Interactive && plan.unsaved && tab == null && entry.Kind != "dialog") throw new InvalidOperationException("Finish pending editor changes first.");
        if (DialogType(entry) is { } windowType)
            return DispatchWindow(r,entry,args,windowType,tab);
        var result = entry.Run(args);
        // A dialog can be cancelled and some commands start asynchronous work. Dispatch does not prove success.
        return new { dispatched = true, id = entry.Key, result, planSha256 = hash };
    }
}
