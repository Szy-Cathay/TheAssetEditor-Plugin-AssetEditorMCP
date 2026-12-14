using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private const string VfxPlugin = "vfx-editor";

    private object Vfx(Request r)
    {
        var options = r.Vfx ?? throw new ArgumentException("Missing VFX options.");
        if (options.Tier is < 0 or > 2 || options.Section is not ("emitters" or "effect_render_stacks") ||
            r.Offset < 0 || r.Limit is < 1 or > 100)
            throw new ArgumentException("Use emitters or effect_render_stacks, tier 0-2, offset >= 0 and limit 1-100.");
        static void CheckPath(string? path)
        {
            if (!Paths.Asset(path).Split('\\').Contains("vfx") || Path.GetExtension(path)?.ToLowerInvariant() != ".xml")
                throw new ArgumentException("Use an XML file in a vfx folder.");
        }
        CheckPath(r.Path);
        var source = SourceOfType(r, ".xml", 4 * 1024 * 1024);
        var assembly = BuiltinAssembly(VfxPlugin) ?? throw new InvalidOperationException("Enable AE's built-in VFX editor and restart.");
        try { return ReadEffect(r, options, source, assembly); }
        catch (TargetInvocationException ex) { throw new InvalidDataException($"AE VFX editor: {ex.GetBaseException().Message}"); }

        object ReadEffect(Request request, VfxOptions edit, byte[] bytes, Assembly plugin)
        {
            const string ns = "Editors.VfxEditor.Document.";
            var docType = plugin.GetType(ns + "VfxDocument", true)!;
            var tiers = plugin.GetType(ns + "TierEdits", true)!;
            var element = plugin.GetType(ns + "SpanElement", true)!;
            var attr = element.GetMethod("Attr")!;
            string? Attr(object node, string key) => (string?)attr.Invoke(node, [key]);
            object[] Children(object? node) => node == null ? [] :
                ((IEnumerable)element.GetProperty("Children")!.GetValue(node)!).Cast<object>().ToArray();
            object Load(byte[] input)
            {
                var doc = docType.GetMethod("Load")!.Invoke(null, [input])!;
                if (!(bool)docType.GetProperty("IsEffect")!.GetValue(doc)!)
                    throw new InvalidDataException("Not an AE effect document.");
                return doc;
            }
            byte[] Save(object doc) => (byte[])docType.GetMethod("Save")!.Invoke(doc, null)!;
            object[] Section(object doc, string name) => Children(docType.GetMethod("Section")!.Invoke(doc, [name]));
            object Find(object doc) => Section(doc, edit.Section).SingleOrDefault(c => Attr(c, "id") == edit.Id)
                ?? throw new ArgumentException("Unknown component id.");
            static bool Numeric(string? value) => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && float.IsFinite(parsed);
            var document = Load(bytes);
            var sourceSha256 = AssetData.Hash(bytes);
            if (request.Tool == "vfxInfo")
            {
                var components = Section(document, edit.Section);
                var rows = new List<object>();
                int total = 0;
                foreach (var component in components)
                {
                    var id = Attr(component, "id");
                    if (edit.Id != null && id != edit.Id)
                        continue;
                    var explicitNames = new HashSet<string>();
                    var properties = Children(component);
                    if (properties.Length > 2048)
                        throw new InvalidDataException("Too many VFX elements in a component.");
                    foreach (var property in properties)
                    {
                        var name = Attr(property, "name");
                        if (name == null || !explicitNames.Add(name))
                            continue;
                        if (explicitNames.Count > 512)
                            throw new InvalidDataException("Too many properties in a component.");
                        var current = tiers.GetMethod("Effective")!.Invoke(null, [component, name, edit.Tier]);
                        if (current == null || total++ < request.Offset || rows.Count >= request.Limit)
                            continue;
                        var ownTier = (int)tiers.GetMethod("TierOf")!.Invoke(null, [current])!;
                        var fields = new Dictionary<string, string>();
                        foreach (var field in new[] { "value", "min", "max" })
                            if (Attr(current, field) is { Length: <= 128 } value && Numeric(value))
                                fields[field] = value;
                        rows.Add(new { id, name, ownTier, inherited = edit.Tier != ownTier,
                            kind = element.GetProperty("Name")!.GetValue(current), numericFields = fields });
                    }
                }
                return new
                {
                    request.PackId, path = Paths.Asset(request.Path), sourceSha256, edit.Section, edit.Tier,
                    encoding = docType.GetProperty("Encoding")!.GetValue(document)!.ToString(), componentCount = components.Length,
                    references = Section(document, "vfx_references").Length, total, items = rows,
                    nextOffset = request.Offset < total - rows.Count ? request.Offset + rows.Count : (int?)null
                };
            }
            CheckPath(request.TargetPath);
            if (string.IsNullOrWhiteSpace(edit.Id) || string.IsNullOrWhiteSpace(edit.Property) ||
                edit.Field is not ("value" or "min" or "max") || edit.Value is not float newValue || !float.IsFinite(newValue))
                throw new ArgumentException("Specify component id, property, numeric field and finite value.");
            if (!string.Equals(request.SourceSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refresh ae_vfx_inspect before editing.");
            if (!Save(document).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("The source would not roundtrip byte-for-byte.");
            var parent = Find(document);
            string?[] ValuesAt(object container, string field) => Enumerable.Range(0, 3).Select(t =>
                tiers.GetMethod("Effective")!.Invoke(null, [container, edit.Property, t]) is { } prop ? Attr(prop, field) : null).ToArray();
            var before = ValuesAt(parent, edit.Field);
            var next = newValue.ToString("R", CultureInfo.InvariantCulture);
            if (!Numeric(before[edit.Tier]) || float.Parse(before[edit.Tier]!, CultureInfo.InvariantCulture) == newValue)
                throw new ArgumentException("Choose a different value for an existing scalar field.");
            var changes = tiers.GetMethod("SetProperty")!.Invoke(null,
                [document, parent, edit.Property, edit.Field, edit.Tier, next, !edit.Linked]);
            docType.GetMethod("Apply")!.Invoke(document, [changes]);
            var output = Save(document);
            if (output.Length > 4 * 1024 * 1024)
                throw new InvalidDataException("Effect exceeds 4 MiB.");
            var stored = Find(Load(output));
            var after = ValuesAt(stored, edit.Field);
            var min = ValuesAt(stored, "min");
            var max = ValuesAt(stored, "max");
            for (int i = 0; i < 3; ++i)
            {
                var changed = i == edit.Tier || edit.Linked && before[i] == before[edit.Tier];
                if (after[i] != (changed ? next : before[i]))
                    throw new InvalidDataException("VFX tier readback mismatch.");
                if (changed && edit.Field != "value" && (!Numeric(min[i]) || !Numeric(max[i]) ||
                    float.Parse(min[i]!, CultureInfo.InvariantCulture) > float.Parse(max[i]!, CultureInfo.InvariantCulture)))
                    throw new ArgumentException("An edited range must have numeric min <= max at every affected tier.");
            }
            return NewAssetPlan(request, ".xml", bytes, output, new { edit.Section, edit.Id, edit.Property, edit.Field,
                edit.Tier, edit.Linked, before, after });
        }
    }
}
