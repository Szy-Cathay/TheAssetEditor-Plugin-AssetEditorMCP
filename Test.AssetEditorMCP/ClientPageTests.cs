using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AssetEditor.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Plugins;
using Shared.Core.Services;
using Shared.Core.Settings;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private void CheckIndividualSettings()
    {
        var registration = host.GetServices<PluginSettingsPageRegistration>().Single(p => p.PluginId == PluginId);
        var service = host.GetRequiredService<ApplicationSettingsService>();
        static void Click(UserControl view, string name) =>
            ((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Check(UserControl view, string name) =>
            ((CheckBox)view.FindName(name)).SetCurrentValue(CheckBox.IsCheckedProperty, true);
        static string ExtractKey(TextBox snippet) => JsonDocument.Parse(snippet.Text).RootElement
            .GetProperty("mcpServers").GetProperty("asseteditor").GetProperty("env").GetProperty("ASSETEDITOR_MCP_CLIENT_KEY").GetString()!;
        static void Layout(UserControl view)
        {
            view.Measure(new Size(460, double.PositiveInfinity));
            view.Arrange(new Rect(0, 0, 460, Math.Ceiling(view.DesiredSize.Height)));
            view.UpdateLayout();
        }

        var key = ui.Invoke(() =>
        {
            var page = new PluginSettingsPageViewModel(registration, "AssetEditorMCP", service);
            var view = (UserControl)page.View;
            Layout(view);
            Check(view, "RequireKey");
            var name = (TextBox)view.FindName("NewName");
            var snippet = (TextBox)view.FindName("Snippet");
            Assert.That(snippet.Text, Is.Empty);
            name.Text = "客户端 A";
            Click(view, "AddClient");
            Layout(view);
            var first = ExtractKey(snippet);
            Assert.That(first.Length, Is.EqualTo(64));
            name.Text = "客户端 a";
            Click(view, "AddClient");
            Assert.That(((ComboBox)view.FindName("ClientPicker")).Items.Count, Is.EqualTo(1));
            Click(view, "RenewClient");
            var issued = ExtractKey(snippet);
            Assert.That(issued == first, Is.False);
            Check(view, "ProfileUi");
            var format = (ComboBox)view.FindName("Format");
            format.SelectedIndex = 1;
            var server = JsonDocument.Parse(snippet.Text).RootElement.GetProperty("servers").GetProperty("asseteditor");
            Assert.That(server.GetProperty("env").GetProperty("ASSETEDITOR_MCP_CLIENT_KEY").GetString() == issued, Is.True);
            format.SelectedIndex = 2;
            Assert.That(snippet.Text.Contains("[mcp_servers.asseteditor.env]\nASSETEDITOR_MCP_CLIENT_KEY = \"" + issued + "\""), Is.True);
            Assert.That(page.Apply(service), Is.True);
            Assert.That(service.ToJson().Contains(issued) || service.ToJson().Contains(first), Is.False);
            return issued;
        });

        using var individual = new StdioClient(Plugin, key: key);
        for (int i = 0; i < 50; i++)
            individual.Call("ae_status");
        var status = individual.Call("ae_status");
        Assert.That(status.GetProperty("clientName").GetString(), Is.EqualTo("客户端 A"));
        Assert.That(status.GetProperty("allowUi").GetBoolean(), Is.False, "The shared upper bound must still apply");
        individual.Reject("ae_read_text", new { packId = "unused", path = "private-asset.txt" });
        individual.Reject("ae_write_text", new { packId = "unused", path = "private-asset.txt", text = "private-value" });
        client.Reject("ae_status", new { });

        ui.Invoke(() =>
        {
            foreach (var lang in new[] { "en", "cn" })
            {
                host.GetRequiredService<LocalizationManager>().LoadLanguage(lang);
                var page = new PluginSettingsPageViewModel(registration, "AssetEditorMCP", service);
                var view = (UserControl)page.View;
                view.Background = Brushes.White;
                view.Foreground = Brushes.Black;
                Layout(view);
                ((ComboBox)view.FindName("ClientPicker")).SelectedIndex = 0;
                ((Expander)view.FindName("Activity")).IsExpanded = true;
                Layout(view);
                Assert.That(((CheckBox)view.FindName("ProfileUi")).IsChecked, Is.True);
                Assert.That(((TextBox)view.FindName("Snippet")).Text, Is.Empty);
                Assert.That(((Button)view.FindName("CopyButton")).IsEnabled, Is.False);
                var log = ((TextBox)view.FindName("Entries")).Text;
                Assert.That(log.Split('\n').Length, Is.EqualTo(50));
                Assert.That(log.Contains(key) || log.Contains("private-"), Is.False);
                Assert.That(log, Does.Contain("ae_read_text").And.Contain("客户端 A").And.Not.Contain("AssetEditorMCP."));
                var bitmap = new RenderTargetBitmap(460, (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                var path = Path.Combine(exchange, $"clients-{lang}.png");
                using var stream = File.Create(path);
                encoder.Save(stream);
                TestContext.Out.WriteLine($"Settings screenshot: {path}");
                if (lang == "cn")
                {
                    Click(view, "RemoveClient");
                    Assert.That(page.Apply(service), Is.True);
                }
            }
        });
        individual.Reject("ae_status", new { });
    }
}
