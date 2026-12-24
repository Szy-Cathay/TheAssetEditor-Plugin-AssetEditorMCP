using System.Text.Json;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Navigation;
using GameWorld.Core.Components.Rendering;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private IEditorInterface ActiveTab(Request r, bool owned = false)
    {
        var tab = Tab(r.TabId);
        if (editors.GetAllEditors().IndexOf(tab) != editors.GetCurrentEditor())
            throw new InvalidOperationException("Select this tab first.");
        if (owned && (!opened.TryGetValue(tab, out var origin) || origin.SessionId != r.SessionId))
            throw new InvalidOperationException("Use a dedicated tab opened by this session.");
        return tab;
    }

    private static bool HasCamera(string? id) => id is "Kitbash_Editor" or "SuperView_Editor" or "AnimationKeyFrame_Editor"
        or "VisualSkeletonEditor" or "AnimationRetarget_Editor" or "MountTool_Editor" or "BMD_Editor" or "Csc_Editor" or "Vfx_Editor";

    private object CameraControl(Request r)
    {
        var tab = ActiveTab(r);
        if (!HasCamera(Registration(tab)?.Id.Value)) throw new ArgumentException("Expected a 3D tab.");
        var camera = scopes.GetRequiredService<ArcBallCamera>(tab);
        var o = r.Options!.Value.Deserialize<CameraOptions>(Protocol.Json)!;
        var before = camera.CaptureNavigationState();
        if (r.Query == "set")
        {
            var projection = before.ProjectionType;
            if (o.Projection != null && (!Enum.TryParse(o.Projection, true, out projection) || !Enum.IsDefined(projection)))
                throw new ArgumentException("Use Perspective or Orthographic.");
            if (o.Zoom is < .01f || o.OrthoSize is <= 0) throw new ArgumentException("Invalid camera size or zoom.");
            var next = before with
            {
                LookAt = Vector(o.LookAt, before.LookAt, "lookAt"), Zoom = o.Zoom ?? before.Zoom,
                Pitch = o.Pitch.HasValue ? MathHelper.ToRadians(o.Pitch.Value) : before.Pitch,
                Yaw = o.Yaw.HasValue ? MathHelper.ToRadians(o.Yaw.Value) : before.Yaw,
                ProjectionType = projection, OrthoSize = o.OrthoSize ?? before.OrthoSize
            };
            scopes.GetRequiredService<FocusSelectableObjectService>(tab).LookAt(before.LookAt);
            if (!camera.TryApplyNavigationState(next)) throw new InvalidOperationException("Camera is overridden or invalid.");
        }
        else if (r.Query != "status")
        {
            var service = scopes.GetRequiredService<FocusSelectableObjectService>(tab);
            switch (r.Query)
            {
                case "reset": service.ResetCamera(); break;
                case "scene":
                    var meshes = scopes.GetRequiredService<SceneManager>(tab).GetEnumeratorConditional(_ => true)
                        .OfType<Rmv2MeshNode>().Where(m => Ancestors(m).All(a => a.IsVisible)).ToArray();
                    if (meshes.Length == 0) throw new InvalidOperationException("No visible meshes to frame.");
                    service.FocusObjects([.. meshes]);
                    break;
                case "focus":
                    if (!service.TryGetSelectionBounds(out _)) throw new InvalidOperationException("Select geometry first.");
                    service.FocusSelection();
                    break;
                default: throw new ArgumentException("Unknown camera action.");
            }
        }
        static object Describe(ViewportCameraState s) => new { lookAt = Values(s.LookAt), yaw = MathHelper.ToDegrees(s.Yaw),
            pitch = MathHelper.ToDegrees(s.Pitch), s.Zoom, s.OrthoSize, projection = s.ProjectionType.ToString() };
        return new { r.TabId, before = Describe(before), camera = Describe(camera.CaptureNavigationState()) };
    }

    private object MeshSelection(Request r)
    {
        CheckPage(r);
        var tab = ActiveTab(r);
        var scene = Kitbash(tab) ?? throw new ArgumentException("Use a Kitbash editor.");
        var manager = scopes.GetRequiredService<SelectionManager>(tab);
        var o = r.Options!.Value.Deserialize<SelectionOptions>(Protocol.Json)!;
        var old = manager.GetState();
        if (r.Query == "clear") manager.SetState(Objects([]));
        else if (r.Query != "status")
        {
            var mesh = (o.NodeId == null ? old.SelectedObjects().OfType<Rmv2MeshNode>().SingleOrDefault() :
                scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>().SingleOrDefault(m => Id(m) == o.NodeId))
                ?? throw new ArgumentException("Select one mesh or supply nodeId.");
            if (!mesh.IsSelectable || !Ancestors(mesh).Any(n => n is MainEditableNode) ||
                !Ancestors(mesh).All(n => n.IsEditable) || o.Falloff < 0 || !float.IsFinite(o.Falloff))
                throw new ArgumentException("Use editable geometry and nonnegative falloff.");
            var faces = old as FaceSelectionState;
            var vertices = old as VertexSelectionState;
            var edges = old as EdgeSelectionState;
            var indexes = mesh.Geometry.IndexArray;
            int count = indexes.Length / 3;
            var faceIds = faces?.RenderObject == mesh ? faces.SelectedFaces.Select(x => x / 3).ToArray() : [];
            var vertIds = vertices?.RenderObject == mesh ? vertices.SelectedVertices.ToArray() : [];
            var edgeIds = edges?.RenderObject == mesh ? edges.SelectedEdges.ToArray() : [];
            IEnumerable<int> Points(int i) => [indexes[3*i], indexes[3*i+1], indexes[3*i+2]];
            T[] Combine<T>(T[] prev, T[] input) => o.Mode switch
            {
                "replace" => input, "add" => prev.Union(input).ToArray(), "remove" => prev.Except(input).ToArray(),
                "toggle" => prev.Except(input).Concat(input.Except(prev)).ToArray(),
                _ => throw new ArgumentException("Invalid selection mode.")
            };
            void Faces(IEnumerable<int> ids) => manager.SetState(new FaceSelectionState
                { RenderObject = mesh, SelectedFaces = ids.Select(i => 3*i).Distinct().Order().ToList() });
            void Vertices(IEnumerable<int> ids)
            {
                var state = new VertexSelectionState(mesh, o.Falloff) { SelectedVertices = ids.Distinct().Order().ToList() };
                state.UpdateWeights(o.Falloff);
                manager.SetState(state);
            }
            void Edges(IEnumerable<MeshEdge> ids)
            {
                var requested = ids.Distinct().ToArray();
                var state = new EdgeSelectionState(mesh, requested);
                if (state.SelectedEdges.Count != requested.Length) throw new ArgumentException("Edge absent in this mesh.");
                manager.SetState(state);
            }
            switch (r.Query)
            {
                case "faces": Faces(Combine(faceIds, ElementIds(o.Ids, count, count))); break;
                case "vertices": Vertices(Combine(vertIds, ElementIds(o.Ids, mesh.Geometry.VertexCount(), mesh.Geometry.VertexCount()))); break;
                case "edges":
                    if (o.Edges is not { Length: > 0 } || o.Edges.Any(x => x is not { Length: 2 } || x[0] == x[1]))
                        throw new ArgumentException("Use vertex pairs.");
                    Edges(Combine(edgeIds, o.Edges.Select(x => new MeshEdge(x[0], x[1])).ToArray()));
                    break;
                case "grow" when faceIds.Length > 0:
                    var seed = faceIds.ToHashSet();
                    Faces(MeshIslands(mesh.Geometry,o.Weld).Where(group => group.Any(seed.Contains)).SelectMany(group => group));
                    break;
                case "toVertices" when faceIds.Length > 0: Vertices(faceIds.SelectMany(Points)); break;
                case "toVertices" when edgeIds.Length > 0: Vertices(edgeIds.SelectMany(e => new[] {e.MinVertexIndex,e.MaxVertexIndex})); break;
                case "toFaces" when vertIds.Length > 0 || edgeIds.Length > 0:
                    var chosen = vertIds.ToHashSet();
                    var pairs = edgeIds.ToHashSet();
                    Faces(Enumerable.Range(0,count).Where(i => edgeIds.Length == 0 ? Points(i).All(chosen.Contains)
                        : Enumerable.Range(0,3).Any(k => pairs.Contains(new(indexes[3*i+k],indexes[3*i+(k+1)%3])))));
                    break;
                case "all" or "invert":
                    bool invert = r.Query == "invert";
                    if (vertices != null) Vertices(Enumerable.Range(0,mesh.Geometry.VertexCount()).Except(invert ? vertIds : []));
                    else if (edges != null) Edges(EdgeSelectionState.GetTopology(mesh.Geometry).Except(invert ? edgeIds : []));
                    else Faces(Enumerable.Range(0,count).Except(invert ? faceIds : []));
                    break;
                default: throw new ArgumentException("Check the action and current selection type.");
            }
        }
        var state = manager.GetState();
        var nodes = state.SelectedObjects().OfType<Rmv2MeshNode>().ToArray();
        var ids = state switch
        {
            FaceSelectionState f => f.SelectedFaces.Select(i => i/3).ToArray(),
            VertexSelectionState v => v.SelectedVertices.ToArray(), _ => Array.Empty<int>()
        };
        var lines = (state as EdgeSelectionState)?.SelectedEdges;
        int total = lines?.Count ?? (state is ObjectSelectionState ? nodes.Length : ids.Length);
        return new { r.TabId, mode = state.Mode.ToString(), total,
            nodeIds = nodes.Select(Id).ToArray(), ids = ids.Skip(r.Offset).Take(r.Limit),
            edges = lines?.Skip(r.Offset).Take(r.Limit).Select(x => new[] { x.MinVertexIndex, x.MaxVertexIndex }),
            sourceSha256 = nodes.Length == 1 ? GeometryHash(nodes[0].Geometry) : null,
            nextOffset = r.Offset+r.Limit < total ? r.Offset+r.Limit : (int?)null };
    }
}
