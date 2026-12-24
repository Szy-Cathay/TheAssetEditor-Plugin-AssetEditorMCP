using System.Collections;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Shared.ByteParsing;
using Shared.GameFormats.AnimationPack;
using Shared.GameFormats.Bmd;
using Shared.GameFormats.MusicDat;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record DocumentView(JsonNode Root, Func<byte[]> Save);
    private static readonly JsonSerializerOptions DataJson = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    private static string Escape(string key) => key.Replace("~", "~0").Replace("/", "~1");
    private static JsonNode? At(JsonNode root, string pointer)
    {
        if (pointer == "") return root;
        if (!pointer.StartsWith('/')) throw new ArgumentException("Use a JSON pointer starting at /.");
        JsonNode? node = root;
        foreach (var part in pointer[1..].Split('/'))
        {
            var key = part.Replace("~1", "/").Replace("~0", "~");
            node = node switch
            {
                JsonObject obj when obj.TryGetPropertyValue(key, out var child) => child,
                JsonArray arr when int.TryParse(key, out int i) && (uint)i < arr.Count => arr[i],
                _ => throw new ArgumentException($"Missing data pointer {pointer}.")
            };
        }
        return node;
    }

    private object StructuredData(Request r)
    {
        CheckPage(r);
        var file = FileInPack(r);
        var data = AssetData.Read(file);
        var hash = AssetData.Hash(data);
        var path = Paths.Asset(r.Path);
        var ext = Path.GetExtension(path);
        var doc = DataView(path, data);
        if (r.Tool == "dataRead")
        {
            var pointer = r.Query ?? "";
            var node = At(doc.Root, pointer);
            var entries = node switch
            {
                JsonObject obj => obj.AsEnumerable(),
                JsonArray arr => arr.Select((n, i) => KeyValuePair.Create(i.ToString(), n)),
                _ => []
            };
            var total = node is JsonObject o ? o.Count : node is JsonArray a ? a.Count : 0;
            var items = entries.Skip(r.Offset).Take(r.Limit).Select(e => new
            {
                pointer = pointer + "/" + Escape(e.Key), kind = e.Value?.GetValueKind().ToString(),
                count = e.Value is JsonArray array ? array.Count : e.Value is JsonObject obj ? (int?)obj.Count : null,
                value = e.Value is JsonValue v && v.ToJsonString().Length <= 2048 ? v : null
            }).ToList();
            return new { path, sourceSha256 = hash, pointer, total, value = node as JsonValue, items,
                nextOffset = r.Offset + items.Count < total ? r.Offset + items.Count : (int?)null };
        }
        RequireSource(r, hash);
        if (BmdFileNames.IsBmd(path) != BmdFileNames.IsBmd(Paths.Asset(r.TargetPath))) throw new ArgumentException("Keep the BMD file naming convention.");
        if (path.EndsWith(".twui.xml",StringComparison.OrdinalIgnoreCase) &&
            !Paths.Asset(r.TargetPath).EndsWith(".twui.xml",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a .twui.xml target.");
        bool normalized = false;
        if (ext is ".bin" or ".bmd" or ".dat" or ".csc")
        {
            var baseline = doc.Save();
            normalized = !baseline.AsSpan().SequenceEqual(data);
            if (normalized && (ext != ".csc" || !JsonNode.DeepEquals(doc.Root, DataView(path, baseline).Root) ||
                !DataView(path, baseline).Save().AsSpan().SequenceEqual(baseline)))
                throw new InvalidDataException("Host cannot round-trip the unmodified binary.");
        }
        var edits = r.Options!.Value.Deserialize<DataChange[]>(Protocol.Json)!;
        if (edits.Length == 0) throw new ArgumentException("Supply changes.");
        foreach (var c in edits)
        {
            if (string.IsNullOrEmpty(c.Pointer)) throw new ArgumentException("Choose a field.");
            var old = At(doc.Root, c.Pointer);
            var fresh = JsonNode.Parse(c.Value.GetRawText());
            if (ext == ".dat" && !(c.Pointer.StartsWith("/StringConstants/") || c.Pointer.EndsWith("/InitialValue")) ||
                ext is ".csc" or ".dat" && c.Action != "set")
                throw new ArgumentException("Unsupported music or scene change.");
            switch (c.Action)
            {
                case "set" when old is JsonValue && fresh is JsonValue &&
                    (old.GetValueKind() == fresh.GetValueKind() || old.GetValueKind() is JsonValueKind.False or JsonValueKind.True &&
                     fresh.GetValueKind() is JsonValueKind.False or JsonValueKind.True):
                    old.ReplaceWith(fresh);
                    break;
                case "append" when old is JsonArray list: list.Add(fresh); break;
                case "insert" when old?.Parent is JsonArray list: list.Insert(old.GetElementIndex(), fresh); break;
                case "remove" when old?.Parent is JsonArray list: list.RemoveAt(old.GetElementIndex()); break;
                default: throw new ArgumentException($"Invalid action or type at {c.Pointer}.");
            }
        }
        var output = doc.Save();
        if (output.AsSpan().SequenceEqual(data)) throw new ArgumentException("Changes had no effect.");
        var check = DataView(path, output);
        if (!JsonNode.DeepEquals(check.Root, doc.Root)) throw new InvalidDataException("Data lost or changed on readback. Check field types and precision.");
        return NewAssetPlan(r, ext, data, output, new { changes = edits.Length, format = ext, normalized });
    }

    private DocumentView DataView(string path, byte[] data)
    {
        static DocumentView Binary<T>(T input, Func<T, byte[]> writer)
        {
            var tree = JsonSerializer.SerializeToNode(input, DataJson)!;
            return new(tree, () => writer(tree.Deserialize<T>(DataJson)!));
        }
        if (BmdFileNames.IsBmd(path)) return Binary(BmdParser.Parse(data), x => BmdWriter.Write(x));
        switch (Path.GetExtension(path))
        {
            case ".bin" when data.Length > 16 && BitConverter.ToInt32(data) == 3:
                var campaign = CampaignAnimationBinLoader.Load(new ByteChunk(data));
                return Binary(campaign, x => CampaignAnimationBinLoader.Write(x, x.Reference));
            case ".dat" when Path.GetFileName(path).Contains("music", StringComparison.OrdinalIgnoreCase):
                return Binary(MusicDatParser.Parse(data), MusicDatParser.Write);
            case ".mproj": case ".aproj":
                var json = JsonNode.Parse(Encoding.UTF8.GetString(data).TrimStart('\uFEFF'),
                    documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false })!.AsObject();
                return new(json, () => JsonSerializer.SerializeToUtf8Bytes(json, DataJson));
            case ".xml" when path.Split('\\').Contains("vfx"):
                try { return XmlView(data); }
                catch (XmlException) { return EffectFragment(data); }
            case ".xml" when path.EndsWith(".twui.xml",StringComparison.OrdinalIgnoreCase):
            case ".material":
                return XmlView(data);
            case ".csc": return CscView(data);
            default: throw new ArgumentException("Expected BMD, CSC, campaign animation .bin, music .dat, .aproj, .mproj, VFX XML or .material.");
        }
    }

    // AE effect files can contain multiple top-level elements. Present one virtual
    // parent only for fragments, and retain the original declaration and encoding.
    private DocumentView EffectFragment(byte[] data)
    {
        var type = BuiltinAssembly(VfxPlugin)?.GetType("Editors.VfxEditor.Document.VfxDocument",true)!;
        object Load(byte[] bytes) => type?.GetMethod("Load")!.Invoke(null,[bytes])
            ?? throw new InvalidOperationException("Enable the VFX editor.");
        var doc = Load(data);
        if (!(bool)RequiredPart(doc,"IsEffect")) throw new InvalidDataException("Not an effect.");
        var body = (string)RequiredPart(doc,"Text");
        var prefix = body.StartsWith("<?xml ",StringComparison.Ordinal) ? body[..(body.IndexOf("?>",StringComparison.Ordinal)+2)] : "";
        var wrapper = XmlView(Encoding.UTF8.GetBytes("<AE_fragment>" + body[prefix.Length..] + "</AE_fragment>"));
        return new DocumentView(wrapper.Root, () =>
        {
            var xml = Encoding.UTF8.GetString(wrapper.Save());
            if (!xml.StartsWith("<AE_fragment>",StringComparison.Ordinal) || !xml.EndsWith("</AE_fragment>",StringComparison.Ordinal))
                throw new InvalidDataException("Do not change the virtual root.");
            var text = prefix + xml["<AE_fragment>".Length..^"</AE_fragment>".Length];
            byte[] bytes = RequiredPart(doc,"Encoding").ToString() switch
            {
                "Utf16Bom" => [0xff,0xfe,.. Encoding.Unicode.GetBytes(text)],
                "Utf8Bom" => [0xef,0xbb,0xbf,.. Encoding.UTF8.GetBytes(text)],
                _ => Encoding.UTF8.GetBytes(text)
            };
            if (!(bool)RequiredPart(Load(bytes),"IsEffect")) throw new InvalidDataException("Invalid edited effect.");
            return bytes;
        });
    }

    private static DocumentView XmlView(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        JsonObject Node(XNode n)
        {
            if (n is XElement e) return new() { ["name"] = e.Name.ToString(),
                ["attributes"] = new JsonObject(e.Attributes().Select(a => KeyValuePair.Create(a.Name.ToString(), (JsonNode?)JsonValue.Create(a.Value)))),
                ["children"] = new JsonArray(e.Nodes().Select(Node).Cast<JsonNode>().ToArray()) };
            return n switch
            {
                XText text => new() { [n is XCData ? "cdata" : "text"] = text.Value },
                XComment comment => new() { ["comment"] = comment.Value },
                _ => throw new InvalidDataException("Unsupported XML node.")
            };
        }
        XNode Build(JsonNode n)
        {
            if (n["text"] != null) return new XText((string)n["text"]!);
            if (n["comment"] != null) return new XComment((string)n["comment"]!);
            if (n["cdata"] != null) return new XCData((string)n["cdata"]!);
            return new XElement((string)n["name"]!,
                n["attributes"]!.AsObject().Select(a => new XAttribute(a.Key, (string)a.Value!)),
                n["children"]!.AsArray().Select(c => Build(c!)));
        }
        var root = Node(doc.Root!);
        return new(root, () =>
        {
            var clone = new XDocument(doc);
            clone.Root!.ReplaceWith(Build(root));
            using var output = new MemoryStream();
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false),
                OmitXmlDeclaration = doc.Declaration == null, NewLineHandling = NewLineHandling.None })) clone.Save(writer);
            return output.ToArray();
        });
    }
    private DocumentView CscView(byte[] data)
    {
        CscLayout.Check(data);
        var asm = BuiltinAssembly(CscPlugin) ?? throw new InvalidOperationException("Enable AE CSC.");
        const string prefix = "Editors.CscEditor.Data.";
        var scene = asm.GetType(prefix + "CscScene", true)!.GetMethod("Load")!.Invoke(null, [data])!;
        var writer = asm.GetType(prefix + "CscSceneWriter", true)!.GetMethod("Write")!;
        var updates = new List<Action>();
        static object? Get(object obj, string key) => obj.GetType().GetProperty(key)!.GetValue(obj);
        static IEnumerable<object> Children(object obj, string key) => ((IEnumerable)Get(obj, key)!).Cast<object>();
        JsonObject Fields(object item, params string[] names)
        {
            var values = new JsonObject();
            foreach (var name in names)
            {
                var property = item.GetType().GetProperty(name)!;
                var before = property.GetValue(item);
                values[name] = JsonSerializer.SerializeToNode(before, DataJson);
                updates.Add(() =>
                {
                    var value = values[name]?.Deserialize(property.PropertyType, DataJson);
                    if (!Equals(value, before)) property.SetValue(item, value);
                });
            }
            return values;
        }
        JsonArray Channels(object group) => new(Children(group, "Channels").Select(channel =>
        {
            var fields = Fields(channel, "Header", "ModeA", "ModeB");
            fields["Keys"] = new JsonArray(Children(channel, "Keyframes").Select(key =>
                (JsonNode)Fields(key, "Time", "Value", "ModeIn", "ModeOut")).ToArray());
            return (JsonNode)fields;
        }).ToArray());
        var root = Fields(scene, "Duration", "Radius");
        var elements = new JsonArray();
        var list = (IEnumerable)scene.GetType().GetMethod("AllElementsIncludingNested")!.Invoke(scene, null)!;
        foreach (var e in list)
        {
            var item = Fields(e, "Begin", "End", "TimingMode", "AssetPath");
            item["Id"] = (int)Get(e, "Id")!;
            foreach (var group in new[] { "Position", "Rotation", "Scale", "Weight" })
                if (Get(e, group) is object child) item[group] = Channels(child);
            item["TypeGroups"] = new JsonArray(Children(e, "TypeGroups").Select(v => (JsonNode)Channels(v)).ToArray());
            elements.Add(item);
        }
        root["Elements"] = elements;
        return new(root, () =>
        {
            foreach (var update in updates) update();
            return (byte[])writer.Invoke(null, [scene])!;
        });
    }
}
