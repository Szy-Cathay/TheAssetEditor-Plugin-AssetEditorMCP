using System.Text.Json;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.Rendering.Geometry;
using GameWorld.Core.SceneNodes;
using Shared.Core.ToolCreation;
using Shared.GameFormats.RigidModel;
using Microsoft.Xna.Framework;
using Shared.Core.Events;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed class ScenePropertyEdit(string name, Action<bool> set) : MeshEdit(name)
    {
        public override void Redo() => set(true);
        public override void Undo() => set(false);
    }

    private object StaticPose(Request r, Rmv2MeshNode[] nodes, SelectionManager selection, KitbashHistory history)
    {
        if (nodes.Length != 1 || nodes[0].AnimationPlayer is not { IsPlaying:false } player ||
            player.GetCurrentAnimationFrame() is not { } frame || nodes[0].Geometry.WeightCount == 0)
            throw new ArgumentException("Select one weighted mesh with a paused animation.");
        var source = nodes[0];
        var geometry = source.Geometry.Clone();
        bool retained = false;
        try
        {
            var helper = new MeshAnimationHelper(source, Matrix.Identity);
            for (int i = 0; i < geometry.VertexCount(); ++i)
                geometry.TransformVertex(i, helper.GetVertexTransform(frame,i));
            geometry.ChangeVertexType(UiVertexFormat.Static);
            geometry.UpdateSkeletonName(string.Empty);
            if (geometry.VertexArray.Any(v => !FitsHalf(v.Position.X) || !FitsHalf(v.Position.Y) || !FitsHalf(v.Position.Z)))
                throw new ArgumentException("Pose exceeds half precision.");
            var plan = new { r.TabId, action = r.Query, r.NodeIds, r.Lod, source.Name, player.CurrentFrame,
                before = GeometryHash(source.Geometry), after = GeometryHash(geometry) };
            var hash = DigestPlan(plan);
            if (!r.Confirm) return new { plan,planSha256 = hash, applied = false };
            ConfirmPlan(r,hash);
            geometry.RebuildVertexBuffer();
            var copy = (Rmv2MeshNode)source.CreateCopyInstance();
            source.CopyInto(copy,false);
            copy.Geometry = geometry;
            copy.Name = source.Name+"_static";
            copy.ModelMatrix = source.ModelMatrix;
            copy.AnimationPlayer = null!;
            var edit = new MeshReplacement("Add static mesh at current frame",selection,source.Parent,[],[copy]);
            history.Apply(r,edit);
            retained = true;
            return new { plan,planSha256 = hash, applied = true, edit.UndoId, nodeIds = new[] { Id(copy) },
                triangles = geometry.GetIndexCount()/3 };
        }
        finally { if (!retained) geometry.Dispose(); }
    }

    private object Arrange(Request r, IEditorInterface tab, MainEditableNode main, Rmv2MeshNode[] nodes,
        SelectionManager selection, KitbashHistory history)
    {
        var o = r.Options!.Value.Deserialize<ArrangeOptions>(Protocol.Json)!;
        var levels = main.GetLodNodes().OrderBy(x => x.LodValue).ToArray();
        var level = levels.SingleOrDefault(x => x.LodValue == r.Lod) ?? throw new ArgumentException("Missing LOD.");
        var children = level.Children.ToArray();
        var meshes = level.GetAllModels(false).ToArray();
        if (!level.IsEditable || nodes.Any(n => !meshes.Contains(n)))
            throw new ArgumentException("Select meshes in one editable LOD.");
        var source = nodes.FirstOrDefault();
        if (r.Query == "staticPose") return StaticPose(r, nodes, selection, history);
        var plan = new { r.TabId, action = r.Query, r.Lod, r.NodeIds, options = o,
            levels = levels.Select(l => new { l.LodValue, nodes = l.Children.Select(Id) }),
            before = meshes.Select(m => new { nodeId = Id(m), m.Name, m.IsVisible, pivot = Values(m.PivotPoint),
                geometry = nodes.Contains(m) ? GeometryHash(m.Geometry) : null }) };
        var hash = DigestPlan(plan);
        MeshEdit? edit = null;
        var result = nodes;
        switch (r.Query)
        {
            case "sort":
            case "order":
                if (r.Query == "order" && (nodes.Length != children.Length || !children.ToHashSet().SetEquals(nodes)))
                    throw new ArgumentException("Supply every direct mesh once in its desired order.");
                var sorted = r.Query == "order" ? nodes.Cast<ISceneNode>().ToArray() :
                    (o.Descending ? children.OrderByDescending(n => n.Name, StringComparer.Ordinal) :
                        children.OrderBy(n => n.Name, StringComparer.Ordinal)).ToArray();
                result = sorted.OfType<Rmv2MeshNode>().ToArray();
                edit = new ScenePropertyEdit("Order mesh nodes", forward =>
                {
                    var order = forward ? sorted : children;
                    if (!level.Children.SequenceEqual(forward ? children : sorted))
                        throw new CommandHistoryMismatchException("LOD order changed.");
                    for (int i = 0; i < order.Length; ++i)
                    {
                        if (level.Children[i] == order[i]) continue;
                        level.Children.Remove(order[i]);
                        level.Children.Insert(i, order[i]);
                    }
                });
                break;
            case "rename" when nodes.Length == 1 && !string.IsNullOrWhiteSpace(o.Name) && o.Name.Length <= 128 && !o.Name.Any(char.IsControl):
                var previous = source!.Name;
                edit = new ScenePropertyEdit("Rename mesh", forward => source.Name = forward ? o.Name : previous);
                break;
            case "showAll":
            case "show" or "hide" or "solo" when nodes.Length > 0:
                var targets = r.Query is "showAll" or "solo" ? meshes : nodes;
                var visibility = targets.Select(m => m.IsVisible).ToArray();
                edit = new ScenePropertyEdit("Mesh visibility", forward =>
                {
                    for (int i = 0; i < targets.Length; i++)
                        targets[i].IsVisible = !forward ? visibility[i] : r.Query == "solo" ? nodes.Contains(targets[i]) : r.Query != "hide";
                });
                break;
            case "copyPivot" when nodes.Length > 1:
                edit = new PivotEdit(nodes[1..], source!.PivotPoint);
                break;
            case "deleteLods" when levels.Length > 1 && r.Lod == 0:
                if (levels.Skip(1).Any(l => !l.IsEditable || l.Parent != main)) throw new ArgumentException("Locked lower LODs.");
                edit = new MeshReplacement("Delete lower LODs", selection, [new(main, levels[1..], [])], []);
                break;
            case "reduce" or "splitConnected" when nodes.Length == 1:
                if (r.Query == "reduce" && !(o.Ratio > 0 && o.Ratio < 1))
                    throw new ArgumentException("Specify a retained fraction between zero and one.");
                break;
            default: throw new ArgumentException("Unknown action or invalid selection, name or LOD.");
        }
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r, hash);
        if (edit == null)
        {
            var assembly = tab.GetType().Assembly;
            List<MeshObject> parts;
            if (r.Query == "reduce")
            {
                var reduce = assembly.GetType("Editors.KitbasherEditor.Services.SceneSaving.Lod.MeshDecimatorIntegration.DecimatorMeshOptimizer",true)!
                    .GetMethod("GetReducedMeshCopy",[typeof(MeshObject),typeof(float)])!.CreateDelegate<Func<MeshObject,float,MeshObject>>();
                var output = ReducedGeometry(source!, o.Ratio, reduce, out var unchanged);
                if (unchanged) { output.Dispose(); throw new InvalidOperationException("AE did not produce a smaller mesh."); }
                parts = [output];
            }
            else
            {
                var geometry = source!.Geometry;
                var groups = MeshIslands(geometry,o.Weld);
                if (groups.Length < 2) throw new InvalidOperationException("The mesh has a single connected component.");
                parts = groups.Select(group => CompactPart(geometry,group.SelectMany(i =>
                    geometry.IndexArray.AsSpan(i*3,3).ToArray()).ToArray())).ToList();
            }
            try
            {
                result = parts.Select((part,i) =>
                {
                    var mesh = (Rmv2MeshNode)source!.CreateCopyInstance();
                    source.CopyInto(mesh, false);
                    mesh.Name = parts.Count > 1 ? $"{source.Name}_{i+1}" : source.Name;
                    mesh.Geometry = part;
                    mesh.ModelMatrix = source.ModelMatrix;
                    return mesh;
                }).ToArray();
                edit = new MeshReplacement("Replace geometry", selection, source!.Parent, nodes, result);
            }
            catch { foreach (var p in parts) p.Dispose(); throw; }
        }
        history.Apply(r, edit);
        return new { r.TabId, applied = true, planSha256 = hash, edit.UndoId, nodeIds = result.Select(Id),
            order = level.Children.Select(Id), levels = main.GetLodNodes().Count(), triangles = result.Sum(n => n.Geometry.GetIndexCount()/3) };
    }
}
