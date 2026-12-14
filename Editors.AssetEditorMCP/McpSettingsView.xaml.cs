using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Shared.Ui.Common;

namespace AssetEditorMCP;

public partial class McpSettingsView : UserControl
{
    // Only the settings page that issued a key can show it. AE persists the digest.
    private readonly Dictionary<ClientGrant, string> issued = [];
    private static string Label(string key) => LocExtension.GetText("AssetEditorMCP." + key);

    public McpSettingsView()
    {
        InitializeComponent();
        var launch = new McpSettings.Session();
        if (launch.Overrides)
        {
            OverrideNotice.Visibility = Visibility.Visible;
            Permissions.IsEnabled = false;
        }
        Format.SelectedIndex = 0;
        Loaded += (_, _) => SelectFirst();
    }

    private void SelectFirst()
    {
        if (ClientPicker.SelectedIndex < 0 && ClientPicker.Items.Count > 0)
            ClientPicker.SelectedIndex = 0;
        UpdateSnippet();
    }

    private void AccessChanged(object sender, RoutedEventArgs args)
    {
        if (ClientPanel == null)
            return;
        ClientPanel.Visibility = RequireKey.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SelectFirst();
    }

    private void AddProfile(object sender, RoutedEventArgs args)
    {
        var name = NewName.Text.Trim();
        if (DataContext is not McpSettings settings || name.Length is < 1 or > 40 || name.Any(char.IsControl) ||
            settings.Clients.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ProfileFeedback.Text = Label("InvalidName");
            return;
        }
        var client = new ClientGrant { Name = name };
        issued[client] = client.IssueKey();
        settings.Clients.Add(client);
        ClientPicker.SelectedItem = client;
        NewName.Clear();
        UpdateSnippet();
    }

    private void RenewProfile(object sender, RoutedEventArgs args)
    {
        if (ClientPicker.SelectedItem is not ClientGrant client)
            return;
        issued[client] = client.IssueKey();
        UpdateSnippet();
    }

    private void RemoveProfile(object sender, RoutedEventArgs args)
    {
        if (DataContext is not McpSettings settings || ClientPicker.SelectedItem is not ClientGrant client)
            return;
        issued.Remove(client);
        settings.Clients.Remove(client);
        SelectFirst();
    }

    private void ProfileChanged(object sender, SelectionChangedEventArgs args) => UpdateSnippet();
    private void FormatChanged(object sender, SelectionChangedEventArgs args) => UpdateSnippet();

    private void UpdateSnippet()
    {
        if (Format == null || Format.SelectedItem is not ComboBoxItem { Tag: string format })
            return;
        var selected = ClientPicker.SelectedItem as ClientGrant;
        Profile.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
        ProfileFeedback.Text = "";
        string? key = null;
        if (RequireKey.IsChecked == true && (selected == null || !issued.TryGetValue(selected, out key)))
        {
            Snippet.Clear();
            Snippet.Visibility = Visibility.Collapsed;
            CopyButton.IsEnabled = false;
            Result.Text = Label(selected == null ? "SelectClient" : "KeyUnavailable");
            return;
        }
        var server = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!, "server", ClientConfiguration.Executable);
        Snippet.Visibility = Visibility.Visible;
        Snippet.Text = ClientConfiguration.Format(format, server, key);
        CopyButton.IsEnabled = File.Exists(server);
        Result.Text = !CopyButton.IsEnabled ? Label("Missing") : key == null ? "" : Label("KeyWarning");
    }

    private void RefreshHistory(object sender, RoutedEventArgs args)
    {
        if (Application.Current is not IAssetEditorMain app ||
            app.ServiceProvider.GetService(typeof(CallHistory)) is not CallHistory history)
            return;
        Entries.Text = string.Join(Environment.NewLine, history.Latest().Select(e =>
            $"{e.Time:HH:mm:ss}  {e.Client ?? "—"}  {e.Tool}  {Label(e.Outcome)}  {e.Milliseconds} ms"));
        if (Entries.Text.Length == 0)
            Entries.Text = Label("Empty");
    }

    private void Copy(object sender, RoutedEventArgs args)
    {
        try
        {
            Clipboard.SetText(Snippet.Text);
            Result.Text = LocExtension.GetText("AssetEditorMCP.Copied");
        }
        catch (ExternalException)
        {
            Result.Text = LocExtension.GetText("AssetEditorMCP.ClipboardBusy");
        }
    }
}
