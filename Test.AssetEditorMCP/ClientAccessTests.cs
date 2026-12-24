using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AssetEditor.Hosting;
using AssetEditor.Hosting.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Plugins;
using Shared.Core.Settings;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private static string NewClientKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private void RunIsolatedCodex(string codex, Action<Func<string, object, JsonElement>>? exercise = null)
    {
        var key = NewClientKey();
        var checksKey = NewClientKey();
        var previous = client;
        using var checks = new StdioClient(Plugin, key: checksKey);
        SetClients([Profile("Codex test", key, files: true), Profile("Stdio checks", checksKey, files: true)]);
        try
        {
            // The game-library tests also issue intentionally invalid requests over stdio.
            client = checks;
            CodexProbe.Run(codex, Plugin, exchange, key, exercise);
        }
        finally
        {
            client = previous;
            SetClients([], enabled: false, require: false);
        }
    }

    private static object Profile(string name, string key, bool enabled = true, bool allowUi = true, bool write = true, bool files = false) => new
    {
        Name = name, Enabled = enabled, AllowUi = allowUi, AllowWrite = write, AllowExchange = files,
        KeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
    };

    private void SetClients(object[] clients, bool enabled = true, bool allowUi = true, bool write = true, bool require = true,
        IServiceProvider? provider = null)
        => ui.Invoke(() =>
        {
            var source = provider ?? host;
            var service = source.GetRequiredService<ApplicationSettingsService>();
            var registration = source.GetServices<PluginSettingsPageRegistration>().Single(p => p.PluginId == PluginId);
            var edited = JsonSerializer.Deserialize(JsonSerializer.Serialize(new
            {
                Enabled = enabled, AllowUi = allowUi, AllowWrite = write, RequireClientKey = require,
                ExchangeFolder = exchange, Clients = clients
            }), registration.SettingsType)!;
            service.ApplyPluginSettings(PluginId, edited);
        });

    [Test, Order(-2)]
    public void DeveloperReadOnlyLaunchCannotBypassIndividualMode()
    {
        SetEnv("ASSETEDITOR_MCP_ALLOW_UI", "0");
        SetEnv("ASSETEDITOR_MCP_ALLOW_WRITE", "0");
        IServiceProvider? isolated = null;
        try
        {
            ui.Invoke(() =>
            {
                var plugin = PluginActivator.CreatePlugin(start.GetType().Assembly)!;
                isolated = new DependencyInjectionConfig(null, false, [plugin]).Build(false);
                Assert.That(StartupTasks.RunAll(isolated), Is.Empty);
            });
            var key = NewClientKey();
            SetClients([Profile("test", key, files: true)], provider: isolated);
            client.Reject("ae_status", new { });
            using var paired = new StdioClient(Plugin, key: key);
            var status = paired.Call("ae_status");
            Assert.That(status.GetProperty("allowUi").GetBoolean(), Is.False);
            Assert.That(status.GetProperty("allowWrite").GetBoolean(), Is.False);
            paired.Reject("ae_create_pack", new { name = "disabled" });
        }
        finally
        {
            ui.Invoke(() => (isolated as IDisposable)?.Dispose());
            SetEnv("ASSETEDITOR_MCP_ALLOW_UI", "1");
            SetEnv("ASSETEDITOR_MCP_ALLOW_WRITE", "1");
            Assert.That(SpinWait.SpinUntil(() => !Directory.EnumerateFiles(@"\\.\pipe\")
                .Any(s => s.Contains("AssetEditorMCP.") && s.EndsWith("." + Environment.ProcessId)), 3000), Is.True);
        }
    }

    [Test]
    public void SavingAndListingWithoutExchangeAccessDoNotRevealThePackDirectory()
    {
        var packId = NewPack();
        const string fileName = "restricted-path.pack";
        client.Call("ae_write_text", new { packId, path = "sample.txt", text = "first" });
        client.Call("ae_save_pack", new { packId, fileName, confirm = true });
        var key = NewClientKey();
        using var peer = new StdioClient(Plugin, key: key);
        try
        {
            SetClients([Profile("edit", key, files: false)]);
            var pack = peer.Call("ae_list_packs").GetProperty("packs").EnumerateArray()
                .Single(p => p.GetProperty("packId").GetString() == packId);
            Assert.That(pack.TryGetProperty("systemFilePath", out _), Is.False);
            var expectedSha256 = peer.Call("ae_read_text", new { packId, path = "sample.txt" }).GetProperty("sha256").GetString();
            peer.Call("ae_write_text", new { packId, path = "sample.txt", text = "second", expectedSha256 });
            var saved = peer.Call("ae_save_pack", new { packId, confirm = true });
            Assert.That(saved.GetProperty("output").GetString(), Is.EqualTo(fileName));
            SetClients([Profile("edit", key, files: true)]);
            var visible = peer.Call("ae_list_packs").GetProperty("packs").EnumerateArray()
                .Single(p => p.GetProperty("packId").GetString() == packId);
            Assert.That(visible.GetProperty("systemFilePath").GetString(), Is.EqualTo(Path.Combine(exchange, fileName)));
        }
        finally { SetClients([], enabled: false, require: false); }
    }

    [Test]
    public void SeparateClientKeysRestrictLiveSessionsAndSurviveSettingsReload()
    {
        var readKey = NewClientKey();
        var editKey = NewClientKey();
        var newKey = NewClientKey();
        using var reader = new StdioClient(Plugin, key: readKey);
        using var writer = new StdioClient(Plugin, key: editKey);
        using var replacement = new StdioClient(Plugin, key: newKey);
        var readerProfile = Profile("只读", readKey, allowUi: false, write: false);
        var writerProfile = Profile("编辑", editKey);
        var packId = NewPack();
        const string path = "credentials/test.txt";
        try
        {
            SetClients([readerProfile, writerProfile]);
            Assert.That(client.Reject("ae_status", new { }), Does.Contain("client key"));
            Assert.That(replacement.Reject("ae_list_packs", new { }), Does.Contain("client key"));
            var settingsJson = ui.Invoke(() => host.GetRequiredService<ApplicationSettingsService>().ToJson());
            Assert.That(settingsJson.Contains(readKey) || settingsJson.Contains(editKey), Is.False);
            var restored = new ApplicationSettingsService();
            restored.LoadFromJson(settingsJson);
            var type = host.GetServices<PluginSettingsPageRegistration>().Single(p => p.PluginId == PluginId).SettingsType;
            var settingsCopy = restored.CreatePluginSettingsCopy(PluginId, type);
            Assert.That(JsonSerializer.SerializeToElement(settingsCopy).GetProperty("Clients").GetArrayLength(), Is.EqualTo(2));
            ui.Invoke(() => host.GetRequiredService<ApplicationSettingsService>().ApplyPluginSettings(PluginId, settingsCopy));

            var readStatus = reader.Call("ae_status");
            Assert.That(readStatus.GetProperty("clientName").GetString(), Is.EqualTo("只读"));
            Assert.That(readStatus.GetProperty("accessSource").GetString(), Is.EqualTo("client"));
            Assert.That(readStatus.TryGetProperty("exchangeFolder", out _), Is.False);
            Assert.That(reader.Reject("ae_write_text", new { packId, path, text = "x" }), Does.Contain("Read-only"));
            Assert.That(reader.Reject("ae_texture_convert", new { packId, path = "a.dds", targetPackId = packId, targetPath = "a.png" }),
                Does.Contain("Read-only"));
            Assert.That(reader.Reject("ae_open_editor", new { editorId = "XML_Editor" }), Does.Contain("UI"));
            Assert.That(writer.Call("ae_status").GetProperty("clientName").GetString(), Is.EqualTo("编辑"));
            writer.Call("ae_write_text", new { packId, path, text = "profile-specific" });
            var files = new[] { new { packId, path, targetPath = "batch-profile.txt" } };
            Assert.That(reader.Reject(CopyBatch, new { targetPackId = packId, files }), Does.Contain("Read-only"));
            var batch = writer.Call(CopyBatch, new { targetPackId = packId, files });
            var receipt = batch.GetProperty("receipt");
            Assert.That(reader.Call(VerifyBatch, new { packId, receipt }).GetProperty("missing").GetInt32(), Is.EqualTo(1));
            Assert.That(reader.Call("ae_read_text", new { packId, path }).GetProperty("text").GetString(), Is.EqualTo("profile-specific"));
            var restrictions = writer.Call("ae_get_capabilities").GetProperty("tools").EnumerateArray()
                .Where(t => !t.GetProperty("permitted").GetBoolean()).Select(t => t.GetProperty("name").GetString()).ToArray();
            Assert.That(restrictions, Is.EquivalentTo(new[] { "ae_open_project", "ae_project_action", "ae_native_call", "ae_git_action", "ae_plugin_market", "ae_load_pack", "ae_export_asset", "ae_import_asset",
                "ae_gltf_inspect", "ae_gltf_export", "ae_gltf_import", "ae_exchange_prepare", "ae_animation_batch_export", "ae_gltf_export_rigged", "ae_gltf_import_rigged", BuildMod }));
            Assert.That(writer.Reject("ae_exchange_prepare", new { confirm = true }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject(BuildMod, new { packId, receipt, fileName = "test.pack" }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject("ae_gltf_inspect", new { fileName = "x.glb" }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject("ae_gltf_export", new { packId, path, fileName = "x.glb" }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject("ae_gltf_import", new { targetPackId = packId, targetPath = path, fileName = "x.glb" }), Does.Contain("exchange folder access"));
            const string fileName = "credential-test.txt";
            Assert.That(writer.Reject("ae_export_asset", new { packId, path, fileName }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject("ae_import_asset", new { packId, path, fileName }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject("ae_open_project", new { path = exchange }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject("ae_load_pack", new { fileName = "x.pack" }), Does.Contain("exchange folder access"));
            Assert.That(writer.Reject("ae_save_pack", new { packId, fileName = "x.pack", confirm = true }), Does.Contain("exchange folder access"));
            Assert.That(File.Exists(Path.Combine(exchange, fileName)), Is.False);

            SetClients([readerProfile, Profile("编辑", editKey, files: true)]);
            writer.Call("ae_export_asset", new { packId, path, fileName });
            Assert.That(File.ReadAllText(Path.Combine(exchange, fileName)), Is.EqualTo("profile-specific"));
            SetClients([readerProfile, writerProfile], allowUi: false, write: false);
            Assert.That(writer.Call("ae_status").GetProperty("allowWrite").GetBoolean(), Is.False);
            Assert.That(writer.Reject("ae_open_editor", new { editorId = "XML_Editor" }), Does.Contain("UI"));
            SetClients([readerProfile, Profile("编辑", editKey, enabled: false)]);
            Assert.That(writer.Reject("ae_status", new { }), Does.Contain("client key"));
            reader.Call("ae_status");
            SetClients([Profile("编辑", newKey)]);
            writer.Reject("ae_status", new { });
            reader.Reject("ae_status", new { });
            Assert.That(replacement.Call("ae_status").GetProperty("clientName").GetString(), Is.EqualTo("编辑"));
            SetClients([Profile("编辑", newKey), Profile("复制", newKey)]);
            replacement.Reject("ae_status", new { });
            SetClients([Profile("编辑", newKey)], enabled: false);
            Assert.That(replacement.Reject("ae_status", new { }), Does.Contain("access is off"));
            SetClients([]);
            replacement.Reject("ae_status", new { });
            client.Reject("ae_status", new { });
        }
        finally { SetClients([], enabled: false, require: false); }
        Assert.That(writer.Reject("ae_status", new { }), Does.Contain("shared access"));
        client.Call("ae_status");
    }
}
