using System.IO;
using System.Reflection;
using System.Text.Json;
using Shared.GameFormats.AnimationMeta.Parsing;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static readonly MetaDataFileParser MetaParser = new(new MetaDataDatabase());
    private static readonly JsonSerializerOptions FieldJson = new(Protocol.Json) { IncludeFields = true };
    private static PropertyInfo[] TagFields(ParsedMetadataAttribute item) =>
        item.GetType().GetProperties().Where(p => p.CanWrite && p.Name != "Version" &&
            p.GetCustomAttribute<MetaDataTagAttribute>() != null).ToArray();

    private static object EventRow(ParsedMetadataAttribute item, int index)
    {
        var props = TagFields(item);
        return new
        {
            index, tag = item.Name, item.Version, layout = item.GetType().Name,
            opaque = item is ParsedUnknownMetadataAttribute, bytes = item.Data?.Length,
            fields = props.ToDictionary(p => p.Name, p => JsonSerializer.SerializeToElement(p.GetValue(item), FieldJson)),
            editable = props.Where(p => p.GetCustomAttribute<MetaDataTagAttribute>()!.IsEditable).Select(p => p.Name).ToArray()
        };
    }

    private static ParsedMetadataFile ParseMeta(byte[] data)
    {
        if (data.Length < 8 || BitConverter.ToInt32(data) != 2 || BitConverter.ToUInt32(data, 4) > (data.Length - 8) / 6)
            throw new InvalidDataException("Invalid v2 META header or count.");
        var file = MetaParser.ParseFile(data);
        if (file.Attributes.Count != BitConverter.ToInt32(data, 4))
            throw new InvalidDataException("AE could not delimit all META records.");
        return file;
    }

    private object ReadMeta(Request r)
    {
        if (Path.GetExtension(Paths.Asset(r.Path)) != ".meta")
            throw new ArgumentException("Select a .meta file.");
        var bytes = AssetData.Read(FileInPack(r));
        var sourceSha256 = AssetData.Hash(bytes);
        var file = ParseMeta(bytes);
        var events = file.Attributes;
        if (r.Tool == "metaInspect")
        {
            CheckPage(r);
            return new { r.PackId, r.Path, sourceSha256, file.Version, total = events.Count,
                unknown = events.Count(t => t is ParsedUnknownMetadataAttribute),
                items = events.Skip(r.Offset).Take(r.Limit).Select((t, i) => EventRow(t, r.Offset + i)).ToArray(),
                nextOffset = r.Offset < events.Count - r.Limit ? r.Offset + (int?)r.Limit : null };
        }

        RequireSource(r, sourceSha256);
        if (!MetaParser.GenerateBytes(file.Version, file).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Source does not round-trip through AE. No events changed.");
        var changes = r.Options?.Deserialize<MetaChange[]>(Protocol.Json);
        if (changes is not { Length: > 0 }) throw new ArgumentException("Supply META changes.");
        foreach (var change in changes)
        {
            var index = change.Index ?? (change.Action == "add" ? events.Count : -1);
            if (index < 0 || index > events.Count || (index == events.Count && change.Action != "add"))
                throw new ArgumentException("Invalid event index.");
            ParsedMetadataAttribute item;
            switch (change.Action)
            {
                case "remove":
                    events.RemoveAt(index);
                    continue;
                case "move":
                    if (change.ToIndex is not int dest || dest < 0 || dest >= events.Count)
                        throw new ArgumentException("Invalid destination index.");
                    item = events[index];
                    events.RemoveAt(index);
                    events.Insert(dest, item);
                    continue;
                case "add":
                    if (string.IsNullOrWhiteSpace(change.Tag) || change.Version is not int version)
                        throw new ArgumentException("Supply tag and version.");
                    var layouts = MetaParser.GetDatabase().GetDefinition($"{change.Tag}_{version}");
                    var type = layouts.FirstOrDefault(t => change.Layout == null || t.Name == change.Layout)
                        ?? throw new ArgumentException("Unknown event layout.");
                    item = (ParsedMetadataAttribute)Activator.CreateInstance(type)!;
                    item.Name = change.Tag;
                    item.Version = version;
                    events.Insert(index, item);
                    break;
                case "duplicate":
                    var copy = MetaParser.Serialize(events[index], out _) ?? throw new InvalidDataException("Cannot copy event.");
                    var raw = new ParsedUnknownMetadataAttribute { Name = events[index].Name, Version = events[index].Version, Data = copy };
                    item = events[index] is ParsedUnknownMetadataAttribute ? raw : MetaParser.DeSerialize(raw, out _)
                        ?? throw new InvalidDataException("Cannot decode copied event.");
                    events.Insert(index + 1, item);
                    break;
                case "set":
                    item = events[index];
                    break;
                default: throw new ArgumentException("Use add, set, duplicate, move or remove.");
            }
            var fields = TagFields(item).ToDictionary(p => p.Name);
            foreach (var (name, value) in change.Fields ?? [])
            {
                if (!fields.TryGetValue(name, out var field) || !field.GetCustomAttribute<MetaDataTagAttribute>()!.IsEditable)
                    throw new ArgumentException($"Unknown or read-only field {name}.");
                var parsed = value.Deserialize(field.PropertyType, FieldJson) ?? throw new ArgumentException("Null META field.");
                if (parsed is string text && text.Contains('\0')) throw new ArgumentException("Invalid META text.");
                field.SetValue(item, parsed);
            }
            if (fields.GetValueOrDefault("StartTime")?.GetValue(item) is float start &&
                fields.GetValueOrDefault("EndTime")?.GetValue(item) is float end && end > 0 && end < start)
                throw new ArgumentException("EndTime precedes StartTime.");
        }
        var output = MetaParser.GenerateBytes(file.Version, file);
        var check = ParseMeta(output);
        if (output.AsSpan().SequenceEqual(bytes) || !MetaParser.GenerateBytes(file.Version, check).AsSpan().SequenceEqual(output) ||
            !check.Attributes.Select(t => (t.Name, t.Version, t.GetType())).SequenceEqual(events.Select(t => (t.Name, t.Version, t.GetType()))))
            throw new InvalidDataException("Unchanged or ambiguous META result.");
        return NewAssetPlan(r, ".meta", bytes, output, new { changes = changes.Length, total = events.Count,
            unknown = events.Count(t => t is ParsedUnknownMetadataAttribute) });
    }
}
