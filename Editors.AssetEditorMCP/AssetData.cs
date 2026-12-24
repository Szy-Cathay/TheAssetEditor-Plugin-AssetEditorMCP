using System.IO;
using System.Security.Cryptography;
using System.Text;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Models.FileSources;

namespace AssetEditorMCP;

internal static class AssetData
{
    internal const int MaxSize = 0x7FFFFFC7; // CLR byte array ceiling. AE codecs materialize a single entry.
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    internal static long Size(PackFile file) =>
        file.DataSource is PackedFileSource { IsCompressed: true } source ? source.UncompressedSize : file.DataSource.Size;

    internal static bool CanRead(PackFile file) =>
        file.DataSource.Size is >= 0 and <= MaxSize && Size(file) is >= 0 and <= MaxSize;

    internal static byte[] Read(PackFile file)
    {
        if (!CanRead(file))
            throw new InvalidDataException("Entry cannot fit in an AE byte array.");
        var data = file.DataSource.ReadData();
        if (data.LongLength != Size(file))
            throw new InvalidDataException("Asset size changed during read. Refresh AE.");
        return data;
    }

    internal static string Decode(byte[] data)
    {
        var text = Utf8.GetString(data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? data.AsSpan(3) : data);
        if (text.Contains('\0'))
            throw new InvalidDataException("Not UTF-8 text. Use ae_read_bytes or raw import/export.");
        return text;
    }

    internal static byte[] Encode(string? text, byte[]? previous)
    {
        if (text == null || text.Contains('\0') || Utf8.GetByteCount(text) > 256 * 1024)
            throw new ArgumentException("Provide UTF-8 text up to 256 KiB, without NUL.");
        if (previous != null)
        {
            Decode(previous);
            if (previous.AsSpan().StartsWith(Encoding.UTF8.Preamble))
                return [.. Encoding.UTF8.Preamble, .. Utf8.GetBytes(text)];
        }
        return Utf8.GetBytes(text);
    }

    private static int End(int offset, int limit, int length)
    {
        if (offset < 0 || offset > length || limit is < 1 or > 65536)
            throw new ArgumentException("Offset outside data or limit outside 1-65536.");
        return offset + Math.Min(limit, length - offset);
    }

    internal static byte[] Replace(byte[] original, string? find, string? replacement)
    {
        ArgumentException.ThrowIfNullOrEmpty(find);
        ArgumentNullException.ThrowIfNull(replacement);
        if (replacement.Contains('\0') || Utf8.GetByteCount(replacement) > 256 * 1024)
            throw new InvalidDataException("Invalid replacement. Use UTF-8 text up to 256 KiB without NUL.");
        var text = Decode(original);
        var index = text.IndexOf(find, StringComparison.Ordinal);
        if (index < 0 || text.IndexOf(find, index + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidDataException("The fragment must match exactly once.");
        var changed = string.Concat(text.AsSpan(0, index), replacement, text.AsSpan(index + find.Length));
        var bom = original.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        if (Utf8.GetByteCount(changed) + (bom ? 3 : 0) > MaxSize)
            throw new InvalidDataException("Encoded result exceeds the AE byte array limit.");
        return Utf8.GetBytes(bom ? "\uFEFF" + changed : changed);
    }

    internal static object Text(PackFile file, int offset, int limit)
    {
        var data = Read(file);
        var text = Decode(data);
        var end = End(offset, limit, text.Length);
        if (offset < text.Length && char.IsLowSurrogate(text[offset]))
            throw new ArgumentException("Offset inside a Unicode character.");
        if (end < text.Length && char.IsLowSurrogate(text[end]))
            end += end == offset + 1 ? 1 : -1;
        return new { text = text[offset..end], offset, length = text.Length,
            nextOffset = end < text.Length ? end : (int?)null, sha256 = Hash(data) };
    }

    internal static object Bytes(PackFile file, int offset, int limit)
    {
        var data = Read(file);
        var end = End(offset, limit, data.Length);
        return new { base64 = Convert.ToBase64String(data, offset, end - offset), offset, length = data.Length,
            nextOffset = end < data.Length ? end : (int?)null, sha256 = Hash(data) };
    }
}
