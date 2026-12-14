using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameWorld.Core.Rendering;
using GameWorld.Core.WpfWindow;
using AssetEditor.Hosting.Plugins;
using AssetEditor.Services;
using AssetEditor.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Shared.Core.Plugins;
using Shared.Core.Services;
using Shared.Core.Settings;
using Shared.Ui.Common;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string PluginId = "asset-editor-mcp";

    [Test]
    public void BrowsePrefersTheMatchingHostAndUpdatesOnlyManagedOlderVersions()
    {
        var hostVersion = Version.Parse(AssetEditorHost.Version);
        var current = PluginDiscovery.Read(Plugin).Manifest!;
        Assert.That(current.Id, Is.EqualTo(PluginId));
        Assert.That(current.AssetEditorVersion, Is.EqualTo(hostVersion.ToString()));
        var candidate = Version.Parse(current.Version);
        var legacy = new Version(2, 0, 0);
        var release = new ListedRelease(candidate, hostVersion, [], "", new Uri("https://example.invalid/current.zip"), 1, new string('0', 64));
        var olderHost = release with { Version = legacy, AssetEditorVersion = new Version(0, 79, 0) };
        var listing = new ListedPlugin(PluginId, current.Name, "", "", new Uri("https://example.invalid/plugin"), [release, olderHost]);
        Assert.That(listing.ChooseRelease(hostVersion), Is.EqualTo(release));
        Assert.That(PluginListService.FindDownloads(listing, [listing], _ => false, hostVersion).Single().Release, Is.EqualTo(release));
        var legacyOnly = listing with { Releases = [olderHost] };
        Assert.That(legacyOnly.ChooseRelease(hostVersion), Is.EqualTo(olderHost));
        Assert.That(listing.ChooseRelease(olderHost.AssetEditorVersion), Is.EqualTo(olderHost));

        var root = Path.Combine(exchange, "browse");
        var plugins = Path.Combine(root, "Plugins");
        var installer = new PluginInstaller(plugins, Path.Combine(root, "PluginChanges"));
        var managed = new PluginRecord(PluginId, current.Name, legacy.ToString(), olderHost.AssetEditorVersion.ToString(),
            PluginSource.Folder, Path.Combine(plugins, PluginId), PluginStatus.Loaded);
        PluginBrowserItem Browse(ListedPlugin catalogEntry, params PluginRecord[] records)
        {
            var changes = new PluginChangesViewModel(installer, new PluginCatalog(records),
                new ApplicationSettingsService(), Mock.Of<IStandardDialogs>(), new LocalizationManager());
            return new PluginBrowserItem(catalogEntry, null, changes, hostVersion, (key, _) => key);
        }

        var clean = Browse(listing);
        Assert.That(clean.Version, Is.EqualTo(candidate));
        Assert.That(clean.CanInstall, Is.True);
        var installed = Browse(listing, managed);
        Assert.That(installed.Version, Is.EqualTo(candidate));
        Assert.That(installed.InstalledVersion, Is.EqualTo(legacy.ToString()));
        Assert.That(installed.CanInstall, Is.True);
        Assert.That(installed.InstallText, Is.EqualTo("Update"));
        Assert.That(installed.CanRemove, Is.True);
        var external = Browse(listing, managed with { Folder = Path.Combine(root, "DevPlugins", PluginId) });
        Assert.That(external.CanInstall, Is.False);
        Assert.That(external.CanRemove, Is.False);
        Assert.That(external.Note, Is.EqualTo("Unmanaged"));

        var manual = managed with { Version = current.Version, BuiltForVersion = current.AssetEditorVersion };
        Assert.That(Browse(legacyOnly, manual).CanInstall, Is.False);
        Assert.That(Browse(listing, manual).CanInstall, Is.False);

        // A numerically higher build for an older host cannot displace the exact match.
        var higher = olderHost with { Version = new Version(candidate.Major, candidate.Minor, candidate.Build + 1) };
        var mixed = listing with { Releases = [higher, release, olderHost] };
        Assert.That(Browse(mixed).Version, Is.EqualTo(candidate));
        Assert.That(Browse(mixed, managed with { Version = higher.Version.ToString() }).CanInstall, Is.False);
    }

    // Use the real installer and download verification, never the user profile or a live listing.
    private sealed class FixtureDownload(byte[] zip) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.That(request.RequestUri!.Host, Is.EqualTo("example.invalid"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        }
    }

    private async Task<string> InstallTestPackage(string archive)
    {
        var data = File.ReadAllBytes(archive);
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("plugin.json")!.Open());
        var manifest = JsonSerializer.Deserialize<JsonElement>(reader.ReadToEnd());
        Assert.That(manifest.GetProperty("id").GetString(), Is.EqualTo(PluginId));
        Assert.That(zip.GetEntry(manifest.GetProperty("entryAssembly").GetString()!), Is.Not.Null);
        Assert.That(zip.GetEntry(manifest.GetProperty("helpPage").GetString()!), Is.Not.Null);
        var version = manifest.GetProperty("version").GetString();
        var assetEditorVersion = manifest.GetProperty("assetEditorVersion").GetString();
        var listed = new
        {
            id = PluginId, name = "AssetEditorMCP", repo = "https://example.invalid/plugin",
            releases = new[] { new { version, assetEditorVersion, dependsOn = Array.Empty<string>(),
                downloadUrl = "https://example.invalid/plugin.zip", size = data.Length, sha256 = Convert.ToHexString(SHA256.HashData(data)) } }
        };
        var entry = PluginList.Parse(JsonSerializer.Serialize(new { schemaVersion = 1, plugins = new[] { listed } })).Single();
        Assert.That(assetEditorVersion, Is.EqualTo(AssetEditorHost.Version));
        var downloads = PluginListService.FindDownloads(entry, [entry], _ => false, Version.Parse(AssetEditorHost.Version));
        var root = Path.Combine(exchange, "模拟安装 AE");
        var plugins = Path.Combine(root, "Plugins");
        var changes = Path.Combine(root, "PluginChanges");
        var installed = Path.Combine(plugins, PluginId);
        var installer = new PluginInstaller(plugins, changes);
        using var corrupt = new HttpClient(new FixtureDownload([.. data[..^1], (byte)(data[^1] ^ 1)]));
        var cache = Path.Combine(root, "cache.json");
        Assert.ThrowsAsync<PluginInstallException>(() => new PluginListService(installer, corrupt, cache).InstallAsync(downloads));
        Assert.That(installer.GetPending(), Is.Empty);
        using var http = new HttpClient(new FixtureDownload(data));
        var service = new PluginListService(installer, http, cache);
        var previous = Environment.GetEnvironmentVariable("AE_MCP_TEST_PREVIOUS");
        if (!string.IsNullOrEmpty(previous))
        {
            using var old = File.OpenRead(previous);
            var oldPackage = installer.Unpack(old);
            Assert.That(oldPackage.Manifest.Id, Is.EqualTo(PluginId));
            Assert.That(Version.Parse(oldPackage.Manifest.Version), Is.LessThan(Version.Parse(version!)));
            installer.Stage(oldPackage);
            installer.ApplyPending();
            Assert.That(installer.Failures, Is.Empty);
            Assert.That(PluginDiscovery.Read(installed).Manifest?.Version, Is.EqualTo(oldPackage.Manifest.Version));
            TestContext.Out.WriteLine($"Installer upgrade {oldPackage.Manifest.Version} to {version}.");
        }
        for (var run = 0; run < 2; run++)
        {
            await service.InstallAsync(downloads);
            Assert.That(installer.GetPending().Single().Id, Is.EqualTo(PluginId));
            installer.ApplyPending();
            Assert.That(installer.Failures, Is.Empty);
            Assert.That(installer.Manages(installed), Is.True);
            Assert.That(PluginDiscovery.Read(installed).Manifest?.Version, Is.EqualTo(version));
            if (run == 0)
            {
                installer.StageRemoval(PluginId);
                installer.ApplyPending();
                Assert.That(installer.Failures, Is.Empty);
                Assert.That(Directory.Exists(installed), Is.False);
            }
        }
        TestContext.Out.WriteLine($"AE installer verified rejection, install, removal and reinstall: {installed}");
        return installed;
    }

    private static string RunProcess(string exe, string cwd, params string[] args)
        => RunClient(null, exe, cwd, args);

    private static string RunClient(string? key, string exe, string cwd, params string[] args)
    {
        var startInfo = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = cwd,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["ASSETEDITOR_MCP_PID"] = Environment.ProcessId.ToString();
        startInfo.Environment["PYTHONUTF8"] = "1";
        if (key != null)
            startInfo.Environment["ASSETEDITOR_MCP_CLIENT_KEY"] = key;
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Client test timed out.");
        }
        Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult().Trim();
    }

    [Test]
    public void ClientConfigurationsPointToInstalledServer()
    {
        var exe = Path.Combine(Plugin, "server", "AssetEditorMCP.Server.exe");
        foreach (var format in new[] { "json", "vscode", "codex" })
        {
            var config = RunProcess(exe, exchange, "--config", format);
            if (format == "codex")
            {
                Assert.That(config, Does.StartWith("[mcp_servers.asseteditor]"));
                Assert.That(JsonSerializer.Deserialize<string>(config.Split('\n')[1].Split(" = ")[1]), Is.EqualTo(exe));
                continue;
            }
            var json = JsonSerializer.Deserialize<JsonElement>(config);
            var entry = json.GetProperty(format == "json" ? "mcpServers" : "servers").GetProperty("asseteditor");
            Assert.That(entry.GetProperty("command").GetString(), Is.EqualTo(exe));
            Assert.That(entry.GetProperty("args").GetArrayLength(), Is.Zero);
            if (format == "vscode")
                Assert.That(entry.GetProperty("type").GetString(), Is.EqualTo("stdio"));
        }
    }

    [Test, Explicit("Use scripts/Test-McpClients.ps1 with isolated SDK dependencies.")]
    public void ExternalMcpClients()
    {
        var path = Environment.GetEnvironmentVariable("AE_MCP_CLIENT_TEST_DIR")!;
        var scripts = Path.Combine(Root, "Test.AssetEditorMCP", "Clients");
        var server = Path.Combine(Plugin, "server", "AssetEditorMCP.Server.exe");
        var nodeScript = Path.Combine(path, $"probe-{Guid.NewGuid():N}.mjs");
        File.Copy(Path.Combine(scripts, "probe.mjs"), nodeScript);
        ui.Invoke(() =>
        {
            var game = host.GetRequiredService<IWpfGame>();
            host.GetRequiredService<ResourceLibrary>().Initialize(game.GraphicsDevice, game.Content);
        });
        var packId = NewPack();
        const string geometry = "sdk-body.rigid_model_v2";
        ImportVariantGeometry(packId, geometry);
        ImportFixture(packId, "sdk-colour.dds", RedDxt1());
        ImportFixture(packId, "sdk.anim", SampleClip(8));
        ImportFixture(packId, "sdk.animpack", SampleBundle());
        ImportFixture(packId, "vfx/sdk.xml", Encoding.UTF8.GetBytes(EffectXml));
        ImportFixture(packId, "prefabs/sdk.bmd", SceneFixture());
        ImportFixture(packId, "scenes/sdk.csc", CscFixture());
        ImportFixture(packId, "audio/sdk.wav", Tone());
        ImportFixture(packId, "audio/sdk.bnk", TestBank(Shared.GameFormats.Wwise.Wem.V132.WemFile.CreateFromWavBytes(Tone()).WriteData()));
        ImportFixture(packId, "sdk-rig.anim", BindClip(8));
        ImportFixture(packId, "animations/skeletons/fixture.anim", BindClip(8));
        var secondRig = Shared.GameFormats.Animation.AnimationFile.Create(new Shared.ByteParsing.ByteChunk(BindClip(8)));
        secondRig.Header.SkeletonName = "other";
        ImportFixture(packId, "sdk-target.anim", Shared.GameFormats.Animation.AnimationFile.ConvertToBytes(secondRig));
        client.Call("ae_write_text", new { packId, path = "sdk.variantmeshdefinition", text = $"<VARIANT_MESH model=\"{geometry}\"/>" });
        var tabId = client.Call("ae_open_asset", new { packId, path = geometry, editorId = "Kitbash_Editor" }).GetProperty("tabId").GetString()!;
        try
        {
            var pythonKey = NewClientKey();
            var nodeKey = NewClientKey();
            SetClients([Profile("Python", pythonKey, files: true), Profile("TypeScript", nodeKey, files: true)]);
            var python = Task.Run(() => RunClient(pythonKey, Path.Combine(path, "venv", "Scripts", "python.exe"), exchange,
                Path.Combine(scripts, "probe.py"), server, packId, tabId));
            var node = Task.Run(() => RunClient(nodeKey, "node.exe", exchange, nodeScript, server, packId, tabId));
            foreach (var report in Task.WhenAll(python, node).GetAwaiter().GetResult())
                TestContext.Out.WriteLine(report);
        }
        finally { CloseFixtureModel(); }
    }

    // WPF allows one Application per process. This opt-in test runs alone in its own testhost.
    private sealed class SettingsApp(IServiceProvider provider) : Application, IAssetEditorMain
    {
        public IServiceProvider ServiceProvider => provider;
    }

    [Test, Explicit("Render the plugin settings page alone in an isolated WPF process.")]
    public void RenderPluginSettings()
    {
        SetEnv("ASSETEDITOR_MCP_ALLOW_UI", null);
        SetEnv("ASSETEDITOR_MCP_ALLOW_WRITE", null);
        ui.Invoke(() =>
        {
            var app = new SettingsApp(host) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var registration = host.GetServices<PluginSettingsPageRegistration>().Single(p => p.PluginId == PluginId);
            var service = host.GetRequiredService<ApplicationSettingsService>();
            foreach (var lang in new[] { "en", "cn" })
            {
                host.GetRequiredService<LocalizationManager>().LoadLanguage(lang);
                var page = new PluginSettingsPageViewModel(registration, "AssetEditorMCP", service);
                Assert.That(page.View, Is.InstanceOf<UserControl>());
                var view = (UserControl)page.View;
                view.Background = Brushes.White;
                view.Foreground = Brushes.Black;
                var toggle = (CheckBox)view.FindName("EnabledGrant");
                Assert.That(((TextBlock)toggle.Content).Text, Does.Not.StartWith("AssetEditorMCP."));
                Assert.That(toggle.IsChecked, Is.False);
                var options = (ComboBox)view.FindName("Format");
                var text = (TextBox)view.FindName("Snippet");
                foreach (var index in new[] { 2, 1, 0 })
                {
                    options.SelectedIndex = index;
                    Assert.That(text.Text, Does.Contain(new[] { "mcpServers", "servers", "mcp_servers" }[index]));
                }
                const int width = 500;
                view.Measure(new Size(width, double.PositiveInfinity));
                var height = (int)Math.Ceiling(view.DesiredSize.Height);
                view.Arrange(new Rect(0, 0, width, height));
                view.UpdateLayout();
                if (lang == "cn")
                {
                    toggle.SetCurrentValue(CheckBox.IsCheckedProperty, true);
                    view.UpdateLayout();
                    Assert.That(toggle.IsChecked, Is.True);
                    Assert.That(page.Apply(service), Is.True);
                }
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                var path = Path.Combine(exchange, $"settings-{lang}.png");
                using var stream = File.Create(path);
                encoder.Save(stream);
                TestContext.Out.WriteLine($"Settings screenshot: {path}");
            }
            GC.KeepAlive(app);
        });
        CheckIndividualSettings();
    }
}
