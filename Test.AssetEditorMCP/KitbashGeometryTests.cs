using System.Text.Json;
using GameWorld.Core.Rendering;
using GameWorld.Core.WpfWindow;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Events;
using Shared.Core.ToolCreation;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string GeometryTool = "ae_kitbash_geometry";
    private const string FacesTool = "ae_kitbash_edit_faces";
    private const string VerticesTool = "ae_kitbash_edit_vertices";

    private (string Pack, string Path, string Tab, string Node) GeometryFixture()
    {
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        var packId = NewPack();
        var path = $"{Guid.NewGuid():N}.rigid_model_v2";
        ImportVariantGeometry(packId, path);
        var tabId = client.Call("ae_open_asset", new { packId, path, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString()!;
        var root = client.Call("ae_kitbash_scene", new { tabId }).GetProperty("items").EnumerateArray()
            .Single(n => n.TryGetProperty("mesh", out var mesh) && mesh.GetProperty("lod").GetInt32() == 0);
        return (packId, path, tabId, root.GetProperty("nodeId").GetString()!);
    }

    private static string PlanHash(JsonElement result) => result.GetProperty("planSha256").GetString()!;
    private static string EditId(JsonElement result) => result.GetProperty("undoId").GetString()!;

    private void CheckWeightedGeometry(Func<string, object, JsonElement> call, string tabId, string nodeId,
        JsonElement combined, Func<JsonElement> view)
    {
        JsonElement Read(string id, string element = "vertices", int[]? ids = null) =>
            call(GeometryTool, new { tabId, nodeId = id, element, ids, limit = element == "faces" ? 32 : 96 });
        void Undo(JsonElement result) => call("ae_kitbash_undo", new { tabId, undoId = EditId(result) });
        void Redo(JsonElement result) => call("ae_kitbash_redo", new { tabId, undoId = EditId(result) });
        var faces = Read(nodeId, "faces");
        var triangles = faces.GetProperty("items").EnumerateArray().ToArray();
        var faceIds = triangles.Select(t => t.GetProperty("faceId").GetInt32()).ToArray();
        var originalIds = triangles.SelectMany(t => t.GetProperty("vertexIds").EnumerateArray())
            .Select(i => i.GetInt32()).Distinct().Order().ToArray();
        var original = Read(nodeId, ids: originalIds).GetProperty("items");
        var sourceSha256 = faces.GetProperty("sourceSha256").GetString();
        var plan = call(FacesTool, new { tabId, nodeId, faceIds, action = "split", sourceSha256 });
        var split = call(FacesTool, new { tabId, nodeId, faceIds, action = "split", sourceSha256, confirm = true, expectedSha256 = PlanHash(plan) });
        var nodes = split.GetProperty("nodeIds").Deserialize<string[]>()!;
        var remaining = Read(nodes[0], "faces");
        var separate = Read(nodes[1]);
        Assert.That(separate.GetProperty("faceCount").GetInt32(), Is.EqualTo(faceIds.Length));
        Assert.That(remaining.GetProperty("faceCount").GetInt32() + faceIds.Length, Is.EqualTo(faces.GetProperty("faceCount").GetInt32()));
        Assert.That(separate.GetProperty("vertexCount").GetInt32(), Is.EqualTo(originalIds.Length));
        var pixels = DifferentPixels(combined, view());
        Assert.That(pixels, Is.LessThan(500));
        var source = separate.GetProperty("sourceSha256").GetString();
        var vertexIds = Enumerable.Range(0, originalIds.Length).ToArray();
        var translation = new[] { 0.03125f, 0, 0 };
        var move = call(VerticesTool, new { tabId, nodeId = nodes[1], vertexIds, sourceSha256 = source, translation });
        var edit = call(VerticesTool, new { tabId, nodeId = nodes[1], vertexIds, sourceSha256 = source, translation,
            confirm = true, expectedSha256 = PlanHash(move) });
        var moved = Read(nodes[1]);
        var changed = moved.GetProperty("sourceSha256").GetString();
        Assert.That(changed, Is.Not.EqualTo(source));
        foreach (var i in vertexIds)
        {
            var before = separate.GetProperty("items")[i];
            var after = moved.GetProperty("items")[i];
            Assert.That(before.GetProperty("weights").GetArrayLength(), Is.Positive);
            foreach (var field in new[] { "weights", "boneIndices", "normal", "uv", "uv1" })
            {
                Assert.That(before.GetProperty(field).GetRawText(), Is.EqualTo(original[i].GetProperty(field).GetRawText()));
                Assert.That(after.GetProperty(field).GetRawText(), Is.EqualTo(original[i].GetProperty(field).GetRawText()));
            }
            Assert.That(before.GetProperty("position").GetRawText(), Is.EqualTo(original[i].GetProperty("position").GetRawText()));
            Assert.That(after.GetProperty("position")[0].GetSingle(), Is.EqualTo(before.GetProperty("position")[0].GetSingle() + translation[0]));
        }
        Undo(edit);
        Assert.That(Read(nodes[1]).GetProperty("sourceSha256").GetString(), Is.EqualTo(source));
        Redo(edit);
        Assert.That(Read(nodes[1]).GetProperty("sourceSha256").GetString(), Is.EqualTo(changed));
        Undo(edit);
        Undo(split);
        Assert.That(Read(nodeId, "faces").GetRawText(), Is.EqualTo(faces.GetRawText()));
        TestContext.Out.WriteLine($"Weighted split: {faceIds.Length} faces, {vertexIds.Length} vertices, {pixels} changed pixels, weights and replay verified.");
    }

    [Test]
    public void VertexPagesAndLocalEditsRequireCurrentBuffersAndPlan()
    {
        var (_, _, tabId, nodeId) = GeometryFixture();
        try
        {
            JsonElement Read() => client.Call(GeometryTool, new { tabId, nodeId, limit = 3 });
            var before = Read();
            var sourceSha256 = before.GetProperty("sourceSha256").GetString();
            Assert.That(before.GetProperty("nextOffset").GetInt32(), Is.EqualTo(3));
            var vertices = before.GetProperty("items");
            var sparse = client.Call(GeometryTool, new { tabId, nodeId, ids = new[] { 2, 0 } });
            Assert.That(sparse.GetProperty("items")[0].GetRawText(), Is.EqualTo(vertices[2].GetRawText()));
            Assert.That(sparse.TryGetProperty("nextOffset", out _), Is.False);
            client.Reject(GeometryTool, new { tabId, nodeId, element = "invalid" });
            client.Reject(GeometryTool, new { tabId, nodeId, limit = 201 });
            client.Reject(GeometryTool, new { tabId, nodeId, ids = new[] { -1 } });
            client.Reject(GeometryTool, new { tabId, nodeId, ids = new[] { 0 }, offset = 1 });
            var vertexIds = new[] { 0, 2 };
            var translation = new[] { 0.01f, 0.02f, -0.01f };
            var uvOffset = new[] { 0.1f, -0.2f };
            foreach (var invalid in new[] { new[] { 0, 0 }, new[] { -1 }, Array.Empty<int>(), new[] { before.GetProperty("vertexCount").GetInt32() } })
                client.Reject(VerticesTool, new { tabId, nodeId, vertexIds = invalid, sourceSha256, translation });
            client.Reject(VerticesTool, new { tabId, nodeId, vertexIds, sourceSha256 });
            client.Reject(VerticesTool, new { tabId, nodeId, vertexIds, sourceSha256, uvOffset = new[] { 1 } });
            client.Reject(VerticesTool, new { tabId, nodeId, vertexIds, sourceSha256, translation = new[] { 70000, 0, 0 } });
            var plan = client.Call(VerticesTool, new { tabId, nodeId, vertexIds, sourceSha256, translation, uvOffset });
            Assert.That(plan.GetProperty("applied").GetBoolean(), Is.False);
            var expectedSha256 = PlanHash(plan);
            client.Reject(VerticesTool, new { tabId, nodeId, vertexIds, sourceSha256, translation, confirm = true, expectedSha256 });
            Assert.That(Read().GetRawText(), Is.EqualTo(before.GetRawText()));
            var edit = client.Call(VerticesTool, new { tabId, nodeId, vertexIds, sourceSha256, translation, uvOffset, confirm = true, expectedSha256 });
            Assert.That(edit.GetProperty("sample").GetRawText(), Is.EqualTo(plan.GetProperty("sample").GetRawText()));
            var after = Read();
            var modified = after.GetProperty("items");
            Assert.That(after.GetProperty("sourceSha256").GetString(), Is.Not.EqualTo(sourceSha256));
            Assert.That(modified[1].GetRawText(), Is.EqualTo(vertices[1].GetRawText()));
            foreach (var i in vertexIds)
            {
                foreach (var field in new[] { "normal", "uv1", "boneIndices", "weights" })
                    Assert.That(modified[i].GetProperty(field).GetRawText(), Is.EqualTo(vertices[i].GetProperty(field).GetRawText()));
                for (var axis = 0; axis < 3; axis++)
                    Assert.That(modified[i].GetProperty("position")[axis].GetSingle(),
                        Is.EqualTo(vertices[i].GetProperty("position")[axis].GetSingle() + translation[axis]).Within(0.00001f));
                for (var axis = 0; axis < 2; axis++)
                    Assert.That(modified[i].GetProperty("uv")[axis].GetSingle(),
                        Is.EqualTo(vertices[i].GetProperty("uv")[axis].GetSingle() + uvOffset[axis]).Within(0.00001f));
            }
            Assert.That(client.Reject(VerticesTool, new { tabId, nodeId, vertexIds, sourceSha256, translation, uvOffset, confirm = true, expectedSha256 }),
                Does.Contain("stale sourceSha256"));
            var undoId = EditId(edit);
            client.Call("ae_kitbash_undo", new { tabId, undoId });
            Assert.That(Read().GetRawText(), Is.EqualTo(before.GetRawText()));
            client.Call("ae_kitbash_redo", new { tabId, undoId });
            Assert.That(Read().GetRawText(), Is.EqualTo(after.GetRawText()));
        }
        finally { CloseFixtureModel(); }
    }

    [TestCase("split")]
    [TestCase("copy")]
    [TestCase("remove")]
    public void FaceEditingPreservesIndicesThroughSaveAndReplay(string action)
    {
        var (packId, original, tabId, nodeId) = GeometryFixture();
        try
        {
            var hash = client.Call("ae_asset_info", new { packId, path = original }).GetProperty("sha256").GetString();
            var faceIds = new[] { 0, 2, 4 };
            JsonElement Read(string node) => client.Call(GeometryTool, new { tabId, nodeId = node, element = "faces", limit = 5 });
            var before = Read(nodeId);
            var count = before.GetProperty("faceCount").GetInt32();
            static int[] OtherLevels(JsonElement scene) => scene.GetProperty("items").EnumerateArray()
                .Where(n => n.TryGetProperty("mesh", out var m) && m.GetProperty("lod").GetInt32() > 0)
                .Select(n => n.GetProperty("mesh").GetProperty("indices").GetInt32()).ToArray();
            var distant = OtherLevels(client.Call("ae_kitbash_scene", new { tabId }));
            var sourceSha256 = before.GetProperty("sourceSha256").GetString();
            foreach (var invalid in new[] { new[] { count }, new[] { 0, 0 }, new[] { -1 } })
                client.Reject(FacesTool, new { tabId, nodeId, faceIds = invalid, action, sourceSha256 });
            client.Reject(FacesTool, new { tabId, nodeId, faceIds, action = "invalid", sourceSha256 });
            if (action != "copy")
                client.Reject(FacesTool, new { tabId, nodeId, faceIds = Enumerable.Range(0, count).ToArray(), action, sourceSha256 });
            var plan = client.Call(FacesTool, new { tabId, nodeId, faceIds, action, sourceSha256 });
            Assert.That(plan.GetProperty("applied").GetBoolean(), Is.False);
            var expectedSha256 = PlanHash(plan);
            client.Reject(FacesTool, new { tabId, nodeId, faceIds = new[] { 1 }, action, sourceSha256, confirm = true, expectedSha256 });
            Assert.That(Read(nodeId).GetRawText(), Is.EqualTo(before.GetRawText()));
            var result = client.Call(FacesTool, new { tabId, nodeId, faceIds, action, sourceSha256, confirm = true, expectedSha256 });
            var output = result.GetProperty("nodeIds").Deserialize<string[]>()!;
            Assert.That(output.Length, Is.EqualTo(action == "split" ? 2 : 1));
            if (action == "copy")
                Assert.That(Read(nodeId).GetRawText(), Is.EqualTo(before.GetRawText()));
            else
                client.Reject(GeometryTool, new { tabId, nodeId });
            var expected = action switch
            {
                "copy" => new[] { count, faceIds.Length },
                "remove" => new[] { count - faceIds.Length },
                _ => new[] { count - faceIds.Length, faceIds.Length }
            };
            var active = action == "copy" ? new[] { nodeId, output.Single() } : output;
            var parts = active.Select(Read).ToArray();
            Assert.That(parts.Select(p => p.GetProperty("faceCount").GetInt32()), Is.EqualTo(expected));
            if (action != "remove")
            {
                var selected = parts[^1];
                foreach (var face in selected.GetProperty("items").EnumerateArray())
                {
                    var originalFace = before.GetProperty("items")[faceIds[face.GetProperty("faceId").GetInt32()]];
                    Assert.That(face.GetProperty("centroid").GetRawText(), Is.EqualTo(originalFace.GetProperty("centroid").GetRawText()));
                    Assert.That(face.GetProperty("area").GetSingle(), Is.EqualTo(originalFace.GetProperty("area").GetSingle()));
                    Assert.That(face.GetProperty("vertexIds").EnumerateArray().All(i => i.GetInt32() < selected.GetProperty("vertexCount").GetInt32()), Is.True);
                }
            }
            var undoId = EditId(result);
            client.Call("ae_kitbash_undo", new { tabId, undoId });
            Assert.That(Read(nodeId).GetRawText(), Is.EqualTo(before.GetRawText()));
            client.Call("ae_kitbash_redo", new { tabId, undoId });
            Assert.That(active.Select(n => Read(n).GetRawText()), Is.EqualTo(parts.Select(p => p.GetRawText())));
            var path = $"remapped-{action}.rigid_model_v2";
            var save = client.Call("ae_kitbash_save_model", new { tabId, packId, path });
            client.Call("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 = PlanHash(save) });
            var reopened = client.Call("ae_open_asset", new { packId, path, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
            try
            {
                var scene = client.Call("ae_kitbash_scene", new { tabId = reopened });
                Assert.That(OtherLevels(scene), Is.EqualTo(distant));
                var ids = scene.GetProperty("items").EnumerateArray()
                    .Where(n => n.TryGetProperty("mesh", out var m) && m.GetProperty("lod").GetInt32() == 0)
                    .Select(n => n.GetProperty("nodeId").GetString()).ToArray();
                Assert.That(ids.Length, Is.EqualTo(expected.Length));
                for (var i = 0; i < ids.Length; i++)
                {
                    var loaded = client.Call(GeometryTool, new { tabId = reopened, nodeId = ids[i], element = "faces", limit = 5 });
                    Assert.That(loaded.GetProperty("faceCount").GetInt32(), Is.EqualTo(expected[i]));
                    Assert.That(loaded.GetProperty("items").GetRawText(), Is.EqualTo(parts[i].GetProperty("items").GetRawText()));
                    for (var offset = 0; offset < expected[i]; offset += 200)
                    {
                        JsonElement Page(string tab, string node) => client.Call(GeometryTool, new
                            { tabId = tab, nodeId = node, element = "faces", offset, limit = 200 }).GetProperty("items");
                        Assert.That(Page(reopened!, ids[i]!).GetRawText(), Is.EqualTo(Page(tabId, active[i]).GetRawText()));
                    }
                }
            }
            finally
            {
                CloseFixtureModel();
                client.Call("ae_select_tab", new { tabId });
            }
            Assert.That(client.Call("ae_asset_info", new { packId, path = original }).GetProperty("sha256").GetString(), Is.EqualTo(hash));
        }
        finally { CloseFixtureModel(); }
    }

    [Test]
    public void VertexChangesSurviveHalfPrecisionSaveAndRejectCollapsedFaces()
    {
        var (packId, _, tabId, nodeId) = GeometryFixture();
        try
        {
            var face = client.Call(GeometryTool, new { tabId, nodeId, element = "faces", limit = 1 });
            var sourceSha256 = face.GetProperty("sourceSha256").GetString();
            var ids = face.GetProperty("items")[0].GetProperty("vertexIds").Deserialize<int[]>()!;
            JsonElement Read(string tab, string node) => client.Call(GeometryTool, new { tabId = tab, nodeId = node, ids }).GetProperty("items");
            var vertices = Read(tabId, nodeId);
            var collapse = Enumerable.Range(0, 3)
                .Select(i => vertices[1].GetProperty("position")[i].GetSingle() - vertices[0].GetProperty("position")[i].GetSingle()).ToArray();
            Assert.That(client.Reject(VerticesTool, new { tabId, nodeId, sourceSha256, vertexIds = new[] { ids[0] }, translation = collapse }),
                Does.Contain("collapse face"));
            var translation = new[] { 0.025f, 0.01f, 0.005f };
            var uvOffset = new[] { 0.123f, -0.03f };
            var plan = client.Call(VerticesTool, new { tabId, nodeId, sourceSha256, vertexIds = ids, translation, uvOffset });
            client.Call(VerticesTool, new { tabId, nodeId, sourceSha256, vertexIds = ids, translation, uvOffset, confirm = true, expectedSha256 = PlanHash(plan) });
            var expected = Read(tabId, nodeId);
            var path = $"edited-{Guid.NewGuid():N}.rigid_model_v2";
            var save = client.Call("ae_kitbash_save_model", new { tabId, packId, path });
            client.Call("ae_kitbash_save_model", new { tabId, packId, path, confirm = true, expectedSha256 = PlanHash(save) });
            var opened = client.Call("ae_open_asset", new { packId, path, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString()!;
            try
            {
                var mesh = client.Call("ae_kitbash_scene", new { tabId = opened }).GetProperty("items").EnumerateArray()
                    .Single(n => n.TryGetProperty("mesh", out var m) && m.GetProperty("lod").GetInt32() == 0);
                var loaded = Read(opened, mesh.GetProperty("nodeId").GetString()!);
                for (var i = 0; i < ids.Length; i++)
                    foreach (var field in new[] { "position", "uv" })
                    {
                        var stored = expected[i].GetProperty(field).EnumerateArray().Select(v => (float)Shared.ByteParsing.HalfConversion.FromFloat(v.GetSingle())).ToArray();
                        Assert.That(loaded[i].GetProperty(field).Deserialize<float[]>(), Is.EqualTo(stored), field);
                    }
            }
            finally
            {
                CloseFixtureModel();
                client.Call("ae_select_tab", new { tabId });
            }
        }
        finally { CloseFixtureModel(); }
    }

    private sealed class ManualEdit(string title) : IRedoableCommand
    {
        public int State { get; private set; }
        public string HintText => title;
        public bool IsMutation => true;
        public void Execute() => Redo();
        public void Redo() => State++;
        public void Undo() => State--;
    }

    [Test]
    public void ShaderControlsAreBoundToCurrentMeshAndReversible()
    {
        var (_,_,tabId,nodeId)=GeometryFixture();
        try
        {
            var snapshot=client.Call("ae_kitbash_shader",new {tabId,nodeId}).GetProperty("plan").GetProperty("before");
            var flag=snapshot.EnumerateObject().First(x=>x.Name.EndsWith(".UseAlpha"));
            var values=new Dictionary<string,bool> { [flag.Name]=!flag.Value.GetBoolean() };
            var plan=client.Call("ae_kitbash_shader",new {tabId,nodeId,values});
            client.Reject("ae_kitbash_shader",new {tabId,nodeId,values,confirm=true,expectedSha256="stale"});
            var edit=client.Call("ae_kitbash_shader",new {tabId,nodeId,values,confirm=true,expectedSha256=PlanHash(plan)});
            Assert.That(client.Call("ae_kitbash_shader",new {tabId,nodeId}).GetProperty("plan").GetProperty("before").GetProperty(flag.Name).GetBoolean(),
                Is.EqualTo(!flag.Value.GetBoolean()));
            client.Call("ae_kitbash_undo",new {tabId,undoId=EditId(edit)});
            Assert.That(JsonElement.DeepEquals(snapshot,client.Call("ae_kitbash_shader",new {tabId,nodeId}).GetProperty("plan").GetProperty("before")),Is.True);
        }
        finally { CloseFixtureModel(); }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ClosingRevertedKitbashRequiresAnUninterruptedOwnerUndo(bool panelChanged)
    {
        var (_, _, tabId, nodeId) = GeometryFixture();
        var manager = host.GetRequiredService<IEditorManager>();
        var tab = ui.Invoke(() => manager.GetAllEditors()[manager.GetCurrentEditor()]);
        try
        {
            var edit = client.Call("ae_kitbash_transform", new { tabId, nodeIds = new[] { nodeId }, translation = new[] { 1, 0, 0 } });
            var close = new { tabId, confirm = true, closeReverted = true };
            client.Reject("ae_close_tab", close);
            if (panelChanged)
                ui.Invoke(() => ((ISaveableEditor)tab).HasUnsavedChanges = true);
            client.Call("ae_kitbash_undo", new { tabId, undoId = EditId(edit) });
            var state = client.Call("ae_editor_state", new { tabId });
            Assert.That(state.GetProperty("canClose").GetBoolean(), Is.False);
            Assert.That(state.GetProperty("canCloseReverted").GetBoolean(), Is.EqualTo(!panelChanged));
            using var other = new StdioClient(Plugin);
            other.Reject("ae_close_tab", close);
            client.Reject("ae_close_tab", new { tabId, confirm = true });
            if (panelChanged)
                client.Reject("ae_close_tab", close);
            else
                Assert.That(client.Call("ae_close_tab", close).GetProperty("closingReverted").GetBoolean(), Is.True);
        }
        finally
        {
            if (ui.Invoke(() => manager.GetAllEditors().Contains(tab))) CloseFixtureModel();
        }
    }

    [Test]
    public void ReplayIsBoundToTabSessionAndUninterruptedHistory()
    {
        var (_, _, tabId, nodeId) = GeometryFixture();
        try
        {
            var manager = host.GetRequiredService<IEditorManager>();
            var history = ui.Invoke(() => host.GetRequiredService<IScopeRepository>()
                .GetRequiredService<CommandManager>(manager.GetAllEditors()[manager.GetCurrentEditor()]));
            string Move(int x) => EditId(client.Call("ae_kitbash_transform", new { tabId, nodeIds = new[] { nodeId }, translation = new[] { x, 0, 0 } }));
            void Undo(string id) => client.Call("ae_kitbash_undo", new { tabId, undoId = id });
            void Redo(string id) => client.Call("ae_kitbash_redo", new { tabId, undoId = id });
            void Refuse(string id) => client.Reject("ae_kitbash_redo", new { tabId, undoId = id });

            var first = Move(1);
            var second = Move(2);
            using var other = new StdioClient(Plugin);
            other.Reject("ae_kitbash_undo", new { tabId, undoId = second });
            Undo(second);
            other.Reject("ae_kitbash_redo", new { tabId, undoId = second });
            var another = client.Call("ae_open_editor", new { editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
            client.Reject("ae_kitbash_redo", new { tabId = another, undoId = second });
            Refuse(second);
            client.Call("ae_close_tab", new { tabId = another, confirm = true });
            client.Call("ae_select_tab", new { tabId });
            Undo(first);
            Refuse(second);
            Redo(first);
            Redo(second);
            Refuse(second);

            // Even a native command with the same text must not look like this MCP edit.
            var manual = new ManualEdit(ui.Invoke(history.GetUndoHint));
            ui.Invoke(() => history.ExecuteCommand(manual));
            client.Reject("ae_kitbash_undo", new { tabId, undoId = second });
            Assert.That(manual.State, Is.EqualTo(1));
            ui.Invoke(() => Assert.That(history.TryUndo(), Is.True));
            Refuse(second);
            Assert.That(manual.State, Is.Zero);
            Undo(second);
            ui.Invoke(() => Assert.That(history.TryUndo(), Is.True));
            Refuse(second);
            ui.Invoke(() => Assert.That(history.TryRedo(), Is.True));
            Refuse(second);
            var newer = Move(3);
            Refuse(second);
            Undo(newer);
            ui.Invoke(() => history.ExecuteCommand(manual, isUndoable: false));
            Refuse(newer);
            Assert.That(manual.State, Is.EqualTo(1));
        }
        finally { CloseFixtureModel(); }
    }
}
