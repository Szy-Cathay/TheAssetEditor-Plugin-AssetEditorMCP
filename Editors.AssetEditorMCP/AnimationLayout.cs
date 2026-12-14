using System.Buffers.Binary;
using System.IO;
using System.Text;
using Shared.ByteParsing;
using Shared.GameFormats.Animation;

namespace AssetEditorMCP;

// Validate sizes before the AE decoder allocates bone arrays, ranges and decoded frames.
// Keep original wire offsets so cutting a clip never requantizes another channel.
internal sealed record AnimationLayout(AnimationFile File, int DurationOffset, AnimationLayout.Block[] Blocks)
{
    internal sealed record Block(int PartStart, int Start, int Stride, int Frames)
    {
        internal int Samples => Stride == 0 ? 1 : Frames;
    }

    internal int FrameCount => Blocks.Sum(b => b.Samples);

    internal static AnimationLayout Parse(byte[] bytes)
    {
        if (bytes.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("Use an animation up to 16 MiB.");
        using var stream = new MemoryStream(bytes, writable: false);
        using var input = new BinaryReader(stream, Encoding.UTF8);
        int Count(int max, string field, int min = 0)
        {
            var n = input.ReadInt32();
            return n >= min && n <= max ? n : throw new InvalidDataException($"Unsupported animation {field} ({n}).");
        }
        void Skip(int n)
        {
            if (n < 0 || n > stream.Length - stream.Position)
                throw new InvalidDataException("Truncated animation.");
            stream.Position += n;
        }
        void Name()
        {
            var length = input.ReadInt16();
            if (length > 1024)
                throw new InvalidDataException("Animation name is too long.");
            Skip(length);
        }
        var version = Count(8, "version", 4);
        Skip(4);
        var fps = input.ReadSingle();
        Name();
        if (version >= 7)
            for (var i = Count(256, "flag count"); i > 0; --i)
                Name();
        int durationOffset = (int)stream.Position;
        var seconds = input.ReadSingle();
        if (!float.IsFinite(fps) || fps <= 0 || !float.IsFinite(seconds) || seconds < 0)
            throw new InvalidDataException("Invalid frame rate or duration.");
        var bones = Count(256, "bone count", 1);
        for (int i = 0; i < bones; ++i)
        {
            Name();
            Count(bones - 1, "parent", -1);
        }
        if (version == 8)
            Skip(4);
        var blocks = new Block[version == 8 ? Count(64, "part count", 1) : 1];
        long frames = 0;
        for (int part = 0; part < blocks.Length; part++)
        {
            int partStart = (int)stream.Position;
            int stride = 0, fixedBytes = 0;
            int[] packedCounts = new int[4];
            if (version == 8)
            {
                for (int channel = 0; channel < 2; channel++)
                for (int i = 0; i < bones; i++)
                {
                    int rate = input.ReadSByte();
                    if (rate == 0)
                        continue;
                    if (channel == 0 ? Math.Abs(rate) is not (3 or 12) : Math.Abs(rate) is not (4 or 8))
                        throw new InvalidDataException("Invalid animation packing.");
                    packedCounts[(rate < 0 ? 0 : 2) + channel]++;
                    if (rate < 0)
                        fixedBytes -= rate;
                    else
                        stride += rate;
                }
                var t = Count(1024, "translation range count");
                var q = Count(1024, "rotation range count");
                Skip(t * 24 + q * 32);
            }
            else
                Skip(8 * bones);
            int Channels(int kind)
            {
                var n = Count(bones, "track count");
                if (version == 8 && n != packedCounts[kind])
                    throw new InvalidDataException("Animation channel count disagrees with packing.");
                return n;
            }
            if (version >= 7)
            {
                int fixedSize = Channels(0) * 12 + Channels(1) * 8;
                Skip(version == 8 ? fixedBytes : fixedSize);
            }
            int rawSize = Channels(2) * 12 + Channels(3) * 8;
            if (version != 8)
                stride = rawSize;
            int count = Count(12000, "frame count");
            frames += Math.Max(1, count);
            if (frames > 12000 || frames * bones > 1_000_000 || (stride != 0 && count == 0))
                throw new InvalidDataException("Invalid or excessive animation frames.");
            blocks[part] = new(partStart, (int)stream.Position, stride, count);
            Skip(checked(stride * count));
        }
        if (stream.Position != stream.Length)
            throw new InvalidDataException("Unexpected trailing animation bytes.");
        var file = AnimationFile.Create(new ByteChunk(bytes));
        foreach (var bone in file.Bones)
        {
            var parent = bone.ParentId;
            for (int depth = 0; parent != -1; ++depth)
            {
                if (depth >= bones)
                    throw new InvalidDataException("Cyclic animation hierarchy.");
                parent = file.Bones[parent].ParentId;
            }
        }
        foreach (var part in file.AnimationParts)
        {
            if (part.StaticFrame != null)
                ValidateFrame(part.StaticFrame);
            foreach (var sample in part.DynamicFrames)
                ValidateFrame(sample);
            var dynamicFrame = part.DynamicFrames.FirstOrDefault();
            Validate(part.TranslationMappings, part.StaticFrame?.Transforms.Count, dynamicFrame?.Transforms.Count);
            Validate(part.RotationMappings, part.StaticFrame?.Quaternion.Count, dynamicFrame?.Quaternion.Count);
        }
        return new(file, durationOffset, blocks);

        static void ValidateFrame(AnimationFile.Frame frame)
        {
            foreach (var t in frame.Transforms)
                if (!float.IsFinite(t.X) || !float.IsFinite(t.Y) || !float.IsFinite(t.Z))
                    throw new InvalidDataException("Non-finite translation channel.");
            foreach (var q in frame.Quaternion)
                if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W))
                    throw new InvalidDataException("Non-finite rotation channel.");
        }

        static void Validate(List<AnimationFile.AnimationBoneMapping> mappings, int? fixedCount, int? changing)
        {
            foreach (var m in mappings)
                if (m.HasValue && (m.Id < 0 || m.Id >= ((m.IsStatic ? fixedCount : changing) ?? 0)))
                    throw new InvalidDataException("Animation channel mapping exceeds its frame.");
        }
    }

    internal byte[] Trim(byte[] source, int first, int last)
    {
        if (first < 0 || last <= first || last >= FrameCount || Blocks.Any(b => b.Stride == 0))
            throw new ArgumentException("Use at least two consecutive frames from a dynamic clip without static-only parts.");
        int count = last - first + 1;
        using var result = new MemoryStream(source.Length);
        result.Write(source, 0, Blocks[0].PartStart);
        int start = 0, parts = 0;
        Span<byte> size = stackalloc byte[4];
        foreach (var block in Blocks)
        {
            var from = Math.Max(0, first - start);
            var take = Math.Min(block.Frames, last + 1 - start) - from;
            start += block.Frames;
            if (take <= 0)
                continue;
            if (take == 1)
                throw new ArgumentException("Avoid leaving just one dynamic frame at a part boundary.");
            result.Write(source, block.PartStart, block.Start - block.PartStart - 4);
            BinaryPrimitives.WriteInt32LittleEndian(size, take);
            result.Write(size);
            result.Write(source, block.Start + from * block.Stride, take * block.Stride);
            ++parts;
        }
        var bytes = result.ToArray();
        if (File.Header.Version == 8)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(Blocks[0].PartStart - 4), parts);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(DurationOffset), (count - 1) / File.Header.FrameRate);
        var check = Parse(bytes);
        if (check.FrameCount != count)
            throw new InvalidDataException("Animation trim readback mismatch.");
        return bytes;
    }
}
