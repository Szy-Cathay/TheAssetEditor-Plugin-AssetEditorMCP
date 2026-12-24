using GameWorld.Core.Components;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.Rendering.Geometry;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.Events;
using Shared.GameFormats.RigidModel;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static IEnumerable<ISceneNode> Ancestors(ISceneNode node)
    {
        for (var n = node; n != null; n = n.Parent)
            yield return n;
    }

    private static float[] Values(Vector3 v) => [v.X, v.Y, v.Z];

    internal static Vector3 Vector(float[]? value, Vector3 fallback, string name)
    {
        if (value == null)
            return fallback;
        if (value.Length != 3 || !value.All(float.IsFinite))
            throw new ArgumentException($"{name} must contain three finite numbers [x,y,z].");
        return new(value[0], value[1], value[2]);
    }

    internal static BoundingBox WorldBounds(IEnumerable<Rmv2MeshNode> meshes)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var mesh in meshes)
        {
            var pose = new RenderedMeshPose(mesh);
            for (var i = 0; i < mesh.Geometry.VertexCount(); i++)
            {
                var point = pose.GetProjectedWorldVertex(i);
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }
        if (!float.IsFinite(Vector3.Distance(min, max)))
            throw new InvalidOperationException("No finite geometry in this view.");
        return new(min, max);
    }

    private object EditMeshes(Request r)
    {
        var tab = Tab(r.TabId);
        var scene = Kitbash(tab) ?? throw new ArgumentException("Expected a Kitbash tab.");
        if (editors.GetAllEditors().IndexOf(tab) != editors.GetCurrentEditor())
            throw new InvalidOperationException("Select the target Kitbash tab before editing.");
        var history = histories.GetValue(scopes.GetRequiredService<CommandManager>(tab),
            native => new KitbashHistory(native, scopes.GetRequiredService<IEventHub>(tab)));
        var selection = scopes.GetRequiredService<SelectionManager>(tab);
        if (r.Tool is "meshUndo" or "meshRedo")
        {
            history.Replay(r);
            return new { r.TabId, undone = r.Tool == "meshUndo" ? r.UndoId : null,
                redone = r.Tool == "meshRedo" ? r.UndoId : null, tab = TabInfo(tab) };
        }

        var ids = r.NodeIds ?? throw new ArgumentException("Supply mesh nodeIds from ae_kitbash_scene.");
        if ((ids.Length == 0 && r.Tool is not ("meshSelect" or "arrange")) ||
            ids.Any(string.IsNullOrEmpty) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Supply distinct mesh nodeIds, or [] to clear selection.");
        var all = scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>().ToDictionary(Id);
        var nodes = ids.Select(id => all.TryGetValue(id, out var mesh) ? mesh :
            throw new ArgumentException("Mesh is absent from this tab. Refresh ae_kitbash_scene.")).ToArray();
        var main = scene.GetNodeByName<MainEditableNode>(SpecialNodes.EditableModel)
            ?? throw new InvalidOperationException("Kitbash has no editable model.");
        var refs = ReferenceGroup(tab);
        foreach (var mesh in nodes)
        {
            if (r.Tool == "meshCopy" && Ancestors(mesh).Any(n => n == refs))
                continue;
            if (!mesh.IsSelectable || !Ancestors(mesh).Contains(main) || !Ancestors(mesh).All(n => n.IsEditable))
                throw new InvalidOperationException("Expected an editable mesh. Use ae_kitbash_copy for references.");
        }
        if (r.Tool == "meshSelect")
        {
            selection.SetState(Objects(nodes));
            return new { r.TabId, selectedNodeIds = ids };
        }
        MeshEdit edit;
        Rmv2MeshNode[] result;
        switch (r.Tool)
        {
            case "arrange": return Arrange(r, tab, main, nodes, selection, history);
            case "meshShader": return Shader(r, nodes.Single(), history);
            case "meshPin":
            case "meshSurface":
            case "meshVertices":
            case "meshFaces":
            case "meshWrap":
            case "meshWeightRows":
            case "meshWeights":
                if (nodes.Length != 1 || all.Values.Count(n => n.Geometry == nodes[0].Geometry) != 1)
                    throw new ArgumentException("Choose one mesh without shared geometry.");
                if (r.Tool == "meshPin")
                    return PinMesh(r, main, nodes[0], all, history);
                if (r.Tool == "meshSurface")
                    return EditSurface(r, nodes[0], all, scene, history);
                if (r.Tool is "meshWeightRows" or "meshWrap")
                    return Paint(r, main, nodes[0], all, scene, history);
                if (r.Tool == "meshWeights")
                    return ChangeWeights(r, main, nodes[0], history);
                return EditGeometry(r, nodes[0], selection, history);
            case "meshSync":
                return SyncMaterial(r, main, nodes, history);
            case "meshLods":
                return GenerateLods(r, tab, scene, main, nodes, selection, history);
            case "meshMaterial":
                edit = ChangeMaterial(nodes, r.Material ?? throw new ArgumentException("Missing material settings."));
                result = nodes;
                break;
            case "meshTransform":
                edit = MeshTransform.Create(nodes, r);
                result = nodes;
                break;
            case "meshCopy":
                var lod = main.GetLodNodes().SingleOrDefault(l => l.LodValue == r.Lod && l.IsEditable)
                    ?? throw new ArgumentException("Choose an existing editable LOD.");
                result = CopyMeshes(nodes, lod, scene);
                edit = new MeshReplacement("Copy meshes", selection, lod, [], result);
                break;
            case "meshObjects":
                if (!r.Confirm) throw new ArgumentException("Object changes require confirm=true.");
                result = nodes;
                var parent = nodes[0].Parent;
                switch (r.Query)
                {
                    case "delete":
                        var removals = nodes.GroupBy(n => n.Parent).Select(g => new SceneChange(g.Key, g.ToArray(), [])).ToArray();
                        result = [];
                        edit = new MeshReplacement("Delete meshes", selection, removals, result);
                        break;
                    case "pivot" when r.Pivot != null:
                        edit = new PivotEdit(nodes, Vector(r.Pivot, default, "pivot"));
                        break;
                    case "group" when nodes.All(n => n.Parent == parent):
                        edit = new GroupEdit(parent, new GroupNode("MCP Group") { IsEditable = true, IsSelectable = true,
                            IsUngroupable = true, IsLockable = true }, nodes, false);
                        break;
                    case "ungroup" when parent is GroupNode group && group.IsUngroupable &&
                        nodes.All(n => n.Parent == parent) && parent.Children.Count == nodes.Length &&
                        scene.GetWorldPosition(parent) == scene.GetWorldPosition(parent.Parent):
                        edit = new GroupEdit(parent.Parent, group, nodes, true);
                        break;
                    case "plane" or "box" or "sphere" when nodes.Length == 1:
                        var size = r.Scale![0];
                        if (!FitsHalf(size) || size <= 0 || r.Limit < 1 || r.Limit > 255 ||
                            (long)(r.Limit+1)*(r.Limit+1)*(r.Query == "box" ? 6 : r.Query == "sphere" ? 3 : 1) > RmvMesh.MaxVertexCount)
                            throw new ArgumentException("Choose positive size and resolution fitting one RMV2 mesh.");
                        var type = tab.GetType().Assembly.GetType("Editors.KitbasherEditor.Commands.PrimitiveConstructor", true)!;
                        var factory = Activator.CreateInstance(type, scopes.GetRequiredService<IGeometryGraphicsContextFactory>(tab));
                        var method = r.Query == "plane" ? "CreatePlane" : r.Query == "box" ? "CreateBox" : "CreateSphere";
                        var src = nodes[0];
                        var primitive = (Rmv2MeshNode)src.CreateCopyInstance();
                        src.CopyInto(primitive, false);
                        primitive.Geometry = (MeshObject)type.GetMethod(method)!.Invoke(factory,
                            [src.Geometry.VertexFormat, src.Geometry.SkeletonName, r.Limit, r.Query == "sphere" ? size / 2 : size])!;
                        primitive.Name = r.Query;
                        primitive.PivotPoint = Vector3.Zero;
                        primitive.IsEditable = primitive.IsSelectable = primitive.IsVisible = true;
                        result = [primitive];
                        edit = new MeshReplacement("Add primitive", selection, parent, [], result);
                        break;
                    default: throw new ArgumentException("Check action, selected sibling meshes and pivot.");
                }
                break;
            case "meshMerge":
                if (!r.Confirm || nodes.Length < 2)
                    throw new ArgumentException("Merge needs at least two mesh IDs and confirm=true.");
                result = [MergeMeshes(nodes)];
                edit = new MeshReplacement("Merge meshes", selection, nodes[0].Parent, nodes, result);
                break;
            default:
                throw new ArgumentException("Unknown Kitbash operation.");
        }
        history.Apply(r, edit);
        return new { r.TabId, nodeIds = result.Select(Id).ToArray(), edit.UndoId, tab = TabInfo(tab),
            vertices = result.Sum(n => n.Geometry.VertexCount()), indices = result.Sum(n => n.Geometry.GetIndexCount()) };
    }

    internal static ObjectSelectionState Objects(IEnumerable<Rmv2MeshNode> meshes)
    {
        var state = new ObjectSelectionState();
        state.ModifySelection(meshes, false);
        return state;
    }

    private static Rmv2MeshNode[] CopyMeshes(Rmv2MeshNode[] nodes, Rmv2LodNode lod, SceneManager scene)
    {
        var target = lod.GetAllModels(false).FirstOrDefault();
        foreach (var mesh in nodes)
        {
            if (mesh.AttachmentBoneResolver != null || mesh.AttachmentOuterWorld != Matrix.Identity ||
                scene.GetWorldPosition(mesh.Parent) != scene.GetWorldPosition(lod))
                throw new ArgumentException("Cannot copy between different parent transforms or external bone attachments.");
            if (mesh.Geometry.WeightCount > 0 && (target == null ||
                !string.Equals(mesh.Geometry.SkeletonName, target.Geometry.SkeletonName, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("The destination needs the same skeleton as the weighted source mesh.");
        }
        var copies = new List<Rmv2MeshNode>();
        try
        {
            foreach (var mesh in nodes)
            {
                var copy = SceneNodeHelper.CloneNode(mesh);
                copies.Add(copy);
                copy.ModelMatrix = mesh.ModelMatrix;
                copy.IsEditable = copy.IsSelectable = copy.IsVisible = true;
                copy.AnimationPlayer = target?.AnimationPlayer ?? mesh.AnimationPlayer;
            }
            return copies.ToArray();
        }
        catch
        {
            foreach (var copy in copies)
                copy.OnNodeRemoved();
            throw;
        }
    }

    private static Rmv2MeshNode MergeMeshes(Rmv2MeshNode[] nodes)
    {
        var first = nodes[0];
        if (nodes.Sum(m => m.Geometry.VertexCount()) > RmvMesh.MaxVertexCount)
            throw new ArgumentException($"Combined mesh exceeds {RmvMesh.MaxVertexCount} vertices.");
        foreach (var mesh in nodes)
        {
            if (mesh.Parent != first.Parent || mesh.IsVisible != first.IsVisible ||
                mesh.ModelMatrix != first.ModelMatrix || mesh.PivotPoint != first.PivotPoint)
                throw new ArgumentException("Merge requires sibling meshes with matching visibility, transforms and pivots.");
            // The AE attachment picker can set an unassigned point to null on selection.
            if ((mesh.AttachmentPointName ?? "") != (first.AttachmentPointName ?? "") || mesh.AttachmentBoneResolver != null ||
                mesh.AttachmentOuterWorld != Matrix.Identity || mesh.AnimationMatrixOverride != first.AnimationMatrixOverride)
                throw new ArgumentException("Merge requires compatible attachment points and animation matrices.");
            if (mesh.Geometry.SkeletonName != first.Geometry.SkeletonName || mesh.Geometry.VertexFormat != first.Geometry.VertexFormat)
                throw new ArgumentException("Merge requires the same skeleton and vertex format.");
            if (mesh.RmvMaterial.MaterialId != first.RmvMaterial.MaterialId ||
                mesh.RmvMaterial.TextureDirectory != first.RmvMaterial.TextureDirectory ||
                !mesh.RmvMaterial.GetAllTextures().Select(t => (t.TexureType, t.Path))
                    .SequenceEqual(first.RmvMaterial.GetAllTextures().Select(t => (t.TexureType, t.Path))) ||
                !mesh.Material.AreEqual(first.Material).Result)
                throw new ArgumentException("Different materials. Keep these as separate mesh nodes to preserve textures.");
        }
        var combined = SceneNodeHelper.CloneNode(first);
        try
        {
            combined.Name = first.Name;
            combined.ModelMatrix = first.ModelMatrix;
            combined.Geometry.Merge(nodes.Skip(1).Select(n => n.Geometry).ToList());
            return combined;
        }
        catch
        {
            combined.OnNodeRemoved();
            throw;
        }
    }
}

// Keep the same hint object for the lifetime of the command so we can recognize it by identity.
internal abstract class MeshEdit(string action) : IRedoableCommand
{
    public string UndoId { get; } = Guid.NewGuid().ToString("N");
    public string HintText => field ??= $"{action} [MCP:{UndoId}]";
    public bool IsMutation => true;
    public void Execute() => Redo();
    internal Action? Replayed { get; set; }
    void IRedoableCommand.Redo()
    {
        Redo();
        Replayed?.Invoke();
    }
    public abstract void Redo();
    public abstract void Undo();
}

internal sealed class MeshReplacement(string name, SelectionManager selection, SceneChange[] changes,
    Rmv2MeshNode[] selected) : MeshEdit(name)
{
    internal MeshReplacement(string name, SelectionManager selection, ISceneNode parent,
        Rmv2MeshNode[] removed, Rmv2MeshNode[] added) : this(name, selection, [new(parent, removed, added)], added) { }

    private readonly ISelectionState previous = selection.GetStateCopy();

    public override void Redo() => Swap(false, EditorTools.Objects(selected));
    public override void Undo() => Swap(true, previous.Clone());

    private void Swap(bool undo, ISelectionState next)
    {
        foreach (var change in changes)
            change.Validate(undo);
        var original = selection.GetStateCopy();
        var applied = 0;
        try
        {
            while (applied < changes.Length)
                changes[applied++].Set(undo);
            selection.SetState(next);
        }
        catch
        {
            while (applied > 0)
                changes[--applied].Set(!undo);
            selection.SetState(original);
            throw;
        }
    }
}

internal sealed class SceneChange(ISceneNode parent, ISceneNode[] removed, ISceneNode[] added)
{
    private readonly int[] positions = removed.Select(n => parent.Children.IndexOf(n)).ToArray();

    public void Validate(bool undo)
    {
        if ((undo ? added : removed).Any(n => !parent.Children.Contains(n)) ||
            (undo ? removed : added).Any(parent.Children.Contains) ||
            parent.Parent == null || !parent.Parent.Children.Contains(parent))
            throw new CommandHistoryMismatchException("Kitbash mesh hierarchy changed.");
    }

    public void Set(bool undo)
    {
        foreach (var node in (undo ? added : removed).Where(parent.Children.Contains))
            parent.RemoveObject(node);
        foreach (var node in (undo ? removed : added).Where(n => !parent.Children.Contains(n)))
            parent.AddObject(node);
        if (!undo && removed.Length == 1)
        {
            // A partition replaces one mesh in place, preserving the order of other material slots.
            for (var i = 0; i < added.Length; i++)
            {
                parent.Children.Remove(added[i]);
                parent.Children.Insert(Math.Min(positions[0] + i, parent.Children.Count), added[i]);
            }
        }
        if (!undo)
            return;
        foreach (var i in Enumerable.Range(0, removed.Length).OrderBy(i => positions[i]))
        {
            parent.Children.Remove(removed[i]);
            parent.Children.Insert(Math.Min(positions[i], parent.Children.Count), removed[i]);
        }
    }
}

internal sealed class PivotEdit(Rmv2MeshNode[] meshes, Vector3 pivot) : MeshEdit("Set mesh pivots")
{
    private readonly Vector3[] old = meshes.Select(n => n.PivotPoint).ToArray();
    public override void Redo() { foreach (var mesh in meshes) mesh.PivotPoint = pivot; }
    public override void Undo() { for (int i = 0; i < meshes.Length; i++) meshes[i].PivotPoint = old[i]; }
}

internal sealed class GroupEdit(ISceneNode parent, GroupNode group, Rmv2MeshNode[] meshes, bool split) : MeshEdit("Group meshes")
{
    private readonly int[] positions = meshes.Select(m => parent.Children.IndexOf(m)).ToArray();
    private readonly int groupPosition = parent.Children.IndexOf(group);
    public override void Redo() => Change(split);
    public override void Undo() => Change(!split);
    private void Change(bool remove)
    {
        ISceneNode from = remove ? group : parent, to = remove ? parent : group;
        if (meshes.Any(m => !from.Children.Contains(m)) || remove != parent.Children.Contains(group) ||
            remove && group.Children.Count != meshes.Length)
            throw new CommandHistoryMismatchException("Group contents have changed.");
        if (!remove)
        {
            parent.AddObject(group);
            if (groupPosition >= 0) { parent.Children.Remove(group); parent.Children.Insert(groupPosition, group); }
        }
        foreach (var m in meshes)
        {
            from.RemoveObject(m);
            to.AddObject(m);
        }
        if (remove)
        {
            parent.RemoveObject(group);
            foreach (var i in Enumerable.Range(0, meshes.Length).Where(i => positions[i] >= 0).OrderBy(i => positions[i]))
                {
                    parent.Children.Remove(meshes[i]);
                    parent.Children.Insert(positions[i], meshes[i]);
                }
        }
    }
}
