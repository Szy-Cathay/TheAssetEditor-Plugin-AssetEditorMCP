using System.IO;
using System.Text;
using System.Text.Json;
using Shared.Core.Games;
using Shared.Core.Settings;
using Shared.Core.Plugins;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record ProfileCopy(string FileName, string Sha256, int Size);
    private readonly Dictionary<Guid, ProfileCopy> profiles = new();

    private string PrivateExchange(Request r)
    {
        if (r.SessionId is not Guid id || !scratch.TryGetValue(id, out var root) || root != exchange)
            throw new InvalidOperationException("First create a private session with ae_exchange_prepare.");
        return root;
    }

    private object ConfigurePlugin(Request r)
    {
        var p = catalog.Plugins.SingleOrDefault(p => p.Id == r.Query)
            ?? throw new ArgumentException("Select an installed plugin ID.");
        var change = r.Options!.Value.Deserialize<PluginChange>(Protocol.Json)!;
        var profile = settings;
        ProfileCopy? snapshot = null;
        if (change.Isolated)
        {
            var root = PrivateExchange(r);
            // Never serialize personal settings, client grants or unrelated plugins into the exchange.
            profile = new ApplicationSettingsService(settings.CurrentSettings.CurrentGame) { AllowSettingsUpdate = true };
            if (profiles.TryGetValue(r.SessionId!.Value, out snapshot))
            {
                using var input = File.OpenRead(Paths.Exchange(root, snapshot.FileName, false));
                if (input.Length != snapshot.Size) throw new IOException("Isolated settings size changed.");
                var bytes = new byte[snapshot.Size];
                input.ReadExactly(bytes);
                if (AssetData.Hash(bytes) != snapshot.Sha256) throw new IOException("Isolated settings changed.");
                profile.LoadFromJson(Encoding.UTF8.GetString(bytes));
            }
        }
        var current = profile.CurrentSettings.DisabledPlugins;
        var disabled = current.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (change.Enabled is bool on)
        {
            if (p.Id == "asset-editor-mcp" || p.Folder == null || p.Status is PluginStatus.Revoked or PluginStatus.Failed)
                throw new InvalidOperationException("This plugin is managed by the host or unavailable.");
            if (on)
            {
                if (p.DependsOn.Any(d => disabled.Contains(d) || !catalog.Plugins.Any(x => x.Id == d)))
                    throw new InvalidOperationException("Enable required plugins first.");
                disabled.Remove(p.Id);
            }
            else
            {
                var dependents = catalog.Plugins.Where(x => !disabled.Contains(x.Id) &&
                    x.DependsOn.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).Select(x => x.Id).ToArray();
                if (dependents.Length != 0) throw new InvalidOperationException("Disable dependents first: " + string.Join(", ", dependents));
                disabled.Add(p.Id);
            }
        }
        string[] fields = p.Id switch
        {
            "better-ui" => ["Enabled","Preset","Accent","Density","FontScale"],
            "blender-controls" => ["EnableNavigation","EnableKitbashModeling","EnableAltNavigation"],
            _ => []
        };
        object? edited = null, original = null;
        Dictionary<string, string?> Snapshot(object? value) => value == null ? [] :
            fields.ToDictionary(k => k, k => value.GetType().GetProperty(k)!.GetValue(value)?.ToString());
        if (p.Status == PluginStatus.Loaded && fields.Length > 0)
        {
            var type = p.Assembly!.GetType(p.Id == "better-ui" ? "Editors.Appearance.Settings.AppearanceSettings" :
                "Editors.BlenderControls.Settings.BlenderControlsSettings", true)!;
            original = profile.CreatePluginSettingsCopy(p.Id, type);
            edited = profile.CreatePluginSettingsCopy(p.Id, type);
        }
        foreach (var (key, value) in change.Values ?? [])
        {
            if (edited == null || !fields.Contains(key)) throw new ArgumentException($"Unknown or unavailable setting {key}.");
            var prop = edited.GetType().GetProperty(key)!;
            if (prop.PropertyType.IsEnum)
            {
                if (!Enum.GetNames(prop.PropertyType).Contains(value.GetString())) throw new ArgumentException("Unknown preset.");
                prop.SetValue(edited, Enum.Parse(prop.PropertyType, value.GetString()!));
            }
            else if (key == "FontScale")
            {
                int scale = value.GetInt32();
                if (scale is < 90 or > 125 || scale % 5 != 0) throw new ArgumentException("FontScale 90-125 in steps of 5.");
                prop.SetValue(edited, scale);
            }
            else prop.SetValue(edited, value.GetBoolean());
        }
        var plan = new { p.Id, p.Version, change.Isolated, snapshot, status = p.Status.ToString(), p.DependsOn, enabled = !current.Contains(p.Id),
            nextEnabled = !disabled.Contains(p.Id), before = Snapshot(original), after = Snapshot(edited),
            canPersist = profile.AllowSettingsUpdate, restartRequired = change.Enabled != null };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(plan, Protocol.Json));
        if (r.Confirm)
        {
            if (!profile.AllowSettingsUpdate || planSha256 != r.ExpectedSha256 ||
                change.Enabled == null && change.Values is not { Count: > 0 })
                throw new InvalidOperationException("Review the requested change and ensure AE allows saving profile.");
            try
            {
                if (edited != null && change.Values != null) profile.ApplyPluginSettings(p.Id, edited);
                profile.CurrentSettings.DisabledPlugins = disabled.ToList();
                if (change.Isolated)
                {
                    var bytes = Encoding.UTF8.GetBytes(profile.ToJson());
                    snapshot = new ProfileCopy($"settings-{Guid.NewGuid():N}.json", AssetData.Hash(bytes), bytes.Length);
                    WriteExchange(Paths.Exchange(PrivateExchange(r), snapshot.FileName, true), bytes, snapshot.Sha256);
                    profiles[r.SessionId!.Value] = snapshot;
                }
                else profile.Save();
            }
            catch
            {
                profile.CurrentSettings.DisabledPlugins = current;
                if (original != null) profile.ApplyPluginSettings(p.Id, original);
                throw;
            }
        }
        return new { plan, planSha256, applied = r.Confirm, snapshot };
    }

    private object PackReport(Request r)
    {
        CheckPage(r);
        var pack = Pack(r.PackId);
        if (pack.ContainerType == PackFileContainerType.Database) throw new ArgumentException("Use ae_search_assets for indexed databases.");
        var filter = (r.Query ?? "").Replace('/', '\\');
        var ext = (r.Extension ?? "").TrimStart('.');
        var utf8 = Encoding.UTF8.GetBytes(r.Text ?? "");
        var wide = Encoding.Unicode.GetBytes(r.Text ?? "");
        var rows = new List<object>();
        int matches = 0;
        long size = 0;
        var types = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, file) in pack.GetAllFiles().OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            if (!path.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                ext.Length > 0 && !path.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase)) continue;
            if (utf8.Length != 0)
            {
                var data = AssetData.Read(file);
                if (data.AsSpan().IndexOf(utf8) < 0 && data.AsSpan().IndexOf(wide) < 0) continue;
            }
            var suffix = Path.GetExtension(path);
            types[suffix] = types.GetValueOrDefault(suffix) + 1;
            var bytes = AssetData.Size(file);
            size += bytes;
            if (matches++ < r.Offset || rows.Count >= r.Limit) continue;
            object? details = null;
            if (r.Rebuild)
            {
                try { details = Inspector.Read(file); }
                catch (Exception error) when (error is not OutOfMemoryException) { details = new { error = error.Message }; }
            }
            rows.Add(new { path, bytes, details });
        }
        return new { r.PackId, matches, size, types, items = rows, nextOffset = r.Offset + rows.Count < matches ? r.Offset + rows.Count : (int?)null };
    }
}
