using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using AssetEditor.Hosting;
using AssetEditor.Hosting.Plugins;
using AssetEditor.Services;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Input;
using GameWorld.Core.Components.Rendering;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.Rendering;
using GameWorld.Core.WpfWindow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xna.Framework.Graphics;
using Moq;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Models.Containers;
using Shared.Core.PackFiles.Utility;
using Shared.Core.Plugins;
using Shared.Core.Services;
using Shared.Core.Settings;
using Shared.Core.ToolCreation;
using Shared.CoreLog;
using Shared.Ui.Common;
using Test.TestingUtility.Shared;
using Xna = Microsoft.Xna.Framework;

namespace Test.AssetEditorMCP;

[NonParallelizable]
public sealed partial class HostTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    private static readonly string BuildFolder = Path.Combine(
        Environment.GetEnvironmentVariable("AE_MCP_DEV_PLUGINS") ?? Path.Combine(Root, "DevPlugins"), "asset-editor-mcp");
    private string Plugin = Environment.GetEnvironmentVariable("AE_MCP_TEST_FOLDER") ?? BuildFolder;
    private readonly string exchange = Path.Combine(Root, ".local", Guid.NewGuid().ToString("N"));
    private Dispatcher ui = null!;
    private Thread thread = null!;
    private IServiceProvider host = null!;
    private StdioClient client = null!;
    private IStartupTask start = null!;
    private IPackFileService Packs => host.GetRequiredService<IPackFileService>();
    private ApplicationSettings Settings => host.GetRequiredService<ApplicationSettingsService>().CurrentSettings;
    private readonly Dictionary<string, string?> previous = [];

    private void SetEnv(string name, string? value)
    {
        previous.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    [OneTimeSetUp]
    public void Boot()
    {
        Directory.CreateDirectory(exchange);
        Logging.Configure(Serilog.Events.LogEventLevel.Error, exchange);
        if (Environment.GetEnvironmentVariable("AE_MCP_TEST_ARCHIVE") is { Length: > 0 } archive)
            Plugin = InstallTestPackage(archive).GetAwaiter().GetResult();
        SetEnv("ASSETEDITOR_MCP_EXCHANGE", Environment.GetEnvironmentVariable("AE_MCP_TEST_NO_EXCHANGE") == "1" ? null : exchange);
        SetEnv("ASSETEDITOR_MCP_CLIENT_KEY", null);
        SetEnv("ASSETEDITOR_MCP_ALLOW_UI", "1");
        SetEnv("ASSETEDITOR_MCP_ALLOW_WRITE", "1");
        var ready = new TaskCompletionSource<Dispatcher>();
        thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ui = ready.Task.Result;
        ui.Invoke(() =>
        {
            var configuration = typeof(HostTests).Assembly.GetCustomAttributes(false)
                .OfType<System.Reflection.AssemblyConfigurationAttribute>().Single().Configuration;
            var builtins = Path.Combine(Root, "TheAssetEditor", "AssetEditor", "bin", configuration, "net10.0-windows", "Plugins");
            var config = new DependencyInjectionConfig(AssetEditorHost.CreateSetup(), loadResources: false,
                pluginSearchPaths: Environment.GetEnvironmentVariable("AE_MCP_PEER_PLUGINS") is string peerRoot
                    ? [Plugin, ..Directory.GetDirectories(peerRoot)] : [Plugin], builtInPluginsFolder: builtins);
            var dialogs = new Mock<IMessageDialogs>(MockBehavior.Strict);
            dialogs.Setup(d => d.ShowWaitCursor()).Returns(() => Mock.Of<IWaitCursor>());
            host = config.Build(true, services =>
            {
                services.AddSingleton(dialogs.Object);
                services.AddSingleton(Mock.Of<IStandardDialogs>());
                services.AddSingleton(Mock.Of<IPackFileDialogs>());
                services.AddSingleton<ILongRunningTaskRunner, TestLongRunningTaskRunner>();
                services.AddScoped<IWpfGame>(_ => new WpfGameMock());
                services.AddScoped(_ => Mock.Of<IKeyboardComponent>());
                services.AddScoped(_ => Mock.Of<IMouseComponent>());
                services.AddSingleton<IWindowsKeyboard, TestKeyboard>();
            });
            var failures = config.Catalog.Plugins.Where(p => p.Status != PluginStatus.Loaded).ToArray();
            Assert.That(failures, Is.Empty, string.Join("\n", failures.Select(p => p.Id + " " + p.Message)));
            var record = config.Catalog.Plugins.Single(p => p.Id == "asset-editor-mcp");
            Assert.That(record.Warnings, Is.Empty);
            Assert.That(record.BuiltForVersion, Is.EqualTo(AssetEditorHost.Version));
            host.GetRequiredService<LocalizationManager>().LoadLanguage("cn");
            Settings.EnableDirectPackEditing = true;
            // No application windows, user settings, audio cache, updater or stock IPC startup.
            var registration = host.GetServices<StartupTaskRegistration>().Single(x => x.TaskType.Assembly == record.Assembly);
            start = (IStartupTask)host.GetRequiredService(registration.TaskType);
        });
        client = new StdioClient(Plugin);
    }

    [SetUp]
    public void Start()
    {
        if (TestContext.CurrentContext.Test.MethodName is not (nameof(DefaultIsReadOnly) or nameof(DeveloperReadOnlyLaunchCannotBypassIndividualMode)))
            ui.Invoke(start.Run);
    }

    [Test, Order(-1)]
    public void DefaultIsReadOnly()
    {
        SetEnv("ASSETEDITOR_MCP_ALLOW_UI", null);
        SetEnv("ASSETEDITOR_MCP_ALLOW_WRITE", null);
        IServiceProvider? readOnly = null;
        try
        {
            ui.Invoke(() =>
            {
                var plugin = PluginActivator.CreatePlugin(start.GetType().Assembly)!;
                var config = new DependencyInjectionConfig(null, false, [plugin]);
                readOnly = config.Build(false);
                Assert.That(StartupTasks.RunAll(readOnly), Is.Empty);
            });
            Assert.That(client.Reject("ae_status", new { }), Does.Contain("access is off"));
            Assert.That(client.Reject("ae_list_packs", new { }), Does.Contain("access is off"));
            var service = readOnly!.GetRequiredService<ApplicationSettingsService>();
            var registration = readOnly!.GetServices<PluginSettingsPageRegistration>().Single(p => p.PluginId == "asset-editor-mcp");
            var copy = ui.Invoke(() => service.CreatePluginSettingsCopy(registration.PluginId, registration.SettingsType));
            void Set(string property, object value) => registration.SettingsType.GetProperty(property)!.SetValue(copy, value);
            void Apply() => ui.Invoke(() => Assert.That(service.ApplyPluginSettings(registration.PluginId, copy), Is.True));
            Set("Enabled", true);
            Assert.That(client.Reject("ae_status", new { }), Does.Contain("access is off"));
            Apply();
            var status = client.Call("ae_status");
            Assert.That(status.GetProperty("accessSource").GetString(), Is.EqualTo("settings"));
            Assert.That(status.GetProperty("allowWrite").GetBoolean(), Is.False);
            Assert.That(status.GetProperty("allowUi").GetBoolean(), Is.False);
            var readTools = client.Call("ae_get_capabilities").GetProperty("tools").EnumerateArray().ToArray();
            foreach (var tool in readTools)
                Assert.That(tool.GetProperty("permitted").GetBoolean(), Is.EqualTo(!tool.GetProperty("requiresUi").GetBoolean()
                    && !tool.GetProperty("requiresWrite").GetBoolean()), tool.GetProperty("name").GetString());
            Assert.That(client.Reject("ae_open_editor", new { editorId = "XML_Editor" }), Does.Contain("ALLOW_UI"));
            Assert.That(client.Reject("ae_close_tab", new { tabId = "x", confirm = true }), Does.Contain("ALLOW_UI"));
            Assert.That(client.Reject("ae_create_pack", new { name = "denied" }), Does.Contain("Read-only"));
            Assert.That(client.Reject(Workflow, new { targetPackId = "x", steps = Array.Empty<object>() }), Does.Contain("Read-only"));
            Assert.That(client.Reject(BuildMod, new { packId = "x", receipt = Array.Empty<object>(), fileName = "denied.pack" }), Does.Contain("Read-only"));
            Assert.That(client.Reject("ae_vmd_save_composition", new { packId = "x", path = "a.variantmeshdefinition", targetPackId = "y",
                targetPath = "b.variantmeshdefinition", sourceSha256 = "x" }), Does.Contain("Read-only"));
            Assert.That(client.Reject("ae_vmd_edit", new { packId = "x", path = "a.variantmeshdefinition", targetPackId = "y",
                targetPath = "b.variantmeshdefinition", sourceSha256 = "x", changes = new[] { new { nodeId = 1, action = "remove" } } }),
                Does.Contain("Read-only"));
            Assert.That(client.Reject("ae_kitbash_sync_material", new { tabId = "x", sourceNodeId = "x" }), Does.Contain("UI"));
            Assert.That(client.Reject("ae_open_asset", new { packId = "denied", path = "bad" }), Does.Contain("ALLOW_UI"));
            client.Reject("ae_save_pack", new { packId = "denied", confirm = true });
            foreach (var tool in new[] { "ae_kitbash_select", "ae_kitbash_copy", "ae_kitbash_merge", "ae_kitbash_transform", "ae_kitbash_set_material", "ae_kitbash_generate_lods" })
                Assert.That(client.Reject(tool, new { tabId = "denied", nodeIds = new[] { "x" }, confirm = true }), Does.Contain("UI"));
            Assert.That(client.Reject("ae_kitbash_save_model", new { tabId = "x", packId = "x", path = "x.wsmodel", confirm = true }), Does.Contain("UI"));
            Assert.That(client.Reject("ae_kitbash_undo", new { tabId = "denied", undoId = "x" }), Does.Contain("UI"));
            Assert.That(client.Reject("ae_kitbash_redo", new { tabId = "denied", undoId = "x" }), Does.Contain("UI"));
            Assert.That(client.Reject("ae_kitbash_edit_vertices", new { tabId = "x", nodeId = "y", vertexIds = new[] { 0 },
                sourceSha256 = "test" }), Does.Contain("UI"));
            Assert.That(client.Reject("ae_kitbash_edit_faces", new { tabId = "x", nodeId = "y", faceIds = new[] { 0 },
                action = "remove", sourceSha256 = "test" }), Does.Contain("UI"));
            Set("AllowUi", true);
            Set("ExchangeFolder", exchange);
            Apply();
            var uiOnly = client.Call("ae_status");
            Assert.That(client.Call("ae_get_capabilities").GetProperty("tools").EnumerateArray()
                .All(t => t.GetProperty("permitted").GetBoolean() == !t.GetProperty("requiresWrite").GetBoolean()), Is.True);
            Assert.That(client.Reject("ae_import_into_tab", new { tabId = "x", packId = "y", path = "z" }), Does.Contain("Read-only"));
            Assert.That(uiOnly.GetProperty("allowUi").GetBoolean(), Is.True);
            Assert.That(uiOnly.GetProperty("allowWrite").GetBoolean(), Is.False);
            Assert.That(uiOnly.GetProperty("exchangeFolder").GetString(), Is.EqualTo(exchange));
            Set("AllowWrite", true);
            Set("AllowUi", false);
            Apply();
            Assert.That(client.Call("ae_status").GetProperty("allowWrite").GetBoolean(), Is.True);
            Assert.That(client.Call("ae_get_capabilities").GetProperty("tools").EnumerateArray()
                .All(t => t.GetProperty("permitted").GetBoolean() == !t.GetProperty("requiresUi").GetBoolean()), Is.True);
            Set("Enabled", false);
            Apply();
            Assert.That(client.Reject("ae_list_editors", new { }), Does.Contain("access is off"));
            Assert.That(client.Reject("ae_create_pack", new { name = "denied" }), Does.Contain("access is off"));
        }
        finally
        {
            ui.Invoke(() => (readOnly as IDisposable)?.Dispose());
            SetEnv("ASSETEDITOR_MCP_ALLOW_UI", "1");
            SetEnv("ASSETEDITOR_MCP_ALLOW_WRITE", "1");
            Assert.That(SpinWait.SpinUntil(() => !Directory.EnumerateFiles(@"\\.\pipe\")
                .Any(s => s.Contains("AssetEditorMCP.") && s.EndsWith("." + Environment.ProcessId)), 3000), Is.True);
        }
    }

    [OneTimeTearDown]
    public void Stop()
    {
        try { client?.Dispose(); }
        finally
        {
            if (ui != null)
            {
                ui.Invoke(() => (host as IDisposable)?.Dispose());
                ui.InvokeShutdown();
                thread.Join(TimeSpan.FromSeconds(5));
            }
            foreach (var (name, value) in previous)
                Environment.SetEnvironmentVariable(name, value);
        }
    }

    private string NewPack() => client.Call("ae_create_pack", new { name = Guid.NewGuid().ToString("N") })
        .GetProperty("packId").GetString()!;

    [Test, Explicit("Requires a local Warhammer III install and an up-to-date AE cache.")]
    public void InstalledWarhammerLibrary()
    {
        var data = Environment.GetEnvironmentVariable("AE_MCP_WH3_DATA") ?? throw new InvalidOperationException("Specify AE_MCP_WH3_DATA.");
        Assert.That(File.Exists(Path.Combine(data, "manifest.txt")), Is.True);
        var projectDir = Directory.CreateDirectory(Path.Combine(exchange, "wh3-project")).FullName;
        var original = ui.Invoke(() => (Settings.GameDirectories, Settings.EnableDirectPackEditing,
            Containers: Packs.GetActiveGamePackFileContainers().ToArray(), Editable: Packs.GetEditablePack()));
        try
        {
            ui.Invoke(() =>
            {
                Settings.GameDirectories = [new(Game.Warhammer3, data)];
                Settings.EnableDirectPackEditing = false;
                // A strict dialog mock refuses to confirm rebuilding the user's game cache.
                var game = host.GetRequiredService<IPackFileContainerLoader>().CreateFromGame(PackFileContainerType.Database);
                Assert.That(game, Is.Not.Null, "The AE Warhammer III cache must already be up to date.");
                Assert.That(Packs.AddContainer(game!), Is.Not.Null);
                var project = new SystemFolderContainer(projectDir, Game.Warhammer3, host.GetRequiredService<IFileSystemAccess>());
                Assert.That(Packs.AddContainer(project), Is.Not.Null);
                Packs.SetEditablePack(project);
            });
            if (Environment.GetEnvironmentVariable("AE_MCP_CODEX_EXE") is { Length: > 0 } codex)
                RunIsolatedCodex(codex, CheckInstalledModels);
            else
                CheckInstalledModels(client.Call);
        }
        finally
        {
            ui.Invoke(() =>
            {
                Settings.GameDirectories = original.GameDirectories;
                Settings.EnableDirectPackEditing = original.EnableDirectPackEditing;
                foreach (var added in Packs.GetActiveGamePackFileContainers().Except(original.Containers).Reverse().ToArray())
                    Packs.UnloadPackContainer(added);
                if (original.Editable != null)
                    Packs.SetEditablePack(original.Editable);
            });
        }
    }

    private void CheckInstalledModels(Func<string, object, JsonElement> call)
    {
        var packs = call("ae_list_packs", new { }).GetProperty("packs").EnumerateArray().ToArray();
        var library = packs.Single(p => p.GetProperty("type").GetString() == "Database" && p.GetProperty("isCaPackFile").GetBoolean());
        var packId = library.GetProperty("packId").GetString()!;
        var variants = call("ae_search_assets", new { packId, query = "celestial_general", extension = "variantmeshdefinition", limit = 20 });
        Assert.That(variants.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("path").GetString()), Does.Contain(OriginalVariant));
        Assert.That(library.GetProperty("isReadOnly").GetBoolean(), Is.True);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var matches = call("ae_search_assets", new { packId, query = "celestial_general", extension = "wsmodel", limit = 100 });
        timer.Stop();
        var models = matches.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("path").GetString()!).ToArray();
        TestContext.Out.WriteLine($"WH3 {library.GetProperty("files")} entries, {models.Length} models in page, search {timer.ElapsedMilliseconds} ms.");
        var path = models.Single(p => p.EndsWith(@"\cth_celestial_general_body_01.wsmodel", StringComparison.OrdinalIgnoreCase));
        var model = call("ae_inspect_asset", new { packId, path });
        var geometry = model.GetProperty("geometryPath").GetString()!;
        var material = model.GetProperty("materialList")[0].GetProperty("materialPath").GetString()!;
        foreach (var relative in new[] { geometry, material })
        {
            var resolved = call("ae_resolve_asset", new { path = relative });
            Assert.That(resolved.GetProperty("packId").GetString(), Is.EqualTo(packId));
        }
        var info = call("ae_inspect_asset", new { packId, path = geometry });
        var mat = call("ae_inspect_asset", new { packId, path = material });
        Assert.That(info.GetProperty("lods").GetArrayLength(), Is.Positive);
        Assert.That(mat.GetProperty("textures").EnumerateObject().Any(), Is.True);
        TestContext.Out.WriteLine($"WSModel {path}, geometry {geometry}, material {material}, LODs {info.GetProperty("lods").GetArrayLength()}.");
        var animationPaths = call("ae_search_assets", new { packId, query = "humanoid01.anim", extension = "anim", limit = 30 });
        var animation = animationPaths.GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("path").GetString()!)
            .Single(p => p.Equals(@"animations\skeletons\humanoid01.anim", StringComparison.OrdinalIgnoreCase));
        var header = call("ae_inspect_asset", new { packId, path = animation });
        Assert.That(header.GetProperty("skeletonName").GetString(), Is.EqualTo("humanoid01"));
        TestContext.Out.WriteLine($"Animation {animation}, skeleton {header.GetProperty("skeletonName")}, version {header.GetProperty("version")}.");
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        var testPack = packs.Single(p => p.GetProperty("selected").GetBoolean());
        var testId = testPack.GetProperty("packId").GetString()!;
        CheckGameWorkflow(call, packId, testId);
        if (Environment.GetEnvironmentVariable("AE_MCP_CODEX_EXE") == null)
            CheckRiggedExchange(packId, path, testId);
        CheckProductionAssets(packId, testId, geometry);
        CheckGameEffect(call, packId, testId);
        CheckGameScenes(call, packId, testId);
        CheckGameAudio(call, packId, testId);
        CheckGameAnimations(call, testId);
        CheckGameRig(call, packId, animation, testId);
        CheckGameMotion(call, packId, testId);
        var inputHash = call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString();
        var tabId = call("ae_open_asset", new { packId, path, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
        ModelCopy saved;
        try
        {
            var before = call("ae_kitbash_scene", new { tabId });
            var bodyPixels = RenderKitbash("kitbash-body");
            DistantViews(call, tabId, bodyOnly: true);
            var reference = models.Single(p => p.EndsWith(@"\cth_celestial_general_head_02.wsmodel", StringComparison.OrdinalIgnoreCase));
            var stateBefore = call("ae_editor_state", new { tabId, packId, path = reference });
            Assert.That(stateBefore.GetProperty("canImport").GetBoolean(), Is.True);
            Assert.That(stateBefore.GetProperty("ownedBySession").GetBoolean(), Is.True);
            call("ae_import_into_tab", new { packId, path = reference, tabId });
            var after = call("ae_kitbash_scene", new { tabId });
            Assert.That(after.GetProperty("referenceCount").GetInt32(), Is.EqualTo(before.GetProperty("referenceCount").GetInt32() + 1));
            Assert.That(Geometry(after), Is.GreaterThan(Geometry(before)));
            var combinedPixels = RenderKitbash("kitbash-reference");
            Assert.That(bodyPixels, Is.Positive, "Kitbash rendered an empty body.");
            Assert.That(combinedPixels, Is.GreaterThan(bodyPixels), "The head did not extend the rendered silhouette.");
            TestContext.Out.WriteLine($"Kitbash opaque pixels {bodyPixels} -> {combinedPixels}.");
            TestContext.Out.WriteLine($"Kitbash PNGs: {exchange}");
            TestContext.Out.WriteLine($"WH3 Kitbash scene vertices {Geometry(before)} -> {Geometry(after)}, reference {reference}");
            saved = CheckInstalledEditing(call, tabId!, after, testId);
        }
        finally { CloseFixtureModel(); }

        var staticTab = call("ae_open_asset", new { packId = testId, path = StaticGlbPath, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
        try
        {
            var staticView = call("ae_kitbash_preview", new { tabId = staticTab, size = 512, multiView = true, lod = 0 });
            CheckViews(staticView, 512, 15, 5);
            Assert.That(staticView.GetProperty("visibleMeshes").GetInt32(), Is.EqualTo(4));
            TestContext.Out.WriteLine($"Reimport sheet: {staticView.GetProperty("sha256")}");
        }
        finally { CloseFixtureModel(); }

        var state = call("ae_status", new { });
        Assert.That(state.GetProperty("directPackEditing").GetBoolean(), Is.False);
        Assert.That(state.GetProperty("unsavedEditorChanges").GetBoolean(), Is.False);
        Assert.That(call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString(), Is.EqualTo(inputHash));
        Assert.That(testPack.GetProperty("type").GetString(), Is.EqualTo("SystemFolder"));
        Assert.That(testPack.GetProperty("systemFilePath").GetString(), Is.EqualTo(Path.Combine(exchange, "wh3-project")));
        Assert.That(testId, Is.EqualTo(state.GetProperty("editablePackId").GetString()));
        const string note = "test/wh3-mcp.txt";
        const string content = "联调记录 · 只在临时包中写入";
        var written = call("ae_write_text", new { packId = testId, path = note, text = content });
        Assert.That(written.GetProperty("savedToFolder").GetBoolean(), Is.True);
        Assert.That(File.ReadAllText(Path.Combine(exchange, "wh3-project", note)), Is.EqualTo(content));
        var projectReceipt = CheckInstalledBatch(call, testId!, note);
        var output = call("ae_save_pack", new { packId = testId, fileName = "wh3-mcp-check.pack", confirm = true })
            .GetProperty("output").GetString()!;
        Assert.That(ui.Invoke(() => Reopen(output, note)), Is.EqualTo(Encoding.UTF8.GetBytes(content)));
        var referencePack = call("ae_load_pack", new { fileName = "wh3-mcp-check.pack" });
        Assert.That(referencePack.GetProperty("isReadOnly").GetBoolean(), Is.True);
        CheckSavedRig(call, referencePack.GetProperty("packId").GetString()!);
        Assert.That(call(AudioRead, new { packId = referencePack.GetProperty("packId"), path = "audio/mcp.wav" })
            .GetProperty("audio").GetProperty("rms").GetDouble(), Is.Positive);
        foreach (var (sceneTool, scenePath) in new[] { (BmdRead, "prefabs/mcp.bmd"), (CscRead, "scenes/mcp.csc") })
            Assert.That(call(sceneTool, new { packId = referencePack.GetProperty("packId"), path = scenePath }).GetProperty("total").GetInt32(), Is.Positive);
        var reloadedEffect = call(VfxInfo, new { packId = referencePack.GetProperty("packId"), path = "vfx/mcp-preview.xml" });
        Assert.That(reloadedEffect.GetProperty("total").GetInt32(), Is.Positive);
        var remapped = call(SampleTool, new { packId = referencePack.GetProperty("packId"), path = "mcp-tests/remapped.anim", frame = 12 });
        Assert.That(remapped.GetProperty("skeletonName").GetString(), Is.EqualTo("humanoid01"));
        var restoredRider = call(SampleTool, new { packId = referencePack.GetProperty("packId"), path = "mcp-tests/back.anim", frame = 2 });
        Assert.That(restoredRider.GetProperty("bones")[0].GetProperty("translation").Deserialize<float[]>(), Is.EqualTo(new float[3]));
        var reloadedClip = call(SampleTool, new { packId = referencePack.GetProperty("packId"), path = "mcp-tests/clip.anim", frame = 2 });
        Assert.That(reloadedClip.GetProperty("frameCount").GetInt32(), Is.EqualTo(5));
        var verified = call(VerifyBatch, new { packId = referencePack.GetProperty("packId").GetString(), receipt = projectReceipt });
        Assert.That(verified.GetProperty("complete").GetBoolean(), Is.True);
        TestContext.Out.WriteLine($"Project copy archive verified {verified.GetProperty("matching")} paths.");
        var read = call("ae_read_text", new { packId = referencePack.GetProperty("packId").GetString(), path = note });
        Assert.That(read.GetProperty("text").GetString(), Is.EqualTo(content));
        Assert.That(read.GetProperty("sha256").GetString(), Is.EqualTo(written.GetProperty("sha256").GetString()));
        TestContext.Out.WriteLine("Isolated test pack saved and reopened with matching UTF-8 bytes.");
        // Remove both other copies to ensure the model and changed materials resolve from the dirty-tab export alone.
        ui.Invoke(() =>
        {
            Packs.UnloadPackContainer(Packs.GetActiveGamePackFileContainers().Single(p => p.SystemFilePath == output));
            Packs.UnloadPackContainer(Packs.GetEditablePack()!);
        });
        CheckPackedModel(call, saved, info);
    }

    private ModelCopy CheckInstalledEditing(Func<string, object, JsonElement> call, string tabId, JsonElement baseline, string testId)
    {
        var heads = MeshIds(baseline, true);
        Assert.That(heads, Has.Length.EqualTo(2));
        var camera = new { tabId, size = 640, center = new[] { 0, 1.03f, 0 }, distance = 3, includeReferences = false };
        JsonElement View() => call("ae_kitbash_preview", camera);
        void Undo(JsonElement result) => call("ae_kitbash_undo", new { tabId, undoId = result.GetProperty("undoId").GetString() });
        var before = View();
        var savedCamera = ui.Invoke(() =>
        {
            var manager = host.GetRequiredService<IEditorManager>();
            return host.GetRequiredService<IScopeRepository>()
                .GetRequiredService<ArcBallCamera>(manager.GetAllEditors()[manager.GetCurrentEditor()]).CaptureNavigationState();
        });
        client.Reject("ae_kitbash_copy", new { tabId, nodeIds = heads, lod = 999 });
        var copy = call("ae_kitbash_copy", new { tabId, nodeIds = heads, lod = 0 });
        var nodeIds = copy.GetProperty("nodeIds").Deserialize<string[]>()!;
        Assert.That(nodeIds.Intersect(heads), Is.Empty);
        call("ae_kitbash_select", new { tabId, nodeIds });
        var combined = View();
        Assert.That(combined.GetProperty("visibleMeshes").GetInt32(), Is.EqualTo(before.GetProperty("visibleMeshes").GetInt32() + heads.Length));
        var sheet = call("ae_kitbash_preview", new { tabId, size = 768, yaw = 0, pitch = 0, multiView = true, lod = 0, camera.center, camera.distance });
        CheckViews(sheet, 768, 0, 0);
        TestContext.Out.WriteLine($"Kitbash sheet: {sheet.GetProperty("sha256")}");
        CheckWeightedGeometry(call, tabId, nodeIds[0], combined, View);
        CheckGameSkin(call, tabId, nodeIds[0], testId);
        if (Environment.GetEnvironmentVariable("AE_MCP_CODEX_EXE") == null) CheckWeightTools(tabId, nodeIds[0], heads[0]);
        Assert.That(client.Reject("ae_kitbash_merge", new { tabId, nodeIds, confirm = true }),
            Does.Contain("material").IgnoreCase);
        var transform = call("ae_kitbash_transform", new { tabId, nodeIds, translation = new[] { 0.32, 0, 0 },
            rotationDegrees = new[] { 0, 35, 0 }, scale = new[] { 1.1, 1.1, 1.1 } });
        var shifted = View();
        Assert.That(DifferentPixels(combined, shifted), Is.GreaterThan(1000));
        var changed = call("ae_kitbash_preview", new { tabId, size = 768, yaw = 0, pitch = 0, multiView = true, lod = 0,
            compareTo = sheet.GetProperty("previewId").GetString() });
        CheckDifference(sheet, changed, 1000);
        Undo(transform);
        var reset = View();
        Assert.That(DifferentPixels(combined, reset), Is.LessThan(500));
        var scaleHead = call("ae_kitbash_transform", new { tabId, nodeIds, scale = new[] { 1.06, 1.06, 1.06 } });
        var scaled = View();
        Assert.That(DifferentPixels(reset, scaled), Is.GreaterThan(500));
        var previous = call("ae_kitbash_scene", new { tabId });
        client.Reject("ae_kitbash_generate_lods", new { tabId, nodeIds = heads, confirm = true });
        client.Reject("ae_kitbash_generate_lods", new { tabId, nodeIds, rebuild = true, confirm = true });
        JsonElement Lod0() => call("ae_kitbash_preview", new { tabId, lod = 0, camera.size, camera.center, camera.distance });
        var close = Lod0();
        Assert.That(close.GetProperty("visibleMeshes").GetInt32(), Is.EqualTo(4));
        TestContext.Out.WriteLine($"Default visible meshes {scaled.GetProperty("visibleMeshes")}, LOD 0 meshes {close.GetProperty("visibleMeshes")}, triangles {close.GetProperty("triangles")}.");
        var lodPlan = call("ae_kitbash_generate_lods", new { tabId, nodeIds });
        Assert.That(lodPlan.GetProperty("applied").GetBoolean(), Is.False);
        Assert.That(lodPlan.GetProperty("ratioSource").GetString(), Is.EqualTo("authored"));
        Assert.That(lodPlan.GetProperty("levels").GetArrayLength(), Is.EqualTo(3));
        Assert.That(Geometry(call("ae_kitbash_scene", new { tabId })), Is.EqualTo(Geometry(previous)));
        var generated = call("ae_kitbash_generate_lods", new { tabId, nodeIds, confirm = true });
        TestContext.Out.WriteLine($"Generated LODs: {generated.GetProperty("levels")}");
        var triangles = generated.GetProperty("levels").EnumerateArray().Select(l => l.GetProperty("triangles").GetInt32()).ToArray();
        Assert.That(triangles, Is.Ordered.Descending);
        Assert.That(triangles.Last(), Is.Positive.And.LessThan(triangles.First()));
        Assert.That(generated.GetProperty("unreducedNodeIds").GetArrayLength(), Is.Zero);
        var headPlan = call("ae_kitbash_sync_material", new { tabId, sourceNodeId = nodeIds[0], slots = Array.Empty<string>(), includeAlpha = true });
        Assert.That(headPlan.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("match").GetString()),
            Is.EqualTo(new[] { "generated", "generated", "generated" }));
        client.Reject("ae_kitbash_generate_lods", new { tabId, nodeIds, confirm = true });
        Assert.That(DifferentPixels(close, Lod0()), Is.LessThan(500));
        var saved = CheckMaterialExport(call, tabId, testId, baseline, close, Lod0);
        Undo(generated);
        var reverted = call("ae_kitbash_scene", new { tabId });
        Assert.That(Geometry(reverted), Is.EqualTo(Geometry(previous)));
        Assert.That(reverted.GetProperty("items").GetRawText(), Is.EqualTo(previous.GetProperty("items").GetRawText()));
        Assert.That(DifferentPixels(scaled, View()), Is.LessThan(500));
        Undo(scaleHead);
        var duplicate = call("ae_kitbash_copy", new { tabId, nodeIds = new[] { nodeIds[0] } });
        var pair = new[] { nodeIds[0], duplicate.GetProperty("nodeIds")[0].GetString() };
        var merge = call("ae_kitbash_merge", new { tabId, nodeIds = pair, confirm = true });
        Assert.That(merge.GetProperty("vertices").GetInt32(), Is.EqualTo(2 * duplicate.GetProperty("vertices").GetInt32()));
        Assert.That(merge.GetProperty("nodeIds").GetArrayLength(), Is.EqualTo(1));
        Assert.That(merge.GetProperty("indices").GetInt32(), Is.EqualTo(2 * duplicate.GetProperty("indices").GetInt32()));
        Undo(merge);
        Undo(duplicate);
        Undo(copy);
        var restored = call("ae_kitbash_scene", new { tabId });
        Assert.That(Geometry(restored), Is.EqualTo(Geometry(baseline)));
        Assert.That(MeshIds(restored, false), Is.EqualTo(MeshIds(baseline, false)));
        Assert.That(MeshIds(restored, true), Is.EqualTo(heads));
        var finalView = call("ae_kitbash_preview", new { tabId, size = 768, yaw = -20, pitch = 4 });
        Assert.That(finalView.GetProperty("visibleMeshes").GetInt32(), Is.EqualTo(combined.GetProperty("visibleMeshes").GetInt32()));
        ui.Invoke(() =>
        {
            var manager = host.GetRequiredService<IEditorManager>();
            var current = manager.GetAllEditors()[manager.GetCurrentEditor()];
            Assert.That(host.GetRequiredService<IScopeRepository>().GetRequiredService<ArcBallCamera>(current).CaptureNavigationState(),
                Is.EqualTo(savedCamera));
        });
        return saved;
    }

    // GPU shading can vary by a few edge pixels. Compare decoded colors at the same camera, not PNG hashes.
    private byte[] Pixels(JsonElement frame)
    {
        var hash = frame.GetProperty("sha256").GetString()!;
        using var stream = File.OpenRead(Path.Combine(exchange, $"preview-{hash[..12]}.png"));
        var png = new System.Windows.Media.Imaging.PngBitmapDecoder(stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        var bitmap = new System.Windows.Media.Imaging.FormatConvertedBitmap(png.Frames.Single(),
            System.Windows.Media.PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private int DifferentPixels(JsonElement a, JsonElement b)
    {
        var first = Pixels(a);
        var second = Pixels(b);
        Assert.That(first.Length, Is.EqualTo(second.Length));
        var changed = 0;
        for (var i = 0; i < first.Length; i += 4)
            if (Math.Abs(first[i] - second[i]) > 8 || Math.Abs(first[i+1] - second[i+1]) > 8 || Math.Abs(first[i+2] - second[i+2]) > 8)
                changed++;
        TestContext.Out.WriteLine($"Changed pixels (channel difference > 8): {changed}");
        return changed;
    }

    // Draw both frames from the same camera in the test editor, independent of desktop focus.
    private int RenderKitbash(string name) => ui.Invoke(() =>
    {
        var manager = host.GetRequiredService<IEditorManager>();
        var editor = manager.GetAllEditors()[manager.GetCurrentEditor()];
        var scopes = host.GetRequiredService<IScopeRepository>();
        var game = (WpfGameMock)scopes.GetRequiredService<IWpfGame>(editor);
        var camera = scopes.GetRequiredService<ArcBallCamera>(editor);
        (camera.Zoom, camera.LookAt, camera.Pitch, camera.Yaw) = (3f, new Xna.Vector3(0, 1.03f, 0), -0.065f, 0.3f);
        var engine = scopes.GetRequiredService<RenderEngineComponent>(editor);
        engine.SaveNextFrame(new(name, OpenFolder: false, DrawLines: false, ImageUpScaleFactor: 1,
            OutputFolder: exchange, DrawOverlays: false));
        var device = game.GraphicsDevice;
        using var target = new RenderTarget2D(device, 800, 900, false, SurfaceFormat.Color, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
        device.SetRenderTarget(target);
        try
        {
            var time = new Xna.GameTime(TimeSpan.Zero, TimeSpan.Zero);
            foreach (var component in game.Components.OfType<Xna.IUpdateable>().OrderBy(c => c.UpdateOrder))
                component.Update(time);
            foreach (var component in game.Components.OfType<Xna.IDrawable>().OrderBy(c => c.DrawOrder))
                component.Draw(time);
        }
        finally { device.SetRenderTarget(null); }
        var output = Directory.EnumerateFiles(exchange, name + "_*.png").Single();
        using var stream = File.OpenRead(output);
        using var frame = Texture2D.FromStream(device, stream);
        var pixels = new Xna.Color[frame.Width * frame.Height];
        frame.GetData(pixels);
        return pixels.Count(p => p.A == 255);
    });

    [Test]
    public void ClientDisconnectDoesNotStopTheListener()
    {
        using var account = System.Security.Principal.WindowsIdentity.GetCurrent();
        using (var connection = new System.IO.Pipes.NamedPipeClientStream(".", $"AssetEditorMCP.v1.{account.User!.Value}.{Environment.ProcessId}"))
        {
            connection.Connect(3000);
        }
        Assert.That(client.Call("ae_status").GetProperty("processId").GetInt32(), Is.EqualTo(Environment.ProcessId));
    }

    [Test]
    public void DiscoveryAndAutoConnection()
    {
        using var auto = new StdioClient(Plugin, pin: false);
        var result = auto.Send("tools/list", new { });
        var tools = result.GetProperty("tools").EnumerateArray().ToArray();
        Assert.That(tools.Select(t => t.GetProperty("name").GetString()).Distinct().Count(), Is.EqualTo(128));
        var policy = client.Call("ae_get_capabilities").GetProperty("tools").EnumerateArray().ToArray();
        Assert.That(policy.Select(t => t.GetProperty("name").GetString()), Is.EquivalentTo(tools.Select(t => t.GetProperty("name").GetString())));
        Assert.That(policy.All(t => t.GetProperty("permitted").GetBoolean()), Is.True);
        foreach (var item in policy)
        {
            var definition = tools.Single(t => t.GetProperty("name").GetString() == item.GetProperty("name").GetString());
            var annotations = definition.GetProperty("annotations");
            var readOnly = annotations.TryGetProperty("readOnlyHint", out var hint) && hint.GetBoolean();
            Assert.That(readOnly, Is.EqualTo(!item.GetProperty("requiresUi").GetBoolean() && !item.GetProperty("requiresWrite").GetBoolean()),
                item.GetProperty("name").GetString());
        }
        // A real AE session may be running alongside the fixture. Require explicit selection in that case.
        using var account = System.Security.Principal.WindowsIdentity.GetCurrent();
        var prefix = $"AssetEditorMCP.v1.{account.User!.Value}.";
        var instances = Directory.EnumerateFiles(@"\\.\pipe\").Select(Path.GetFileName)
            .Where(n => n!.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(n[prefix.Length..], out _))
            .Select(n => n![prefix.Length..]).ToArray();
        Assert.That(instances, Does.Contain(Environment.ProcessId.ToString()));
        if (instances.Length > 1)
        {
            var message = auto.Reject("ae_status", new { });
            Assert.That(message, Does.Contain("Multiple instances").And.Contain("ASSETEDITOR_MCP_PID"));
            foreach (var pid in instances)
                Assert.That(message, Does.Contain(pid));
            TestContext.Out.WriteLine($"Auto-selection refused for {instances.Length} AE instances. Checking the pinned process.");
        }
        var status = (instances.Length == 1 ? auto : client).Call("ae_status");
        Assert.That(status.GetProperty("processId").GetInt32(), Is.EqualTo(Environment.ProcessId));
        Assert.That(status.GetProperty("game").GetString(), Is.EqualTo("Warhammer3"));
        var editorList = client.Call("ae_list_editors").GetProperty("editors").EnumerateArray().ToArray();
        Assert.That(editorList.Select(e => e.GetProperty("editorId").GetString()), Does.Contain("XML_Editor"));
        var plugins = client.Call("ae_list_plugins").GetProperty("plugins").EnumerateArray().ToArray();
        if (Environment.GetEnvironmentVariable("AE_MCP_TEST_ARCHIVE") is { Length: > 0 })
        {
            var record = host.GetRequiredService<PluginCatalog>().Plugins.Single(p => p.Id == PluginId);
            Assert.That(record.Assembly!.Location, Is.EqualTo(Path.Combine(Plugin, "Editors.AssetEditorMCP.dll")).IgnoreCase);
            Assert.That(File.Exists(record.HelpPage), Is.True);
            TestContext.Out.WriteLine($"AE marketplace installer passed. Loaded {record.Version} from {Plugin}");
            if (Environment.GetEnvironmentVariable("AE_MCP_TEST_PREVIOUS") is { Length: > 0 } previousZip)
                TestContext.Out.WriteLine($"Verified installer upgrade from {Path.GetFileName(previousZip)}.");
        }
        Assert.That(plugins.Select(p => p.GetProperty("id").GetString()), Does.Contain("kitbash"));
        Assert.That(plugins.Single(p => p.GetProperty("id").GetString() == "asset-editor-mcp")
            .GetProperty("hasSettingsPage").GetBoolean(), Is.True);
        var inventory = Path.Combine(exchange, "editor-coverage.json");
        File.WriteAllText(inventory, JsonSerializer.Serialize(new { editors = editorList, plugins }, new JsonSerializerOptions { WriteIndented = true }));
        TestContext.Out.WriteLine($"Editor inventory: {inventory}");
        TestContext.Out.WriteLine($"AE {AssetEditorHost.Version}, {editorList.Length} registered editors, {tools.Length} MCP tools.");
        if (Environment.GetEnvironmentVariable("AE_MCP_CODEX_EXE") is { Length: > 0 } codex)
            RunIsolatedCodex(codex);
    }

    [Test]
    public void TextAndBinaryRoundTrip()
    {
        var packId = NewPack();
        const string path = "test/ReadMe.txt";
        const string text = "简体中文😀\r\nasset";
        var written = client.Call("ae_write_text", new { packId, path, text });
        var hash = written.GetProperty("sha256").GetString();
        var page = client.Call("ae_read_text", new { packId, path, offset = 4, limit = 1 });
        Assert.That(page.GetProperty("text").GetString(), Is.EqualTo("😀"));
        Assert.That(page.GetProperty("nextOffset").GetInt32(), Is.EqualTo(6));
        var info = client.Call("ae_asset_info", new { packId, path });
        Assert.That(info.GetProperty("sha256").GetString(), Is.EqualTo(hash));
        Assert.That(info.GetProperty("editorIds")[0].GetString(), Is.EqualTo("XML_Editor"));
        client.Reject("ae_write_text", new { packId, path, text = "old" });
        client.Reject("ae_write_text", new { packId, path, text = "old", expectedSha256 = "stale" });
        var bytes = client.Call("ae_read_bytes", new { packId, path });
        Assert.That(Convert.FromBase64String(bytes.GetProperty("base64").GetString()!), Is.EqualTo(Encoding.UTF8.GetBytes(text)));
        client.Call("ae_write_text", new { packId, path, text = "updated", expectedSha256 = hash });
        var newHash = client.Call("ae_copy_asset", new { packId, path, targetPackId = packId, targetPath = "other/readme.txt" });
        Assert.That(newHash.GetProperty("sha256").GetString(), Is.Not.EqualTo(hash));
        var search = client.Call("ae_search_assets", new { packId, query = "README", extension = "txt", limit = 1 });
        var second = client.Call("ae_search_assets", new { packId, query = "readme", offset = search.GetProperty("nextOffset").GetInt32() });
        Assert.That(second.GetProperty("items")[0].GetProperty("path").GetString(), Is.Not.EqualTo(search.GetProperty("items")[0].GetProperty("path").GetString()));
        client.Reject("ae_search_assets", new { packId, limit = 0 });
        client.Reject("ae_read_text", new { packId = "stale", path });
    }

    [Test]
    public void ImportExportAndPackReopen()
    {
        var packId = NewPack();
        const string path = "data/sample.bin";
        byte[] bytes = [0, 255, 7, 12, 255];
        File.WriteAllBytes(Path.Combine(exchange, "input.bin"), bytes);
        client.Call("ae_import_asset", new { packId, path, fileName = "input.bin" });
        client.Reject("ae_read_text", new { packId, path });
        client.Call("ae_export_asset", new { packId, path, fileName = "output.bin" });
        client.Reject("ae_export_asset", new { packId, path, fileName = "output.bin" });
        Assert.That(File.ReadAllBytes(Path.Combine(exchange, "output.bin")), Is.EqualTo(bytes));
        const string fileName = "result.pack";
        client.Reject("ae_save_pack", new { packId, fileName, confirm = false });
        Assert.That(File.Exists(Path.Combine(exchange, fileName)), Is.False);
        var output = client.Call("ae_save_pack", new { packId, fileName, confirm = true }).GetProperty("output").GetString()!;
        Assert.That(ui.Invoke(() => Reopen(output, path)), Is.EqualTo(bytes));
        client.Call("ae_write_text", new { packId, path = "data/new.txt", text = "again" });
        client.Call("ae_save_pack", new { packId, confirm = true });
        Assert.That(ui.Invoke(() => Reopen(output, "data/new.txt")), Is.EqualTo("again"u8.ToArray()));
        File.SetLastWriteTimeUtc(output, File.GetLastWriteTimeUtc(output).AddMinutes(1));
        client.Reject("ae_save_pack", new { packId, confirm = true });
    }

    private byte[] Reopen(string output, string path) => host.GetRequiredService<IPackFileContainerLoader>()
        .CreateFromPackFile(PackFileContainerType.Normal, output, loadAsReadOnly: true).FindFile(path)!.DataSource.ReadData();

    private void EnsureGameFixture() => ui.Invoke(() =>
    {
        if (!Packs.GetActiveGamePackFileContainers().Any(p => p.IsCaPackFile))
            Packs.CreateNewPackFileContainer("fixture", PackFileCAType.MOD).IsCaPackFile = true;
    });

    [Test]
    public void FirstSaveOfAnOpenedPackKeepsTheOriginal()
    {
        EnsureGameFixture();
        var packId = NewPack();
        const string path = "data/original.txt";
        var hash = client.Call("ae_write_text", new { packId, path, text = "original" }).GetProperty("sha256").GetString();
        var first = client.Call("ae_save_pack", new { packId, fileName = "original.pack", confirm = true }).GetProperty("output").GetString()!;
        var output = Path.Combine(exchange, "opened.pack");
        File.Copy(first, output);
        var before = File.ReadAllBytes(output);
        ui.Invoke(() =>
        {
            var p = host.GetRequiredService<IPackFileContainerLoader>()
                .CreateFromPackFile(PackFileContainerType.Normal, output, loadAsReadOnly: false);
            Packs.AddContainer(p, true);
        });
        packId = client.Call("ae_status").GetProperty("editablePackId").GetString();
        client.Call("ae_write_text", new { packId, path, text = "edited", expectedSha256 = hash });
        client.Call("ae_save_pack", new { packId, confirm = true });
        Assert.That(File.ReadAllBytes(output + "1"), Is.EqualTo(before));
        Assert.That(ui.Invoke(() => Reopen(output, path)), Is.EqualTo("edited"u8.ToArray()));
        client.Call("ae_write_text", new { packId, path = "extra.txt", text = "extra" });
        client.Call("ae_save_pack", new { packId, confirm = true });
        Assert.That(File.ReadAllBytes(output + "1"), Is.EqualTo(before));
    }

    [Test]
    public void ReferenceOverridesAndTargetedReplacement()
    {
        EnsureGameFixture();
        var packId = NewPack();
        const string path = "text/override.txt";
        var hash = client.Call("ae_write_text", new { packId, path, text = "abc abc 你好" }).GetProperty("sha256").GetString();
        client.Reject("ae_replace_text", new { packId, path, expectedSha256 = hash, find = "abc", replacement = "x" });
        client.Call("ae_replace_text", new { packId, path, expectedSha256 = hash, find = "你好", replacement = "世界" });
        const string fileName = "source.pack";
        var output = client.Call("ae_save_pack", new { packId, fileName, confirm = true }).GetProperty("output").GetString()!;
        File.Copy(output, Path.Combine(exchange, "reference.pack"));
        var loaded = client.Call("ae_load_pack", new { fileName = "reference.pack" });
        var referenceId = loaded.GetProperty("packId").GetString();
        Assert.That(loaded.GetProperty("isReadOnly").GetBoolean(), Is.True);
        client.Reject("ae_load_pack", new { fileName = "reference.pack" });
        client.Reject("ae_write_text", new { packId = referenceId, path, text = "invalid" });
        var resolution = client.Call("ae_resolve_asset", new { path });
        Assert.That(resolution.GetProperty("copies").GetArrayLength(), Is.EqualTo(2));
        Assert.That(resolution.GetProperty("packId").GetString(), Is.EqualTo(referenceId));
        Assert.That(client.Call("ae_read_text", new { packId = referenceId, path }).GetProperty("text").GetString(), Is.EqualTo("abc abc 世界"));
    }

    [TestCase(".anim", "skeletonName")]
    [TestCase(".rigid_model_v2", "lods")]
    [TestCase(".variantmeshdefinition", "slots")]
    [TestCase(".wsmodel", "geometryPath")]
    [TestCase(".xml.material", "shaderPath")]
    public void InspectUpstreamFixture(string suffix, string field)
    {
        var sample = Directory.EnumerateFiles(Path.Combine(Root, "TheAssetEditor", "Data"), "*" + suffix, SearchOption.AllDirectories)
            .OrderBy(f => new FileInfo(f).Length).First();
        var packId = NewPack();
        var path = "example" + suffix;
        File.Copy(sample, Path.Combine(exchange, path));
        client.Call("ae_import_asset", new { packId, path, fileName = path });
        var result = client.Call("ae_inspect_asset", new { packId, path });
        Assert.That(result.GetProperty(field).ToString(), Is.Not.Empty);
        TestContext.Out.WriteLine(result.ToString()[..Math.Min(result.ToString().Length, 180)]);
    }

    private static int Geometry(JsonElement scene) => scene.GetProperty("items").EnumerateArray()
        .Where(x => x.TryGetProperty("mesh", out _)).Sum(x => x.GetProperty("mesh").GetProperty("vertices").GetInt32());

    [Test]
    public void KitbashAddsReferenceGeometryOffscreen()
    {
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        var packId = NewPack();
        const string path = "kitbash.rigid_model_v2";
        var source = Directory.EnumerateFiles(Path.Combine(Root, "TheAssetEditor", "Data"),
            "att_celts_large_curved_flat_boss_for_medium_shield.rigid_model_v2", SearchOption.AllDirectories).Single();
        File.Copy(source, Path.Combine(exchange, path));
        client.Call("ae_import_asset", new { packId, path, fileName = path });
        var tabId = client.Call("ae_open_asset", new { packId, path, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString();
        try
        {
            var before = client.Call("ae_kitbash_scene", new { tabId });
            var check = client.Call("ae_editor_state", new { tabId, packId, path });
            Assert.That(check.GetProperty("canImport").GetBoolean(), Is.True);
            Assert.That(client.Call("ae_kitbash_scene", new { tabId }).GetRawText(), Is.EqualTo(before.GetRawText()));
            client.Call("ae_import_into_tab", new { packId, path, tabId });
            var after = client.Call("ae_kitbash_scene", new { tabId });
            Assert.That(after.GetProperty("referenceCount").GetInt32(), Is.EqualTo(before.GetProperty("referenceCount").GetInt32() + 1));
            Assert.That(Geometry(after), Is.GreaterThan(Geometry(before)));
            TestContext.Out.WriteLine($"Kitbash scene vertices {Geometry(before)} -> {Geometry(after)}");
            CheckModelCopy(tabId!, packId, path, after);
            CheckMeshEditing(tabId!, after);
        }
        finally { CloseFixtureModel(); }
    }

    // Only discard the isolated fixture's in-memory tab. Export writes a copy and AE keeps the source dirty after undo.
    private void CloseFixtureModel() => ui.Invoke(() =>
    {
        var manager = host.GetRequiredService<IEditorManager>();
        var tab = manager.GetAllEditors()[manager.GetCurrentEditor()];
        ((ISaveableEditor)tab).HasUnsavedChanges = false;
        manager.CloseTool(tab);
    });

    private Xna.Vector3[] SelectedWorldPoints() => ui.Invoke(() =>
    {
        var manager = host.GetRequiredService<IEditorManager>();
        var editor = manager.GetAllEditors()[manager.GetCurrentEditor()];
        var state = host.GetRequiredService<IScopeRepository>().GetRequiredService<SelectionManager>(editor).GetState();
        var mesh = state.SelectedObjects().Single();
        var pose = new RenderedMeshPose(mesh);
        return Enumerable.Range(0, mesh.Geometry.VertexCount()).Select(pose.GetProjectedWorldVertex).ToArray();
    });

    private static string[] MeshIds(JsonElement scene, bool references) =>
        scene.GetProperty("items").EnumerateArray()
            .Where(n => n.GetProperty("visibleInScene").GetBoolean() && n.TryGetProperty("mesh", out var mesh)
                && mesh.GetProperty("reference").GetBoolean() == references)
            .Select(n => n.GetProperty("nodeId").GetString()!).ToArray();

    private void CheckMeshEditing(string tabId, JsonElement baseline)
    {
        JsonElement Scene() => client.Call("ae_kitbash_scene", new { tabId });
        var node = MeshIds(baseline, false)[0];
        var nodeIds = new[] { node };
        var reference = MeshIds(baseline, true)[0];
        var referenceHash = client.Call(GeometryTool, new { tabId, nodeId = reference, limit = 1 }).GetProperty("sourceSha256").GetString();
        Assert.That(client.Reject(FacesTool, new { tabId, nodeId = reference, faceIds = new[] { 0 },
            action = "copy", sourceSha256 = referenceHash }), Does.Contain("editable"));
        Assert.That(client.Reject(VerticesTool, new { tabId, nodeId = reference, vertexIds = new[] { 0 },
            translation = new[] { 1, 0, 0 }, sourceSha256 = referenceHash }), Does.Contain("editable"));
        JsonElement Mesh(string id) => Scene().GetProperty("items").EnumerateArray()
            .Single(n => n.GetProperty("nodeId").GetString() == id).GetProperty("mesh");
        void Undo(JsonElement result) => client.Call("ae_kitbash_undo", new { tabId, undoId = result.GetProperty("undoId").GetString() });
        var image = client.Call("ae_kitbash_preview", new { tabId, size = 256 });
        Assert.That(image.GetProperty("width").GetInt32(), Is.EqualTo(256));
        client.Reject("ae_kitbash_preview", new { tabId, size = 10000 });
        client.Reject("ae_kitbash_preview", new { tabId, center = new[] { 1, 2 } });
        client.Reject("ae_kitbash_select", new { tabId, nodeIds = new[] { reference } });
        client.Call("ae_kitbash_select", new { tabId, nodeIds });
        var original = Mesh(node);
        Assert.That(original.GetProperty("selected").GetBoolean(), Is.True);
        var move = new[] { 1f, 2f, -0.5f };
        client.Reject("ae_kitbash_transform", new { tabId, nodeIds = new[] { node, reference }, translation = move });
        client.Reject("ae_kitbash_transform", new { tabId, nodeIds = new[] { node, node }, translation = move });
        client.Reject("ae_kitbash_transform", new { tabId, nodeIds, scale = new[] { 1, 0, 1 } });
        client.Reject("ae_kitbash_transform", new { tabId, nodeIds, translation = new[] { 1, 2 } });
        client.Reject("ae_kitbash_transform", new { tabId, nodeIds });
        Assert.That(Mesh(node).GetRawText(), Is.EqualTo(original.GetRawText()));
        var initialPoints = SelectedWorldPoints();
        var changed = client.Call("ae_kitbash_transform", new { tabId, nodeIds, translation = move });
        Assert.That(changed.GetProperty("tab").GetProperty("modified").GetBoolean(), Is.True);
        var moved = Mesh(node);
        var movedPoints = SelectedWorldPoints();
        for (var i = 0; i < movedPoints.Length; i++)
            Assert.That(Xna.Vector3.Distance(initialPoints[i] + new Xna.Vector3(1, 2, -0.5f), movedPoints[i]), Is.LessThan(0.0001f));
        var scaled = client.Call("ae_kitbash_transform", new { tabId, nodeIds, rotationDegrees = new[] { 0, 0, 90 },
            scale = new[] { 2, 1, 1 }, pivot = new[] { 0, 0, 0 } });
        var turned = SelectedWorldPoints();
        for (var i = 0; i < turned.Length; i++)
        {
            var point = movedPoints[i];
            Assert.That(Xna.Vector3.Distance(turned[i], new Xna.Vector3(-point.Y, 2 * point.X, point.Z)), Is.LessThan(0.0001f));
        }
        client.Reject("ae_kitbash_undo", new { tabId, undoId = changed.GetProperty("undoId").GetString() });
        Undo(scaled);
        Assert.That(Mesh(node).GetRawText(), Is.EqualTo(moved.GetRawText()));
        Undo(changed);
        Assert.That(SelectedWorldPoints(), Is.EqualTo(initialPoints));
        Assert.That(Mesh(node).GetRawText(), Is.EqualTo(original.GetRawText()));
        var copied = client.Call("ae_kitbash_copy", new { tabId, nodeIds = new[] { reference } });
        var copy = copied.GetProperty("nodeIds")[0].GetString()!;
        var pair = new[] { node, copy };
        client.Reject("ae_kitbash_merge", new { tabId, nodeIds = pair, confirm = false });
        void SetCopyAttachment(string? point) => ui.Invoke(() =>
        {
            var manager = host.GetRequiredService<IEditorManager>();
            var tab = manager.GetAllEditors()[manager.GetCurrentEditor()];
            var state = host.GetRequiredService<IScopeRepository>().GetRequiredService<SelectionManager>(tab).GetState();
            ((GameWorld.Core.SceneNodes.Rmv2MeshNode)state.SelectedObjects().Single()).AttachmentPointName = point!;
        });
        SetCopyAttachment("test_socket");
        Assert.That(client.Reject("ae_kitbash_merge", new { tabId, nodeIds = pair, confirm = true }), Does.Contain("attachment"));
        SetCopyAttachment(null);
        var merged = client.Call("ae_kitbash_merge", new { tabId, nodeIds = pair, confirm = true });
        Assert.That(merged.GetProperty("vertices").GetInt32(), Is.EqualTo(2 * original.GetProperty("vertices").GetInt32()));
        client.Reject("ae_kitbash_transform", new { tabId, nodeIds, translation = move });
        Undo(merged);
        Assert.That(Mesh(copy).GetProperty("reference").GetBoolean(), Is.False);
        ui.Invoke(() =>
        {
            var manager = host.GetRequiredService<IEditorManager>();
            var tab = manager.GetAllEditors()[manager.GetCurrentEditor()];
            var history = host.GetRequiredService<IScopeRepository>().GetRequiredService<Shared.Core.Events.CommandManager>(tab);
            Assert.That(history.TryRedo(), Is.True);
        });
        Assert.That(MeshIds(Scene(), false), Does.Not.Contain(copy));
        Undo(merged);
        Undo(copied);
        Assert.That(Geometry(Scene()), Is.EqualTo(Geometry(baseline)));
        client.Call("ae_kitbash_select", new { tabId, nodeIds = Array.Empty<string>() });
        Assert.That(Mesh(node).GetProperty("selected").GetBoolean(), Is.False);
    }

    [Test]
    public void RealTextEditorAndOpenFileProtection()
    {
        var packId = NewPack();
        const string path = "view/sample.txt";
        var data = client.Call("ae_write_text", new { packId, path, text = "view" });
        var tabId = client.Call("ae_open_asset", new { packId, path, editorId = "XML_Editor" }).GetProperty("tabId").GetString();
        Assert.That(client.Call("ae_select_tab", new { tabId }).GetProperty("selected").GetBoolean(), Is.True);
        Assert.That(client.Call("ae_list_tabs").GetProperty("tabs").GetArrayLength(), Is.Positive);
        client.Reject("ae_write_text", new { packId, path, text = "change", expectedSha256 = data.GetProperty("sha256").GetString() });
        client.Reject("ae_import_into_tab", new { packId, path, tabId });
        client.Reject("ae_open_asset", new { packId, path, editorId = "invalid" });
        ui.Invoke(() =>
        {
            var manager = host.GetRequiredService<IEditorManager>();
            manager.CloseTool(manager.GetAllEditors()[manager.GetCurrentEditor()]);
        });
        client.Reject("ae_select_tab", new { tabId });
    }

    [Test]
    public void FolderProjectsPersistImmediatelyAndBuildSeparatePack()
    {
        var dir = Directory.CreateDirectory(Path.Combine(exchange, "project")).FullName;
        EnsureGameFixture();
        ui.Invoke(() =>
        {
            var project = new SystemFolderContainer(dir, Game.Warhammer3, host.GetRequiredService<IFileSystemAccess>());
            Packs.AddContainer(project);
            Packs.SetEditablePack(project);
        });
        var packId = client.Call("ae_status").GetProperty("editablePackId").GetString();
        var result = client.Call("ae_write_text", new { packId, path = "text/a.txt", text = "folder" });
        Assert.That(result.GetProperty("savedToFolder").GetBoolean(), Is.True);
        var path = Path.Combine(dir, "text", "a.txt");
        Assert.That(File.ReadAllText(path), Is.EqualTo("folder"));
        foreach (var bad in new[] { "aeproject.json", ".git/config", "project_ignore.json" })
            client.Reject("ae_write_text", new { packId, path = bad, text = "bad" });
        var output = client.Call("ae_save_pack", new { packId, fileName = "project.pack", confirm = true }).GetProperty("output").GetString()!;
        Assert.That(ui.Invoke(() => Reopen(output, "text/a.txt")), Is.EqualTo("folder"u8.ToArray()));
        File.WriteAllText(path, "changed externally");
        client.Reject("ae_write_text", new { packId, path = "text/a.txt", text = "bad", expectedSha256 = result.GetProperty("sha256").GetString() });
        Assert.That(File.ReadAllText(path), Is.EqualTo("changed externally"));
    }

    [Test]
    public void RejectUnsafePathsAndInactiveTargets()
    {
        var previousId = NewPack();
        var packId = NewPack();
        var listed = client.Call("ae_list_packs").GetProperty("packs").EnumerateArray();
        Assert.That(listed.Single(p => p.GetProperty("selected").GetBoolean()).GetProperty("packId").GetString(), Is.EqualTo(packId));
        client.Reject("ae_write_text", new { packId = previousId, path = "new.txt", text = "bad" });
        foreach (var path in new[] { "..\\escape", "test//nested", "/absolute", "d:\\outside", "AUX.log", "data.txt:other", "folder./x" })
            client.Reject("ae_write_text", new { packId, path, text = "bad" });
        client.Reject("ae_import_asset", new { packId, path = "new.txt", fileName = "..\\outside" });
        client.Reject("ae_save_pack", new { packId, fileName = "../elsewhere.pack", confirm = true });
        ui.Invoke(() => Settings.EnableDirectPackEditing = false);
        try { client.Reject("ae_create_pack", new { name = "blocked" }); }
        finally { ui.Invoke(() => Settings.EnableDirectPackEditing = true); }
        Assert.That(ui.Invoke(() => Packs.GetEditablePack()!.GetFileCount()), Is.Zero);
    }
}
