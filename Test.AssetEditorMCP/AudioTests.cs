using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Shared.GameFormats.Audio.Containers.Wav;
using Shared.GameFormats.Audio.Formats.Pcm;
using Shared.GameFormats.Wwise.Wem.V132;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string AudioRead = "ae_audio_inspect", ConvertClip = "ae_audio_convert",
        BankRead = "ae_soundbank_inspect", ExtractMedia = "ae_soundbank_extract";

    private static byte[] Tone(ushort channels = 1)
    {
        var pcm = new PcmAudio { SampleRate = 48000, Channels = channels, BitsPerSample = 16, Data = new byte[24000 * channels * 2] };
        var samples = MemoryMarshal.Cast<byte, short>(pcm.Data.AsSpan());
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)Math.Round(12000 * Math.Sin(Math.Tau * (i % channels == 0 ? 440 : 880) * (i / channels) / pcm.SampleRate));
        return new WavFile { Audio = pcm }.WriteData();
    }

    private static byte[] TestBank(byte[] encoded)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Section(string name, int size)
        {
            writer.Write(Encoding.ASCII.GetBytes(name));
            writer.Write(size);
        }
        Section("BKHD", 20);
        foreach (var field in new uint[] { 132, 195, 0, 0, 7 }) writer.Write(field);
        Section("HIRC", 14);
        writer.Write(1);
        writer.Write((byte)4);
        writer.Write(5);
        writer.Write(601u);
        writer.Write((byte)0);
        Section("DIDX", 12);
        writer.Write(4000000001u);
        writer.Write(0);
        writer.Write(encoded.Length);
        Section("DATA", encoded.Length);
        writer.Write(encoded);
        return stream.ToArray();
    }

    [TestCase(1)]
    [TestCase(2)]
    public void AudioTrimGainAndCodecRoundTrip(int channels)
    {
        var packId = NewPack();
        string path = $"audio/input{channels}.wav", targetPath = $"audio/short{channels}.wem";
        var wave = Tone((ushort)channels);
        ImportFixture(packId, path, wave);
        var info = client.Call(AudioRead, new { packId, path });
        var sourceSha256 = info.GetProperty("sourceSha256").GetString();
        var clip = info.GetProperty("audio");
        Assert.That(clip.GetProperty("frames").GetInt32(), Is.EqualTo(24000));
        Assert.That(clip.GetProperty("rms").GetDouble(), Is.EqualTo(.259).Within(.002));
        Assert.That(clip.GetProperty("peaks").GetArrayLength(), Is.EqualTo(32));
        client.Reject(ConvertClip, new { packId, path, sourceSha256, gainDb = 12, targetPackId = packId, targetPath });
        client.Reject(ConvertClip, new { packId, path, sourceSha256, endFrame = 24001, targetPackId = packId, targetPath });
        client.Reject(ConvertClip, new { packId, path, sourceSha256 = "stale", targetPackId = packId, targetPath });
        client.Reject(ConvertClip, new { packId, path, sourceSha256, targetPackId = packId, targetPath = "bad.ogg" });
        CommitNew(ConvertClip, new { packId, path, sourceSha256, startFrame = 2400, endFrame = 21600, gainDb = -6, targetPackId = packId, targetPath });
        var wem = client.Call(AudioRead, new { packId, path = targetPath });
        Assert.That(wem.GetProperty("audio").GetProperty("channels").GetInt32(), Is.EqualTo(channels));
        var result = $"audio/rebuilt{channels}.wav";
        CommitNew(ConvertClip, new { packId, path = targetPath, sourceSha256 = wem.GetProperty("sourceSha256"), targetPackId = packId, targetPath = result });
        var fileName = $"roundtrip{channels}.wav";
        client.Call("ae_export_asset", new { packId, path = result, fileName });
        var pcm = WavFile.CreateFromBytes(File.ReadAllBytes(Path.Combine(exchange, fileName))).Audio;
        Assert.That(pcm.SampleCount, Is.EqualTo(19200).Within(1024));
        var output = MemoryMarshal.Cast<byte, short>(pcm.Data.AsSpan());
        for (var ch = 0; ch < channels; ch++)
        {
            double energy = 0;
            int cycles = 0;
            for (int i = 1200; i < 18000; i++)
            {
                var sample = output[i * channels + ch];
                if (sample > 0 && output[(i - 1) * channels + ch] <= 0) cycles++;
                energy += (double)sample * sample;
            }
            var rms = Math.Sqrt(energy / 16800) / 32768;
            TestContext.Out.WriteLine($"Audio {channels}ch channel {ch} decoded frames {pcm.SampleCount}, rms {rms:F4}, cycles {cycles}.");
            Assert.That(rms, Is.EqualTo(.13).Within(.02));
            Assert.That(cycles, Is.EqualTo(ch == 0 ? 154 : 308).Within(2));
        }
        Assert.That(client.Call(AudioRead, new { packId, path }).GetProperty("sourceSha256").GetString(), Is.EqualTo(sourceSha256));
    }

    [Test]
    public void BankMediaIndexExtractionAndMalformedAudio()
    {
        var packId = NewPack();
        const string path = "audio/sdk.bnk", targetPath = "audio/body.wem";
        var encoded = WemFile.CreateFromWavBytes(Tone()).WriteData();
        var bank = TestBank(encoded);
        ImportFixture(packId, path, bank);
        var scene = client.Call(BankRead, new { packId, path, limit = 1 });
        Assert.That(scene.GetProperty("total").GetInt32(), Is.EqualTo(2));
        Assert.That(scene.GetProperty("items")[0].GetProperty("type").GetString(), Is.EqualTo("Event"));
        var sourceSha256 = scene.GetProperty("sourceSha256").GetString();
        const uint id = 4000000001u;
        var row = client.Call(BankRead, new { packId, path, id }).GetProperty("items")[0];
        const string copy = "audio/changed.bnk";
        CommitNew("ae_soundbank_event", new { packId, path, sourceSha256, id = 601, targetPackId = packId,
            targetPath = copy, actionIds = new[] { 123u } });
        var traced = client.Call("ae_soundbank_trace", new { banks = new[] { new { packId, path = copy } }, id = 601 });
        Assert.That(traced.GetProperty("items")[1].GetProperty("id").GetUInt32(), Is.EqualTo(123));
        var bankBytes = TestBank(encoded);
        BitConverter.GetBytes(135u).CopyTo(bankBytes,8);
        const string typed = "audio/typed.bnk";
        ImportFixture(packId,typed,bankBytes);
        var typedHash=client.Call(BankRead,new {packId,path=typed}).GetProperty("sourceSha256");
        CommitNew("ae_soundbank_event",new { packId,path=typed,sourceSha256=typedHash,id=601,targetPackId=packId,
            targetPath="audio/typed2.bnk",actionIds=new[]{123u} });
        var obj=client.Call("ae_soundbank_object",new {packId,path="audio/typed2.bnk",id=601,pointer="/Actions/0/ActionId"});
        Assert.That(obj.GetProperty("value").GetUInt32(), Is.EqualTo(123));
        CommitNew("ae_soundbank_object",new {packId,path="audio/typed2.bnk",id=601,pointer="/Actions/0/ActionId",value=321,
            sourceSha256=obj.GetProperty("sourceSha256"),targetPackId=packId,targetPath="audio/typed3.bnk"});
        var changed=client.Call("ae_soundbank_object",new {packId,path="audio/typed3.bnk",id=601,pointer="/Actions/0/ActionId"});
        Assert.That(changed.GetProperty("value").GetUInt32(), Is.EqualTo(321));
        var raw = TestBank([0,1,2,3]);
        ImportFixture(packId, "partial.bnk", raw);
        var rawInfo = client.Call(BankRead, new { packId, path = "partial.bnk" });
        CommitNew("ae_soundbank_extract_raw", new { packId, path = "partial.bnk", sourceSha256 = rawInfo.GetProperty("sourceSha256"),
            id, targetPackId = packId, targetPath = "partial.wem" });
        Assert.That(row.GetProperty("bytes").GetInt32(), Is.EqualTo(encoded.Length));
        client.Reject(ExtractMedia, new { packId, path, sourceSha256, id = 601, targetPackId = packId, targetPath });
        CommitNew(ExtractMedia, new { packId, path, sourceSha256, id, targetPackId = packId, targetPath });
        const string fileName = "extracted.wem";
        client.Call("ae_export_asset", new { packId, path = targetPath, fileName });
        Assert.That(File.ReadAllBytes(Path.Combine(exchange, fileName)), Is.EqualTo(encoded));
        var silent = client.Call("ae_audio_play", new { packId, path = targetPath, action = "play" });
        Assert.That(silent.GetProperty("started").GetBoolean(), Is.False);
        var bad = new Dictionary<string, byte[]> { ["cut.bnk"] = bank[..^1], ["cut.wav"] = Tone()[..^1], ["cut.wem"] = encoded[..^1] };
        var corrupt = (byte[])bank.Clone();
        BitConverter.GetBytes(int.MaxValue).CopyTo(corrupt, 62);
        bad.Add("invalid-offset.bnk", corrupt);
        foreach (var (name, data) in bad)
        {
            ImportFixture(packId, name, data);
            client.Reject(name.EndsWith(".bnk") ? BankRead : AudioRead, new { packId, path = name });
        }
    }

    private static void CheckGameAudio(Func<string, object, JsonElement> call, string packId, string targetPackId)
    {
        const string bank = "audio/wwise/battle_vo_orders_3319462340__core.bnk";
        var index = call(BankRead, new { packId, path = bank, limit = 3 });
        TestContext.Out.WriteLine($"Bank {bank} v{index.GetProperty("version")}, {index.GetProperty("objectCount")} objects, {index.GetProperty("mediaCount")} media.");
        Assert.That(index.GetProperty("objectCount").GetInt32(), Is.Positive);
        const string path = "audio/wwise/10009704.wem", targetPath = "audio/mcp.wav";
        var media = call(AudioRead, new { packId, path });
        var sourceSha256 = media.GetProperty("sourceSha256");
        var plan = call(ConvertClip, new { packId, path, sourceSha256, gainDb = -3, targetPackId, targetPath });
        var saved = call(ConvertClip, new { packId, path, sourceSha256, gainDb = -3, targetPackId, targetPath, confirm = true, expectedSha256 = PlanHash(plan) });
        var copy = call(AudioRead, new { packId = targetPackId, path = targetPath });
        Assert.That(copy.GetProperty("sourceSha256").GetString(), Is.EqualTo(saved.GetProperty("written").GetProperty("sha256").GetString()));
        var input = media.GetProperty("audio");
        var output = copy.GetProperty("audio");
        Assert.That(output.GetProperty("frames").GetInt32(), Is.EqualTo(input.GetProperty("frames").GetInt32()));
        var ratio = output.GetProperty("rms").GetDouble() / input.GetProperty("rms").GetDouble();
        Assert.That(ratio, Is.EqualTo(Math.Pow(10, -.15)).Within(.002));
        TestContext.Out.WriteLine($"WEM {path} converted to WAV, {input.GetProperty("frames")} frames at {input.GetProperty("sampleRate")} Hz, RMS ratio {ratio:F5}.");
    }
}
