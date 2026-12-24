using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Shared.GameFormats.Audio.Containers.Wav;
using Shared.GameFormats.Audio.Formats.Pcm;
using Shared.GameFormats.Wwise;
using Shared.GameFormats.Wwise.Wem.V132;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private const int AudioLimit = AssetData.MaxSize;
    private sealed record Section(int Offset, int Length);

    // Guard all chunk sizes before passing media to AE's parsers. The last odd-length
    // RIFF payload may end exactly at EOF. BNK chunks do not use RIFF padding.
    private static Dictionary<string, Section> AudioSections(byte[] data, bool wave)
    {
        if (wave && (data.Length < 12 || !data.AsSpan().StartsWith("RIFF"u8) ||
            BitConverter.ToUInt32(data, 4) != data.Length - 8 || !data.AsSpan(8).StartsWith("WAVE"u8)))
            throw new InvalidDataException("Expected a complete RIFF WAVE file.");
        var sections = new Dictionary<string, Section>();
        for (int i = wave ? 12 : 0; i < data.Length;)
        {
            if (data.Length - i < 8)
                throw new InvalidDataException("Invalid audio chunk header.");
            var name = Encoding.ASCII.GetString(data, i, 4);
            var length = BitConverter.ToInt32(data, i + 4);
            i += 8;
            if (length < 0 || length > data.Length - i)
                throw new InvalidDataException("Truncated audio chunk.");
            if (!sections.TryAdd(name, new(i, length)) && name is "fmt " or "data" or "BKHD" or "HIRC" or "DIDX" or "DATA")
                throw new InvalidDataException("Ambiguous audio chunk.");
            i += length;
            if (wave && i < data.Length) i += length & 1;
        }
        return sections;
    }

    private static PcmAudio DecodeShortClip(byte[] bytes, string extension)
    {
        if (bytes.Length > AudioLimit)
            throw new InvalidDataException("Audio exceeds the AE byte array limit.");
        var chunks = AudioSections(bytes, true);
        if (!chunks.TryGetValue("fmt ", out var fmt) || !chunks.TryGetValue("data", out var data) ||
            fmt.Length < 16 || fmt.Offset > data.Offset || data.Length == 0)
            throw new InvalidDataException("Expected an audio format followed by non-empty sample data.");
        var fields = bytes.AsSpan(fmt.Offset, fmt.Length);
        int channels = BitConverter.ToUInt16(fields[2..]);
        uint rate = BitConverter.ToUInt32(fields[4..]);
        if (channels is not (1 or 2) || rate is < 8000 or > 48000)
            throw new InvalidDataException("Use mono or stereo audio at 8–48 kHz.");
        PcmAudio pcm;
        if (extension == ".wav")
        {
            if (BitConverter.ToUInt16(fields) != 1 || BitConverter.ToUInt16(fields[14..]) != 16 ||
                BitConverter.ToUInt16(fields[12..]) != 2 * channels || BitConverter.ToUInt32(fields[8..]) != 2 * channels * rate ||
                data.Length % (2 * channels) != 0)
                throw new InvalidDataException("Expected interleaved signed PCM16 WAV.");
            pcm = WavFile.CreateFromBytes(bytes).Audio;
        }
        else
        {
            if (fmt.Length != 66 || BitConverter.ToInt32(fields[24..]) <= 0 ||
                (long)BitConverter.ToInt32(fields[24..]) * channels * 4 > Array.MaxLength || fields[64] is < 6 or > 13 ||
                fields[65] < fields[64] || fields[65] > 13)
                throw new InvalidDataException("Expected a short Wwise Vorbis V132 clip.");
            int seek = BitConverter.ToInt32(fields[40..]);
            int first = BitConverter.ToInt32(fields[44..]);
            if (seek < 0 || seek > data.Length - 2 || seek % 4 != 0 ||
                first < seek + 2 + BitConverter.ToUInt16(bytes, data.Offset + seek) || first >= data.Length)
                throw new InvalidDataException("Invalid WEM seek table or setup packet.");
            int packets = 0;
            for (int i = first; i < data.Length;)
            {
                if (data.Length - i < 2)
                    throw new InvalidDataException("Incomplete or excessive WEM packets.");
                packets++;
                int size = BitConverter.ToUInt16(bytes, data.Offset + i);
                if (size == 0 || size > data.Length - i - 2)
                    throw new InvalidDataException("Incomplete WEM packet.");
                i += 2 + size;
            }
            if ((long)packets * (1 << fields[65]) > Array.MaxLength / (4 * channels))
                throw new InvalidDataException("WEM decoding budget exceeded.");
            pcm = WemConverter.ToPcm(bytes);
            if (Math.Abs(pcm.SampleCount - BitConverter.ToInt32(fields[24..])) > (1 << fields[65]))
                throw new InvalidDataException("Decoded length disagrees with WEM metadata.");
        }
        if (pcm.BitsPerSample != 16 || pcm.SampleRate != rate || pcm.Channels != channels ||
            pcm.SampleCount < 1)
            throw new InvalidDataException("Use a non-empty decodable PCM16 clip.");
        return pcm;
    }

    private static object Levels(PcmAudio pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm.Data.AsSpan());
        double sum = 0;
        var peaks = new double[32];
        for (int i = 0; i < samples.Length; i++)
        {
            double value = samples[i] / 32768.0;
            int bin = (int)((long)i / pcm.Channels * peaks.Length / pcm.SampleCount);
            peaks[bin] = Math.Max(peaks[bin], Math.Abs(value));
            sum += value * value;
        }
        return new { pcm.SampleRate, pcm.Channels, frames = pcm.SampleCount, seconds = (double)pcm.SampleCount / pcm.SampleRate,
            peak = peaks.Max(), rms = Math.Sqrt(sum / samples.Length), peaks };
    }

    private object AudioAsset(Request r)
    {
        var path = Paths.Asset(r.Path);
        var ext = Path.GetExtension(path);
        if (ext is not (".wem" or ".wav"))
            throw new ArgumentException("Choose a .wav or .wem.");
        var bytes = SourceOfType(r, ext, AudioLimit);
        var sourceSha256 = AssetData.Hash(bytes);
        if (r.Tool == "audioConvert") RequireSource(r, sourceSha256);
        var pcm = DecodeShortClip(bytes, ext);
        if (r.Tool == "audioInfo")
            return new { r.PackId, path, sourceSha256, codec = ext == ".wem" ? "Wwise Vorbis V132" : "PCM16", audio = Levels(pcm) };

        var edit = r.Audio ?? throw new ArgumentException("Missing audio options.");
        var target = Path.GetExtension(Paths.Asset(r.TargetPath));
        if (target is not (".wav" or ".wem"))
            throw new ArgumentException("Choose a new WAV or WEM filename.");
        var end = edit.End ?? pcm.SampleCount;
        if (edit.Start < 0 || end <= edit.Start || end > pcm.SampleCount ||
            !float.IsFinite(edit.GainDb) || edit.GainDb is < -60 or > 12)
            throw new ArgumentException("Use a non-empty decoded frame range [startFrame,endFrame) and finite gainDb -60 to +12.");
        if (target == ".wem" && pcm.SampleRate is not (44100 or 48000))
            throw new ArgumentException("For WEM encoding use 44.1 or 48 kHz input.");
        var stride = 2 * pcm.Channels;
        pcm.Data = pcm.Data.AsSpan(edit.Start * stride, (end - edit.Start) * stride).ToArray();
        if (edit.GainDb != 0)
        {
            var gain = Math.Pow(10, edit.GainDb / 20.0);
            foreach (ref short sample in MemoryMarshal.Cast<byte, short>(pcm.Data.AsSpan()))
            {
                var value = Math.Round(sample * gain);
                if (value is < short.MinValue or > short.MaxValue)
                    throw new ArgumentException("Gain would clip the PCM signal. Lower gainDb.");
                sample = (short)value;
            }
        }
        var wave = new WavFile { Audio = pcm }.WriteData();
        var output = target == ".wav" ? wave : WemFile.CreateFromWavBytes(wave).WriteData();
        var check = DecodeShortClip(output, target);
        if (check.SampleRate != pcm.SampleRate || check.Channels != pcm.Channels ||
            (target == ".wav" ? !pcm.Data.AsSpan().SequenceEqual(check.Data) : Math.Abs(check.SampleCount - pcm.SampleCount) > 2048))
            throw new InvalidDataException("Encoded clip failed verification.");
        return NewAssetPlan(r, target, bytes, output, new { startFrame = edit.Start, endFrame = end, edit.GainDb,
            inputFrames = pcm.SampleCount, lossy = target == ".wem", preservesMetadata = false, decoded = Levels(check) });
    }

    private sealed record BankRow(string Kind, uint Id, string Type, long Offset, int Bytes);

    private object SoundBank(Request r)
    {
        CheckPage(r);
        var path = Paths.Asset(r.Path);
        var bytes = SourceOfType(r, ".bnk");
        var sourceSha256 = AssetData.Hash(bytes);
        var chunks = AudioSections(bytes, false);
        if (!chunks.TryGetValue("BKHD", out var header) || header.Length is < 20 or > 4096 ||
            chunks.TryGetValue("HIRC", out var hirc) && (hirc.Length < 4 || BitConverter.ToUInt32(bytes, hirc.Offset) > (hirc.Length - 4) / 9) ||
            chunks.TryGetValue("DIDX", out var didx) && didx.Length % 12 != 0)
            throw new InvalidDataException("Invalid or oversized bank index.");
        var bankId = BitConverter.ToUInt32(bytes, header.Offset + 4);
        var index = BnkFile.BuildIndex(path, bytes.Length, (offset, length) => bytes.AsSpan(checked((int)offset), length).ToArray());
        if (index.DidxEntries.Count > 0 && (!chunks.TryGetValue("DATA", out var block) ||
            index.DidxEntries.Any(e => (long)e.Offset + e.Size > block.Length)))
            throw new InvalidDataException("Embedded media extends outside the bank DATA section.");
        var id = r.Audio?.Id;
        if (r.Tool == "bankInfo")
        {
            var rows = index.HircEntries.Select(e => new BankRow("object", e.Header.Id, e.Header.HircType.ToString(), e.Offset, e.Length))
                .Concat(index.DidxEntries.Select(e => new BankRow("media", e.Id, "DIDX", index.DataOffset!.Value + e.Offset, (int)e.Size)))
                .Where(e => id == null || e.Id == id).ToList();
            var items = rows.Skip(r.Offset).Take(r.Limit).ToList();
            return new { r.PackId, path, sourceSha256, bankId, version = index.BankGeneratorVersion, index.LanguageId,
                objectCount = index.HircEntries.Count, mediaCount = index.DidxEntries.Count, total = rows.Count, items,
                nextOffset = r.Offset < rows.Count - items.Count ? r.Offset + items.Count : (int?)null };
        }
        RequireSource(r, sourceSha256);
        var matches = index.DidxEntries.Where(m => m.Id == id).Take(2).ToList();
        if (matches.Count != 1 || matches[0].Size > AudioLimit)
            throw new ArgumentException("Choose a unique embedded media id.");
        var entry = matches[0];
        var output = bytes.AsSpan(checked((int)(index.DataOffset!.Value + entry.Offset)), (int)entry.Size).ToArray();
        if (r.Tool == "bankRaw") return NewAssetPlan(r, ".wem", bytes, output, new { bankId, id, byteExact = true,
            riff = output.AsSpan().StartsWith("RIFF"u8), decoded = false });
        var decoded = DecodeShortClip(output, ".wem");
        return NewAssetPlan(r, ".wem", bytes, output, new { bankId, id, decoded = Levels(decoded), byteExact = true });
    }
}
