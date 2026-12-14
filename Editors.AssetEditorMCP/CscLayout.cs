using System.Buffers.Binary;
using System.IO;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

// Bound lengths, group counts and recursion before the host allocates ESF collections.
// Only rewrite fixed-width ROOT values. Re-serializing the scene normalizes legacy tables.
internal sealed record CscLayout(int DurationOffset, int FocusOffset)
{
    internal static CscLayout Check(byte[] data)
    {
        using var reader = new BinaryReader(new MemoryStream(data, false));
        var input = reader.BaseStream;
        static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("Unsupported or malformed CSC record layout.");
        }
        var signature = reader.ReadUInt32();
        Require(signature is 0xabca or 0xabcb);
        input.Position = 12;
        var table = reader.ReadUInt32();
        Require(table >= 21 && table < data.Length);
        input.Position = table;
        var names = reader.ReadUInt16();
        var rootName = BitConverter.ToUInt16(data, 17);
        Require(rootName < names);
        for (int i = 0; i < names; i++)
        {
            var length = reader.ReadUInt16();
            if (i == rootName)
                Require(length == 4 && data.AsSpan((int)input.Position).StartsWith("ROOT"u8));
            input.Position += length;
        }
        foreach (int width in new[] { 2, 1 })
        {
            var count = reader.ReadUInt32();
            Require(count <= 65536);
            for (int i = 0; i < count; i++)
            {
                long length = signature == 0xabca ? reader.ReadUInt16() : reader.ReadUInt32();
                Require(length <= 65535);
                input.Position += length * width + 4;
                Require(input.Position <= data.Length);
            }
        }
        Require(input.Position == data.Length);
        input.Position = 16;
        int Size()
        {
            int value = 0;
            for (int i = 0; i < 4; i++)
            {
                var b = reader.ReadByte();
                value = (value << 7) | (b & 127);
                if (b < 128) return value;
            }
            throw new InvalidDataException("CSC size exceeds bounds.");
        }
        int remaining = 200000, start = -1;
        void Node(int depth, long end)
        {
            Require(depth <= 64 && --remaining >= 0);
            int tag = reader.ReadByte();
            if (depth == 0) Require((tag & 0xc0) == 0x80);
            if (tag >= 0x80)
            {
                input.Position += depth == 0 || (tag & 0x20) != 0 ? 3 : 1;
                int size = Size();
                bool grouped = (tag & 0x40) != 0;
                int groups = grouped ? Size() : 1;
                long limit = input.Position + size;
                Require(limit <= end && groups <= 65536 && (!grouped || groups <= size));
                if (depth == 0) start = (int)input.Position;
                for (int i = 0; i < groups; i++)
                {
                    long next = grouped ? Size() + input.Position : limit;
                    Require(next <= limit);
                    while (input.Position < next) Node(depth + 1, next);
                    Require(input.Position == next);
                }
                Require(input.Position == limit);
                return;
            }
            int width = tag switch
            {
                1 or 2 or 6 or 0x16 or 0x1a or 0x23 => 1,
                3 or 7 or 0x10 or 0x17 or 0x1b or 0x24 => 2,
                0x18 or 0x1c => 3,
                4 or 8 or 10 or 14 or 15 or 0x21 or 0x25 => 4,
                5 or 9 or 11 or 12 => 8,
                13 => 12,
                >= 0x12 and <= 0x15 or 0x19 or 0x1d => 0,
                >= 0x41 and <= 0x5c => Size(),
                _ => throw new InvalidDataException("Unknown CSC field type.")
            };
            input.Position += width;
            Require(input.Position <= end);
        }
        Node(0, table);
        Require(input.Position == table && start >= 0 && start + 18 <= table);
        Require(data[start] == 10 && data[start + 5] == 13);
        return new(start + 1, start + 6);
    }

    internal byte[] Patch(byte[] source, float oldDuration, Vector3 oldFocus, float duration, Vector3 focus)
    {
        var output = (byte[])source.Clone();
        void Set(int offset, float old, float value)
        {
            if (!float.IsFinite(value) || BinaryPrimitives.ReadSingleLittleEndian(source.AsSpan(offset)) != old)
                throw new InvalidDataException("CSC header disagrees with the editor.");
            if (old != value) BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan(offset), value);
        }
        Set(DurationOffset, oldDuration, duration);
        Set(FocusOffset, oldFocus.X, focus.X);
        Set(FocusOffset + 4, oldFocus.Y, focus.Y);
        Set(FocusOffset + 8, oldFocus.Z, focus.Z);
        return output;
    }
}
