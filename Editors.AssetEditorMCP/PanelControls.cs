using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Shared.Core.Plugins;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record Bindings(HashSet<string> Names, HashSet<string> Inputs);
    private static readonly Lazy<Dictionary<string,Bindings>> BindingTable = new(() =>
    {
        using var stream = typeof(EditorTools).Assembly.GetManifestResourceStream("EditorBindings.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,Bindings>>(stream,Protocol.Json)!;
    });

    private (string editor, Bindings bindings) PanelFor(IEditorInterface tab)
    {
        var info = Registration(tab);
        if (info == null || Owner(info)?.Source != PluginSource.BuiltIn ||
            !BindingTable.Value.TryGetValue(info.Id.Value,out var bindings))
            throw new ArgumentException("Unsupported editor registration.");
        return (info.Id.Value,bindings);
    }

    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || type == typeof(string) || type == typeof(bool) || type == typeof(decimal) ||
            type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
            type == typeof(double) || type == typeof(float);
    }

    private static bool PanelObject(object? item)
    {
        if (item is null or Delegate or Type or System.Windows.DependencyObject or System.IO.Stream or Task) return false;
        if (item is IList && item is not byte[]) return true;
        var ns = item.GetType().Namespace ?? "";
        return ns is "AnimationEditor.MountAnimationCreator.ViewModels" or "AnimationEditor.AnimationKeyframeEditor" ||
            ns.StartsWith("Editors.") || ns.StartsWith("Editor.") || ns.StartsWith("Shared.Ui.") ||
            ns.StartsWith("Shared.GameFormats.") || ns.StartsWith("Shared.Core.Misc") || ns.StartsWith("Shared.Core.Observable") ||
            ns.StartsWith("GameWorld.Core.Animation") || ns.StartsWith("GameWorld.Core.SceneNodes");
    }

    private static IEnumerable<PropertyInfo> ControlProperties(object parent, string editor, Bindings table)
    {
        return parent.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0 &&
                (typeof(ICommand).IsAssignableFrom(p.PropertyType) ? CommandAllowed(editor,p.Name) : table.Names.Contains(p.Name)))
            .DistinctBy(p => p.Name);
    }

    private static bool CanSetControl(object parent, PropertyInfo p, string editor, Bindings table)
    {
        if (p.SetMethod?.IsPublic != true || !table.Inputs.Contains(p.Name) || parent.GetType().IsValueType ||
            p.Name is "BoneIndex" or "BoneName" or "SelectedNodeText" or "ComponentDetails" or "Label" or
                "MaxFrames" or "HeaderText" or "Description" or "DisplayName" or "HasUnsavedChanges" or "CurrentFile" or "Status" or "StatusText" or "FilePath" or
                "FileName" or "Id" or "Key" or "Index" or "LoadError" or "Header" or "IsReadOnly" or "IsEnabled" or
                "SkeletonName" or "SourceSkeletonName" or "RefMeshName" or "MetaDataFileVersion" or "FilePathText" or
                "SelectedBonesText" or "IsTechSkeleton" or "ModelName" or "AnimationName" or "MeshName" or "ShowDialog" ||
            p.Name.Contains("Directory") || p.Name.Contains("Folder") || p.Name.Contains("Overwrite") ||
            p.Name.EndsWith("Path") || p.Name.StartsWith("DontWarn")) return false;
        if (editor == "Kitbash_Editor" && parent is GameWorld.Core.SceneNodes.ISceneNode) return false;
        if (editor is "AnimationPack_Editor" or "XML_Anim_Editor" or "XML_InvBoneEditor" && p.Name == "Text") return false;
        if (editor == "AudioExplorer_Editor" && p.Name == "SelectedNode") return false;
        return !typeof(Delegate).IsAssignableFrom(p.PropertyType);
    }

    private static object ResolvePanel(IEditorInterface tab,string editor,Bindings bindings,string path)
    {
        object cursor = tab;
        if (path.Length == 0) return cursor;
        var parts = path.Split('/');
        if (parts.Length > 17 || parts[0] != "" || path.Length > 1024) throw new ArgumentException("Use a listed control path.");
        foreach (var part in parts.Skip(1))
        {
            object? next;
            if (cursor is IList list)
            {
                if (!int.TryParse(part,out int i) || (uint)i >= list.Count) throw new ArgumentException("Unknown item index.");
                next = list[i];
            }
            else
            {
                var prop = ControlProperties(cursor,editor,bindings).SingleOrDefault(p => p.Name == part);
                next = prop?.GetValue(cursor);
            }
            if (!PanelObject(next) || next is IEditorInterface && !ReferenceEquals(next,tab))
                throw new ArgumentException("Control is unavailable or not navigable. Query its parent.");
            cursor = next!;
        }
        return cursor;
    }

    private static object? PanelValue(object? value)
    {
        if (value == null) return null;
        if (value is string s && s.Length > 2048) return s[..2048];
        if (value is Enum) return value.ToString();
        if ((value is double d && !double.IsFinite(d)) || (value is float f && !float.IsFinite(f))) return value.ToString();
        return IsScalar(value.GetType()) ? value : null;
    }

    private object ControlList(Request r)
    {
        CheckPage(r);
        var tab = Tab(r.TabId);
        var (editor,table) = PanelFor(tab);
        var root = r.Path ?? "";
        var panel = ResolvePanel(tab,editor,table,root);
        var items = new List<object>();
        int total;
        if (panel is IList list)
        {
            total = list.Count;
            for (int i = r.Offset; i < Math.Min(list.Count,(long)r.Offset+r.Limit); i++)
            {
                var item = list[i];
                items.Add(new { path = root+"/"+i, kind = PanelObject(item) ? "panel" : "value",
                    type = item?.GetType().Name, value = PanelValue(item), itemId = item == null || item.GetType().IsValueType ? null : Id(item) });
            }
        }
        else
        {
            var properties = ControlProperties(panel,editor,table).OrderBy(p => p.Name,StringComparer.Ordinal).ToList();
            var methods = Methods(editor,panel).Concat(root == "" ? SpecialActions(editor) : []).Distinct().ToList();
            total = properties.Count+methods.Count;
            for (int i = r.Offset; i < Math.Min(total,(long)r.Offset+r.Limit); i++)
            {
                if (i >= properties.Count)
                {
                    items.Add(new { path = root+"/@"+methods[i-properties.Count], kind = "invoke" });
                    continue;
                }
                var p = properties[i];
                var path = root+"/"+p.Name;
                try
                {
                    var value = p.GetValue(panel);
                    if (value is ICommand command)
                    {
                        bool? enabled = null;
                        try { enabled = command.CanExecute(null); } catch (ArgumentException) { }
                        items.Add(new { path, kind = "invoke", enabled });
                        continue;
                    }
                    var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                    var scalar = IsScalar(type);
                    string? action = !CanSetControl(panel,p,editor,table) ? null :
                        scalar ? "set" : p.Name.StartsWith("Selected") && !type.IsValueType ? "select" : null;
                    items.Add(new { path, kind = value is IList ? "list" : PanelObject(value) ? "panel" : "value",
                        type = type.Name, value = PanelValue(value), count = (value as IList)?.Count,
                        choices = type.IsEnum ? Enum.GetNames(type) : null, action, length = (value as string)?.Length });
                }
                catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException)
                { items.Add(new { path, kind = "unavailable" }); }
            }
        }
        return new { r.TabId, editor, path = root, type = panel.GetType().Name, snapshot = SnapshotFormat(editor),
            ownedBySession = opened.TryGetValue(tab,out var o) && o.SessionId == r.SessionId,
            total, items, nextOffset = r.Offset+items.Count < total ? r.Offset+items.Count : (int?)null };
    }

    private static object ParseSetting(JsonElement? input, PropertyInfo p)
    {
        if (input is not JsonElement e) throw new ArgumentException("Provide a typed value.");
        var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
        if (type.IsEnum)
        {
            if (e.ValueKind != JsonValueKind.String || !Enum.GetNames(type).Contains(e.GetString()))
                throw new ArgumentException("Choose one listed enum value.");
            return Enum.Parse(type,e.GetString()!);
        }
        if (!IsScalar(type)) throw new ArgumentException("Use a listed scalar.");
        var v = e.Deserialize(type) ?? throw new ArgumentException("Missing value.");
        if (v is double d && !double.IsFinite(d) || v is float f && !float.IsFinite(f) ||
            v is string s && s.Length > 250000 || p.Name == "Tier" && v is int tier && tier is < 0 or > 2 ||
            p.Name == "Speed" && Convert.ToDouble(v) is <= 0 or > 20)
            throw new ArgumentException("Invalid control value.");
        return v;
    }

    private object ControlEdit(Request r)
    {
        var tab = ActiveTab(r,true);
        var (editor,table) = PanelFor(tab);
        var o = r.Options!.Value.Deserialize<PanelOptions>(Protocol.Json)!;
        int cut = o.Path.LastIndexOf('/');
        if (cut < 0) throw new ArgumentException("Use the exact control path.");
        var parent = ResolvePanel(tab,editor,table,o.Path[..cut]);
        var key = o.Path[(cut+1)..];
        var p = ControlProperties(parent,editor,table).SingleOrDefault(a => a.Name == key);
        var currentValue = p?.GetValue(parent);
        object? item = o.ItemPath == null ? null : ResolvePanel(tab,editor,table,o.ItemPath);
        object? next = null;
        Action apply;
        if (r.Query is "set" or "select" && p != null && CanSetControl(parent,p,editor,table))
        {
            if (r.Query == "set") next = ParseSetting(o.Value,p);
            else if (p.Name.StartsWith("Selected") && item != null && p.PropertyType.IsInstanceOfType(item) && o.ItemPath != null &&
                     int.TryParse(o.ItemPath.Split('/').Last(),out _) && p.PropertyType != typeof(object)) next = item;
            else throw new ArgumentException("Choose a compatible listed itemPath.");
            apply = () =>
            {
                if (editor == "BMD_Editor" && key == "SelectedComponent") Adapter(tab,"SelectComponent",next);
                else p.SetValue(parent,next);
                if (editor == "BMD_Editor" && parent.GetType().Namespace == "Shared.GameFormats.Bmd") Adapter(tab,"OnAuxFieldModified");
            };
        }
        else if (r.Query == "invoke")
        {
            CheckPanelAction(tab,editor,key.TrimStart('@'));
            if (currentValue is ICommand command && CommandAllowed(editor,key))
            {
                if (!command.CanExecute(item)) throw new InvalidOperationException("Command disabled for this selection.");
                apply = () => command.Execute(item);
            }
            else if (key.StartsWith('@') && Methods(editor,parent).Contains(key[1..]))
                apply = () => parent.GetType().GetMethod(key[1..], Type.EmptyTypes)!.Invoke(parent,null);
            else if (cut == 0 && key.StartsWith('@') && SpecialActions(editor).Contains(key[1..]))
                apply = () => RunSpecial(tab,editor,key[1..],item);
            else throw new ArgumentException("Use a listed command.");
        }
        else throw new ArgumentException("This control does not accept that action.");
        var before = currentValue is string text ? DigestPlan(text) : PanelValue(currentValue);
        var selected = ControlProperties(parent,editor,table).Where(x => x.Name.StartsWith("Selected") &&
            !x.PropertyType.IsValueType && x.PropertyType != typeof(string)).Select(x =>
            {
                object? value;
                try { value = x.GetValue(parent); } catch (TargetInvocationException) { value = null; }
                return new { x.Name, id = value == null ? null : Id(value) };
            }).ToArray();
        var plan = new { r.TabId, editor, action = r.Query, o.Path, o.ItemPath, before = PanelValue(currentValue),
            after = PanelValue(next), changesPending = (tab as ISaveableEditor)?.HasUnsavedChanges, selected };
        var hash = DigestPlan(new { plan, before, o.Value, panel = Id(parent), item = item == null ? null : Id(item),
            files = FileIds(tab), document = editor is "Csc_Editor" or "BMD_Editor" or "Vfx_Editor" && (tab as IFileEditor)?.CurrentFile != null
                ? AssetData.Hash(EditorBytes(tab,editor,"")) : null });
        if (!r.Confirm) return new { plan,planSha256 = hash,applied = false };
        ConfirmPlan(r,hash);
        apply();
        return new { planSha256 = hash, applied = true, value = PanelValue(p?.GetValue(parent)), tab = TabInfo(tab) };
    }
}
