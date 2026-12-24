using System.IO;
using GameWorld.Core.Rendering;
using GameWorld.Core.WpfWindow;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.ToolCreation;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    // Run before any game fixture is installed. In particular AE's audio explorer would otherwise
    // try to build an on-disk audio cache for a fake game container.
    [Test, Order(0)]
    public void BuiltInEditorEntryPoints()
    {
        Assert.That(ui.Invoke(() => Packs.GetActiveGamePackFileContainers().Any(p => p.IsCaPackFile)), Is.False);
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        var caps = client.Call("ae_get_capabilities");
        var registrations = client.Call("ae_list_editors").GetProperty("editors").EnumerateArray().ToArray();
        Assert.That(registrations.Length, Is.EqualTo(22));
        Assert.That(caps.GetProperty("editorCount").GetInt32(), Is.EqualTo(registrations.Length));
        Assert.That(caps.GetProperty("opensWithoutFile").GetArrayLength(), Is.EqualTo(19));
        Assert.That(caps.GetProperty("opensWithFile").GetArrayLength(), Is.EqualTo(15));
        Assert.That(caps.GetProperty("acceptsImports").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "Kitbash_Editor" }));
        var manager = host.GetRequiredService<IEditorManager>();
        int closed = 0, manual = 0;
        foreach (var registration in registrations)
        {
            var editorId = registration.GetProperty("editorId").GetString()!;
            var entry = client.Call("ae_editor_capabilities", new { editorId });
            Assert.That(entry.GetProperty("editor").GetRawText(), Is.EqualTo(registration.GetRawText()), editorId);
            Assert.That(registration.GetProperty("localizedName").GetString(), Is.Not.Empty);
            Assert.That(entry.GetProperty("canOpenWithFile").GetBoolean(), Is.EqualTo(registration.GetProperty("opensWithFile").GetBoolean()));
            Assert.That(entry.GetProperty("canOpenWithoutFile").GetBoolean(), Is.EqualTo(registration.GetProperty("showInToolsMenu").GetBoolean()));
            if (!entry.GetProperty("canOpenWithoutFile").GetBoolean())
            {
                Assert.That(client.Reject("ae_open_editor", new { editorId }), Does.Contain("ae_open_asset"));
                continue;
            }
            TestContext.Out.WriteLine($"Opening menu editor {editorId}");
            var opened = client.Call("ae_open_editor", new { editorId });
            var tabId = opened.GetProperty("tabId").GetString();
            var tab = ui.Invoke(() => manager.GetAllEditors()[manager.GetCurrentEditor()]);
            try
            {
                Assert.That(opened.GetProperty("editorId").GetString(), Is.EqualTo(editorId));
                Assert.That(opened.GetProperty("selected").GetBoolean(), Is.True);
                var state = client.Call("ae_editor_state", new { tabId });
                Assert.That(state.GetProperty("ownedBySession").GetBoolean(), Is.True);
                Assert.That(state.GetProperty("tab").GetRawText(), Is.EqualTo(opened.GetRawText()));
                if (editorId is "Csc_Editor" or "Vfx_Editor" or "SuperView_Editor")
                {
                    client.Call("ae_scene_playback", new { tabId });
                    if (editorId == "Vfx_Editor")
                    {
                        var paused = client.Call("ae_scene_playback", new { tabId, action = "seek", seconds = 0.25, loop = true, speed = 1.5 });
                        Assert.That(paused.GetProperty("playing").GetBoolean(), Is.False);
                    }
                }
                var tracked = opened.GetProperty("tracksChanges").GetBoolean();
                Assert.That(state.GetProperty("canClose").GetBoolean(), Is.EqualTo(tracked && !opened.GetProperty("modified").GetBoolean()));
                if (state.GetProperty("canClose").GetBoolean())
                {
                    Assert.That(client.Call("ae_close_tab", new { tabId, confirm = true }).GetProperty("closed").GetBoolean(), Is.True);
                    client.Reject("ae_editor_state", new { tabId });
                    closed++;
                }
                else
                {
                    Assert.That(client.Reject("ae_close_tab", new { tabId, confirm = true }), Does.Contain("unsaved changes"));
                    Assert.That(state.GetProperty("canCloseUntracked").GetBoolean(), Is.True);
                    client.Call("ae_close_tab", new { tabId, confirm = true, allowUntracked = true });
                    manual++;
                }
            }
            finally
            {
                ui.Invoke(() =>
                {
                    if (manager.GetAllEditors().Contains(tab))
                        manager.CloseTool(tab); // test host cleans up untracked tabs
                });
            }
        }
        client.Reject("ae_open_editor", new { editorId = "unknown" });
        TestContext.Out.WriteLine($"Built-in menu tabs: {closed} closed by MCP, {manual} explicitly closed without tracking.");
        Assert.That((closed, manual), Is.EqualTo((13, 6)));
        client.Reject("ae_editor_capabilities", new { editorId = "unknown" });
        Assert.That(client.Call("ae_list_tabs").GetProperty("tabs").GetArrayLength(), Is.Zero);
    }

    [TestCase("XML_Anim_Editor", "humanoid01.anim")]
    [TestCase("XML_InvBoneEditor", "humanoid01.bone_inv_trans_mats")]
    [TestCase("XML_VariantMesh_Editor", "car_pylos_black.variantmeshdefinition")]
    public void FileOnlyEditorEntryPoints(string editorId, string fileName)
    {
        var sample = Directory.EnumerateFiles(Path.Combine(Root, "TheAssetEditor", "Data"), fileName, SearchOption.AllDirectories)
            .OrderBy(f => f).First();
        File.Copy(sample, Path.Combine(exchange, fileName));
        var packId = NewPack();
        var path = "viewer/" + fileName;
        client.Call("ae_import_asset", new { packId, path, fileName });
        var info = client.Call("ae_asset_info", new { packId, path });
        Assert.That(info.GetProperty("editorIds").EnumerateArray().Select(x => x.GetString()), Does.Contain(editorId));
        var opened = client.Call("ae_open_asset", new { packId, path, editorId });
        Assert.That(opened.GetProperty("editorId").GetString(), Is.EqualTo(editorId));
        var tabId = opened.GetProperty("tabId").GetString();
        var state = client.Call("ae_editor_state", new { tabId });
        Assert.That(state.GetProperty("tab").GetProperty("files")[0].GetProperty("packId").GetString(), Is.EqualTo(packId));
        client.Call("ae_close_tab", new { tabId, confirm = true });
        Assert.That(client.Call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString(),
            Is.EqualTo(info.GetProperty("sha256").GetString()));
    }

    [Test]
    public void SessionCannotCloseAnotherClientsTabOrDiscardChanges()
    {
        var packId = NewPack();
        const string path = "view/session.txt";
        var args = new { packId, path, editorId = "XML_Editor" };
        client.Call("ae_write_text", new { packId, path, text = "sample" });
        var tabId = client.Call("ae_open_asset", args).GetProperty("tabId").GetString();
        var close = new { tabId, confirm = true };
        Assert.That(client.Reject("ae_close_tab", new { tabId, confirm = false }), Does.Contain("confirm=true"));
        using var other = new StdioClient(Plugin);
        Assert.That(other.Call("ae_open_asset", args).GetProperty("tabId").GetString(), Is.EqualTo(tabId));
        var state = other.Call("ae_editor_state", new { tabId, packId, path });
        Assert.That(state.GetProperty("ownedBySession").GetBoolean(), Is.False);
        Assert.That(state.GetProperty("canImport").GetBoolean(), Is.False);
        Assert.That(other.Reject("ae_close_tab", close), Does.Contain("this MCP session"));
        Assert.That(client.Reject("ae_editor_state", new { tabId, packId }), Does.Contain("both"));
        var manager = host.GetRequiredService<IEditorManager>();
        var tab = ui.Invoke(() => manager.GetAllEditors()[manager.GetCurrentEditor()]);
        var text = tab.GetType().GetProperty("Text")!;
        ui.Invoke(() => text.SetValue(tab, "unsaved text"));
        Assert.That(client.Call("ae_editor_state", new { tabId }).GetProperty("canClose").GetBoolean(), Is.False);
        Assert.That(client.Reject("ae_close_tab", close), Does.Contain("unsaved changes"));
        Assert.That(ui.Invoke(() => text.GetValue(tab)), Is.EqualTo("unsaved text"));
        ui.Invoke(() => text.SetValue(tab, "sample"));
        var second = client.Call("ae_open_editor", new { editorId = "XML_Editor" }).GetProperty("tabId").GetString();
        Assert.That(client.Call("ae_editor_state", new { tabId }).GetProperty("tab").GetProperty("selected").GetBoolean(), Is.False);
        var result = client.Call("ae_close_tab", close);
        Assert.That(result.GetProperty("selectedTabId").GetString(), Is.EqualTo(second));
        client.Reject("ae_close_tab", close);
        client.Call("ae_close_tab", new { tabId = second, confirm = true });
    }

    [Test]
    public void ExistingAndRepurposedTabsStayInAE()
    {
        var packId = NewPack();
        const string path = "view/manual.txt";
        client.Call("ae_write_text", new { packId, path, text = "manual" });
        var manager = host.GetRequiredService<IEditorManager>();
        var file = ui.Invoke(() => Packs.GetEditablePack()!.FindFile(path.Replace('/', '\\'))!);
        var manual = ui.Invoke(() => manager.CreateFromFile(file, new EditorId("XML_Editor")));
        try
        {
            var existing = client.Call("ae_open_asset", new { packId, path, editorId = "XML_Editor" });
            var tabId = existing.GetProperty("tabId").GetString();
            Assert.That(client.Reject("ae_close_tab", new { tabId, confirm = true }), Does.Contain("this MCP session"));
        }
        finally { ui.Invoke(() => manager.CloseTool(manual)); }

        var blank = client.Call("ae_open_editor", new { editorId = "XML_Editor" });
        var repurposed = ui.Invoke(() => manager.GetAllEditors()[manager.GetCurrentEditor()]);
        try
        {
            ui.Invoke(() => ((IFileEditor)repurposed).LoadFile(file));
            var tabId = blank.GetProperty("tabId").GetString();
            Assert.That(client.Reject("ae_close_tab", new { tabId, confirm = true }), Does.Contain("files in this tab"));
        }
        finally { ui.Invoke(() => manager.CloseTool(repurposed)); }
    }
}
