using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record ChildFile(int Index, string Name, int RecordOffset, int DataOffset, int Size)
    {
        public string Digest(byte[] source) => Convert.ToHexString(SHA256.HashData(source.AsSpan(DataOffset, Size)));
    }

    // Match AE's AnimationEntryMetaData layout. No inner serializer is needed for unknown game formats.
    private static ChildFile[] ReadAnimationIndex(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var input = new BinaryReader(stream);
        int count = input.ReadInt32();
        if (count < 0 || count > (bytes.Length - 4) / 7)
            throw new InvalidDataException("Invalid animation pack entry count.");
        var entries = new ChildFile[count];
        var utf8 = new UTF8Encoding(false, true);
        for (int i = 0; i < count; ++i)
        {
            var start = (int)stream.Position;
            int length = input.ReadInt16();
            if (length is <= 0 or > 1024)
                throw new InvalidDataException("Invalid animation pack entry name length.");
            var name = utf8.GetString(input.ReadBytes(length));
            var size = input.ReadInt32();
            if (name.Contains('\0') || size < 0 || size > stream.Length - stream.Position)
                throw new InvalidDataException($"Invalid entry {i}.");
            entries[i] = new(i, name, start, (int)stream.Position, size);
            stream.Position += size;
        }
        if (stream.Position != stream.Length)
            throw new InvalidDataException("Trailing bytes after animation pack entries.");
        return entries;
    }

    private object AnimationEntries(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 100 || r.Query?.Length > 256)
            throw new ArgumentException("Use offset >= 0, limit 1-100 and a query up to 256 characters.");
        var source = SourceOfType(r, ".animpack");
        var entries = ReadAnimationIndex(source);
        var found = entries.Where(e => e.Name.Contains(r.Query ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
        var items = found.Skip(r.Offset).Take(r.Limit)
            .Select(e => new { e.Index, e.Name, e.Size, sha256 = e.Digest(source) }).ToArray();
        return new
        {
            r.PackId, path = Paths.Asset(r.Path), sourceSha256 = AssetData.Hash(source), entryCount = entries.Length,
            matches = found.Length, r.Offset, items, nextOffset = r.Offset < found.Length - items.Length ? r.Offset + items.Length : (int?)null
        };
    }

    private object EditAnimationPack(Request r)
    {
        var source = SourceOfType(r, ".animpack");
        if (!string.Equals(AssetData.Hash(source), r.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refresh ae_animpack_entries before editing.");
        var entries = ReadAnimationIndex(source);
        var options = r.Entry ?? throw new ArgumentException("Entry required.");
        if (options.Index < 0 || options.Index >= entries.Length || options.Action is not ("extract" or "replace" or "remove" or "rename"))
            throw new ArgumentException("Use a listed index and extract, replace, rename or remove.");
        var child = entries[options.Index];
        var ext = Path.GetExtension(child.Name).ToLowerInvariant();
        byte[]? replacement = null;
        if (options.Action == "replace")
        {
            if (string.IsNullOrEmpty(ext) || ext != Path.GetExtension(Paths.Asset(options.ReplacementPath)))
                throw new ArgumentException("Use a replacement of the same file type.");
            replacement = AssetData.Read(FileInPack(new("info", options.ReplacementPackId, options.ReplacementPath)));
        }
        else if (options.ReplacementPackId != null || options.ReplacementPath != null)
            throw new ArgumentException("Only replace accepts replacement inputs.");
        if (options.Action == "rename")
        {
            var name = Paths.Asset(options.NewName);
            var encoded = Encoding.UTF8.GetBytes(name);
            if (encoded.Length > 1024 || string.IsNullOrEmpty(ext) || Path.GetExtension(name) != ext ||
                entries.Any(x => x.Name.Replace('/','\\').Equals(name,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Choose a unique internal path of the same file type, up to 1024 UTF-8 bytes.");
            int tail = child.DataOffset - sizeof(int);
            long size = child.RecordOffset + 2L + encoded.Length + source.Length - tail;
            if (size > AssetData.MaxSize) throw new InvalidDataException("The result exceeds the AE limit.");
            using var buffer = new MemoryStream((int)size);
            using var binary = new BinaryWriter(buffer);
            binary.Write(source,0,child.RecordOffset);
            binary.Write((short)encoded.Length);
            binary.Write(encoded);
            binary.Write(source,tail,source.Length-tail);
            var renamed = buffer.GetBuffer();
            var verify = ReadAnimationIndex(renamed);
            if (verify.Length != entries.Length || verify[child.Index].Name != name ||
                verify[child.Index].Digest(renamed) != child.Digest(source))
                throw new InvalidDataException("Entry verification failed.");
            return NewAssetPlan(r,".animpack",source,renamed,new { options.Action,child.Index,child.Name,newName = name,child.Size });
        }
        if (options.NewName != null) throw new ArgumentException("Only rename accepts newName.");
        var extract = options.Action == "extract";
        byte[] output;
        if (extract)
        {
            if (ext is not (".anim" or ".bin" or ".frg" or ".meta" or ".xml" or ".txt" or ".dat"))
                throw new ArgumentException("Unsupported entry extension for extraction.");
            output = source.AsSpan(child.DataOffset, child.Size).ToArray();
        }
        else
        {
            var after = child.DataOffset + child.Size;
            var remaining = source.Length - after;
            int count = entries.Length - (replacement == null ? 1 : 0);
            long length = (replacement == null ? child.RecordOffset : (long)child.DataOffset + replacement.Length) + remaining;
            if (count < 1 || length > AssetData.MaxSize)
                throw new ArgumentException("Result would be empty or too large for AE.");
            using var stream = new MemoryStream((int)length);
            using var writer = new BinaryWriter(stream);
            writer.Write(count);
            writer.Write(source, 4, child.RecordOffset - 4);
            if (replacement != null)
            {
                writer.Write(source, child.RecordOffset, child.DataOffset - 4 - child.RecordOffset);
                writer.Write(replacement.Length);
                writer.Write(replacement);
            }
            writer.Write(source, after, remaining);
            output = stream.GetBuffer();
            if (ReadAnimationIndex(output).Length != count)
                throw new InvalidDataException("Animation pack readback failed.");
        }
        return NewAssetPlan(r, extract ? ext : ".animpack", source, output, new
        {
            options.Action, child.Index, child.Name, child.Size, entrySha256 = child.Digest(source),
            options.ReplacementPackId, options.ReplacementPath, replacementSha256 = replacement == null ? null : AssetData.Hash(replacement),
            opaqueContents = true
        });
    }
}
