using System.Buffers.Binary;
using System.IO;
using System.Media;
using System.Text.Json;
using Shared.GameFormats.Audio.Containers.Wav;
using Shared.GameFormats.Wwise;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private SoundPlayer? player;
    private MemoryStream? playbackStream;
    private object PlayAudio(Request r)
    {
        void Stop()
        {
            player?.Stop();
            player?.Dispose();
            player = null;
            playbackStream?.Dispose();
            playbackStream = null;
        }
        if (r.Query == "stop") { Stop(); return new { stopped = true }; }
        var ext = Path.GetExtension(Paths.Asset(r.Path));
        if (r.Query != "play" || ext is not (".wav" or ".wem")) throw new ArgumentException("Use play with .wav/.wem or stop.");
        var clip = DecodeShortClip(SourceOfType(r, ext), ext);
        if (r.Confirm)
        {
            Stop();
            playbackStream = new MemoryStream(new WavFile { Audio = clip }.WriteData(), false);
            player = new SoundPlayer(playbackStream);
            player.Play();
        }
        return new { started = r.Confirm, audio = Levels(clip) };
    }

    private sealed record SoundLink(string Path, string PackId, uint Id, string Kind, uint[] Targets, bool Decoded);
    private static bool ModernBank(uint version) => version is 132 or 135 or 136 or 2147483784;
    private static BnkFile.Index BankIndex(string path, byte[] bytes)
    {
        _ = AudioSections(bytes, false);
        return BnkFile.BuildIndex(path, bytes.Length, (offset, length) => bytes.AsSpan(checked((int)offset), length).ToArray());
    }

    private static uint[] Actions(ReadOnlySpan<byte> body)
    {
        if (body.Length == 0 || body.Length != 1 + body[0] * 4) throw new InvalidDataException("Unsupported event layout.");
        var ids = new uint[body[0]];
        for (int i = 0; i < ids.Length; i++) ids[i] = BinaryPrimitives.ReadUInt32LittleEndian(body[(1+i*4)..]);
        return ids;
    }

    private object TraceBanks(Request r)
    {
        CheckPage(r);
        var sources = r.Options!.Value.Deserialize<BankSource[]>(Protocol.Json)!;
        if (sources.Length == 0) throw new ArgumentException("Supply BNKs from loaded packs.");
        var links = new List<(uint Id, Func<SoundLink> Decode)>();
        foreach (var source in sources.Distinct())
        {
            var data = SourceOfType(new("info", source.PackId, source.Path), ".bnk");
            var index = BankIndex(source.Path, data);
            foreach (var entry in index.HircEntries)
            {
                links.Add((entry.Header.Id, () =>
                {
                    var start = checked((int)entry.Offset);
                    var body = data.AsSpan(start + 9, entry.Length - 9);
                    var kind = entry.Header.HircType.ToString();
                    uint[]? targets = !ModernBank(index.BankGeneratorVersion) ? null : kind switch
                    {
                        "Event" when body.Length > 0 && body.Length == 1 + body[0] * 4 => Actions(body),
                        "Action" when body.Length >= 6 => [BinaryPrimitives.ReadUInt32LittleEndian(body[2..])],
                        "Sound" when body.Length >= 9 => [BinaryPrimitives.ReadUInt32LittleEndian(body[5..])],
                        _ => null
                    };
                    if (targets == null)
                    {
                        var parsed = DecodeObject(source.Path,index,data.AsSpan(start,entry.Length).ToArray());
                        targets = HircLinks(parsed);
                    }
                    return new(source.Path, source.PackId, entry.Header.Id, kind, targets ?? [], targets != null);
                }));
            }
            foreach (var media in index.DidxEntries)
                links.Add((media.Id, () => new(source.Path, source.PackId, media.Id, "DIDX", [], true)));
        }
        var indexById = links.ToLookup(l => l.Id);
        var visited = new HashSet<uint>();
        var queue = new Queue<uint>();
        queue.Enqueue(r.Audio!.Id!.Value);
        var result = new List<SoundLink>();
        while (queue.TryDequeue(out var id))
        {
            if (!visited.Add(id)) continue;
            if (!indexById.Contains(id)) result.Add(new("", "", id, "unresolved", [], false));
            foreach (var row in indexById[id])
            {
                var item = row.Decode();
                result.Add(item);
                foreach (var next in item.Targets) queue.Enqueue(next);
            }
        }
        return new { total = result.Count, items = result.Skip(r.Offset).Take(r.Limit),
            nextOffset = r.Offset + r.Limit < result.Count ? (int?)(r.Offset + r.Limit) : null };
    }

    private object BankEvent(Request r)
    {
        var data = SourceOfType(r, ".bnk");
        RequireSource(r, AssetData.Hash(data));
        var id = r.Audio!.Id!.Value;
        var actions = r.Options!.Value.Deserialize<uint[]>(Protocol.Json)!;
        var index = BankIndex(r.Path!, data);
        if (actions.Length > 127 || !ModernBank(index.BankGeneratorVersion)) throw new ArgumentException("Use a supported modern bank and up to 127 actions.");
        var e = index.HircEntries.Single(x => x.Header.Id == id && x.Header.HircType.ToString() == "Event");
        int start = checked((int)e.Offset);
        var before = Actions(data.AsSpan(start + 9, e.Length - 9));
        var hirc = AudioSections(data, false)["HIRC"];
        var delta = (actions.Length - before.Length) * 4;
        var output = new byte[checked(data.Length + delta)];
        data.AsSpan(0, start + 9).CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(hirc.Offset - 4), hirc.Length + delta);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(start + 1), 5 + actions.Length * 4);
        output[start+9] = (byte)actions.Length;
        for (int i = 0; i < actions.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(start+10+i*4), actions[i]);
        data.AsSpan(start+e.Length).CopyTo(output.AsSpan(start+e.Length+delta));
        var restored = BankIndex(r.TargetPath!, output);
        var check = restored.HircEntries.Single(x => x.Header.Id == id && x.Header.HircType.ToString() == "Event");
        if (index.HircEntries.Count != restored.HircEntries.Count ||
            !Actions(output.AsSpan((int)check.Offset+9, check.Length-9)).SequenceEqual(actions))
            throw new InvalidDataException("Modified event failed validation.");
        return NewAssetPlan(r, ".bnk", data, output, new { id, before, actions, index.BankGeneratorVersion });
    }
}
