using System.Runtime.CompilerServices;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.Rendering.Geometry;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.Events;
using Shared.Core.ToolCreation;
using Shared.GameFormats.RigidModel;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private readonly ConditionalWeakTable<Rmv2MeshNode, string> generatedFrom = new();

    // AE GeometrySaveSettings defaults. Existing multi-level models retain their own headers.
    private static readonly float[] DefaultRatios = [0.65f, 0.3f, 0.1f, 0.03f];

    private static float NewLodDistance(RmvVersionEnum version, int i, int count) =>
        version == RmvVersionEnum.RMV2_V6
            ? i switch { 0 => 100, 1 => 200, _ => 200 + i * 100 }
            : i == count - 1 ? 10000 : 10 * (i + 1);

    private object GenerateLods(Request r, IEditorInterface tab, SceneManager scene, MainEditableNode main,
        Rmv2MeshNode[] nodes, SelectionManager selection, KitbashHistory history)
    {
        var levels = main.GetLodNodes().OrderBy(l => l.LodValue).ToArray();
        if (levels.Length is < 1 or > 5 || levels.Where((l, i) => l.LodValue != i || !l.IsEditable ||
                scene.GetWorldPosition(l) != Matrix.Identity).Any())
            throw new ArgumentException("Expected 1-5 consecutive editable LODs without unbaked transforms.");
        var rootMeshes = levels[0].GetAllModels(false);
        if (nodes.Any(m => !rootMeshes.Contains(m) || scene.GetWorldPosition(m) != Matrix.Identity ||
            m.AttachmentBoneResolver != null || m.AttachmentOuterWorld != Matrix.Identity))
            throw new ArgumentException("Choose editable LOD 0 meshes without unbaked transforms or external attachments.");
        var allParts = nodes.ToHashSet().SetEquals(rootMeshes);
        if ((r.Rebuild || levels.Length == 1) && !allParts)
            throw new ArgumentException("Rebuilding levels or expanding a single LOD requires every LOD 0 mesh ID.");
        if (!r.Rebuild && allParts && levels.Skip(1).Any(l => l.GetAllModels(false).Count > 0))
            throw new ArgumentException("Appending all parts would duplicate the model. Use rebuild=true to replace existing lower levels.");
        if (r.Rebuild)
        {
            nodes = rootMeshes.ToArray(); // Preserve the authored part order regardless of selection order.
            foreach (var level in levels.Skip(1))
                level.ForeachNodeRecursive(n =>
                {
                    if (!n.IsEditable || n is not (Rmv2MeshNode or GroupNode))
                        throw new InvalidOperationException("A lower LOD contains locked or unsupported nodes.");
                });
        }
        else if (levels.Skip(1).SelectMany(l => l.GetAllModels(false)).Any(m =>
                     generatedFrom.TryGetValue(m, out var id) && r.NodeIds!.Contains(id)))
            throw new InvalidOperationException("These parts already have generated levels. Undo the generation or explicitly rebuild.");

        // Added parts should follow the density of the authored body. AE's generic 10% LOD 3
        // budget can be much coarser than that body, losing detail such as a helmet crest.
        var ratios = r.Ratios ?? DefaultRatios[..(levels.Length == 1 ? 3 : levels.Length - 1)];
        var ratioSource = r.Ratios == null ? "aeDefaults" : "explicit";
        if (r.Ratios == null && !r.Rebuild && levels.Length > 1)
        {
            var baseIndices = rootMeshes.Except(nodes).Sum(m => (long)m.Geometry.GetIndexCount());
            if (baseIndices > 0)
            {
                var authored = levels.Skip(1).Select(l => l.GetAllModels(false).Sum(m => (long)m.Geometry.GetIndexCount()) /
                    (float)baseIndices).ToArray();
                if (ValidRatios(authored))
                {
                    ratios = authored;
                    ratioSource = "authored";
                }
            }
        }
        if (ratios.Length is < 1 or > 4 || (levels.Length > 1 && ratios.Length != levels.Length - 1) ||
            !ValidRatios(ratios))
            throw new ArgumentException("Supply one strictly decreasing keep ratio (0,1] per lower level, up to four.");
        var existing = (r.Rebuild ? levels.Take(1) : levels).SelectMany(l => l.GetAllModels(false)).ToArray();
        if (existing.Length + nodes.Length * ratios.Length > 512 ||
            existing.Sum(m => (long)m.Geometry.VertexCount()) + nodes.Sum(m => (long)m.Geometry.VertexCount()) * ratios.Length > 500_000 ||
            existing.Sum(m => (long)m.Geometry.GetIndexCount()) + nodes.Sum(m => (long)m.Geometry.GetIndexCount()) * ratios.Length > 3_000_000)
            throw new ArgumentException("The unreduced copies would exceed the model export budget. Select fewer parts.");
        var sourceTriangles = nodes.Sum(m => m.Geometry.GetIndexCount() / 3);
        var plan = ratios.Select((ratio, i) => new
        {
            lod = i + 1, ratio, existingMeshes = levels.Length == 1 ? 0 : levels[i + 1].GetAllModels(false).Count,
            generatedMeshes = nodes.Length,
            targetTriangles = nodes.Sum(m => (int)Math.Ceiling(m.Geometry.GetIndexCount() / 3 * (m.ReduceMeshOnLodGeneration ? ratio : 1)))
        }).ToArray();
        if (!r.Confirm)
            return new { r.TabId, r.Rebuild, applied = false, sourceTriangles, ratioSource, levels = plan };

        // Bind only to the Kitbash assembly already loaded by AE. A hard plugin dependency would disable
        // every other MCP tool in installations where Kitbash is turned off.
        const string optimizer = "Editors.KitbasherEditor.Services.SceneSaving.Lod.MeshDecimatorIntegration.DecimatorMeshOptimizer";
        var reduce = tab.GetType().Assembly.GetType(optimizer)?.GetMethod("GetReducedMeshCopy", [typeof(MeshObject), typeof(float)])
            ?.CreateDelegate<Func<MeshObject, float, MeshObject>>()
            ?? throw new InvalidOperationException("The loaded Kitbash version has no compatible AE mesh reducer.");
        var changes = new List<SceneChange>();
        var extraLevels = new List<Rmv2LodNode>();
        var outputs = new List<Rmv2MeshNode[]>();
        var kept = new List<string>();
        MeshReplacement edit;
        try
        {
            foreach (var step in plan)
            {
                var copies = new Rmv2MeshNode[nodes.Length];
                outputs.Add(copies);
                for (var i = 0; i < nodes.Length; i++)
                {
                    var source = nodes[i];
                    var copy = (Rmv2MeshNode)source.CreateCopyInstance();
                    source.CopyInto(copy, false);
                    copy.Name = source.Name;
                    copy.Geometry = ReducedGeometry(source, step.ratio, reduce, out var unreduced);
                    copies[i] = copy;
                    generatedFrom.Add(copy, Id(source));
                    if (unreduced)
                        kept.Add(Id(copy));
                }
                if (levels.Length == 1)
                {
                    var level = new Rmv2LodNode($"Lod {step.lod}", step.lod) { IsVisible = false };
                    foreach (var copy in copies)
                        level.AddObject(copy);
                    extraLevels.Add(level);
                }
                else
                {
                    var level = levels[step.lod];
                    changes.Add(new(level, r.Rebuild ? level.Children.ToArray() : [], copies));
                }
            }
            if (extraLevels.Count > 0)
                changes.Add(new(main, [], extraLevels.ToArray()));
            edit = new MeshReplacement("Generate lower LODs", selection, changes.ToArray(), nodes);
            history.Apply(r, edit);
        }
        catch
        {
            foreach (var mesh in outputs.SelectMany(x => x))
                if (mesh != null && (!Ancestors(mesh).Contains(main) || !mesh.Parent.Children.Contains(mesh)))
                    mesh.OnNodeRemoved();
            throw;
        }
        return new
        {
            r.TabId, r.Rebuild, applied = true, sourceTriangles, ratioSource, edit.UndoId, unreducedNodeIds = kept,
            levels = outputs.Select((meshes, i) => new
            {
                lod = i + 1, ratio = ratios[i], nodeIds = meshes.Select(Id).ToArray(),
                triangles = meshes.Sum(m => m.Geometry.GetIndexCount() / 3), vertices = meshes.Sum(m => m.Geometry.VertexCount())
            }).ToArray()
        };
    }

    private static bool ValidRatios(float[] ratios) =>
        !ratios.Where((v, i) => !float.IsFinite(v) || v <= 0 || v > 1 || (i > 0 && v >= ratios[i - 1])).Any();

    // Budget each part independently so a small accessory cannot be eliminated by a larger mesh.
    private static MeshObject ReducedGeometry(Rmv2MeshNode source, float ratio,
        Func<MeshObject, float, MeshObject> reduce, out bool unreduced)
    {
        var original = source.Geometry;
        unreduced = true;
        if (ratio == 1 || !source.ReduceMeshOnLodGeneration || original.GetIndexCount() <= 12)
            return original.Clone();
        var result = reduce(original, ratio);
        try
        {
            if (result.IndexArray.Length == 0 || result.IndexArray.Length >= original.IndexArray.Length ||
                result.IndexArray.Length % 3 != 0 || result.IndexArray.Any(i => i >= result.VertexCount()) ||
                result.VertexArray.Any(v => !float.IsFinite(v.Position.LengthSquared() + v.Normal.LengthSquared() +
                    v.Tangent.LengthSquared() + v.BiNormal.LengthSquared() + v.BlendWeights.LengthSquared())))
                return original.Clone();
            MeshBuilderService.NormalizeBoneWeights(result);
            result.RebuildVertexBuffer();
            unreduced = false;
            return result;
        }
        finally
        {
            if (unreduced)
                result.Dispose();
        }
    }
}
