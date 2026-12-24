using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string TextureTool = "ae_texture_preview";
    private const string ConvertTool = "ae_texture_convert";

    private void CheckGameTexture(Func<string, object, JsonElement> call, string packId, string path, string targetPackId)
    {
        const string targetPath = "textures/isolated-body.png";
        var source = call(TextureTool, new { packId, path, size = 384 });
        var plan = call(ConvertTool, new { packId, path, targetPackId, targetPath });
        Assert.That(plan.GetProperty("plan").GetProperty("sourceSha256").GetString(), Is.EqualTo(source.GetProperty("sourceSha256").GetString()));
        var saved = call(ConvertTool, new { packId, path, targetPackId, targetPath, confirm = true, expectedSha256 = PlanHash(plan) });
        Assert.That(saved.GetProperty("written").GetProperty("savedToFolder").GetBoolean(), Is.True);
        var result = call(TextureTool, new { packId = targetPackId, path = targetPath, size = 384 });
        Assert.That(result.GetProperty("sourceSha256").GetString(), Is.EqualTo(plan.GetProperty("plan").GetProperty("sha256").GetString()));
        Assert.That(Pixels(result), Is.EqualTo(Pixels(source)));
        Assert.That(call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString(), Is.EqualTo(source.GetProperty("sourceSha256").GetString()));
        TestContext.Out.WriteLine($"Texture roundtrip: {source.GetProperty("format")} {source.GetProperty("sourceWidth")}x{source.GetProperty("sourceHeight")}, {source.GetProperty("mipLevels")} mips, {source.GetProperty("sha256")}");
    }

    private void ImportFixture(string packId, string path, byte[] bytes)
    {
        var fileName = $"{Guid.NewGuid():N}{Path.GetExtension(path)}";
        File.WriteAllBytes(Path.Combine(exchange, fileName), bytes);
        client.Call("ae_import_asset", new { packId, path, fileName });
    }

    [Test]
    public void PngChannelsCompressionFreeDdsAndRoundTripUseOnlyNewTargets()
    {
        var packId = NewPack();
        const string path = "colours.png", dds = "colours-out.dds", output = "colours-out.png";
        var pixels = Enumerable.Range(0, 64 * 32 * 4).Select(i => (byte)(i * 19)).ToArray();
        pixels[3] = 0;
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 32, 96, 96, PixelFormats.Bgra32, null, pixels, 256)));
        encoder.Save(stream);
        ImportFixture(packId, path, stream.ToArray());
        JsonElement Preview(string input, string channel = "rgba") => client.Call(TextureTool, new { packId, path = input, channel });
        var initial = Preview(path);
        var hash = client.Call("ae_asset_info", new { packId, path }).GetProperty("sha256");
        foreach (var textureType in new[] { "BaseColour", "Normal" })
        {
            var targetPath = "mcp-" + textureType.ToLowerInvariant() + ".dds";
            CommitNew("ae_texture_compress", new { packId, path, sourceSha256 = hash, targetPackId = packId, targetPath,
                textureType, convertSpecialTexture = true });
            Assert.That(Preview(targetPath).GetProperty("mipLevels").GetInt32(), Is.EqualTo(7));
        }
        Assert.That(Pixels(initial), Is.EqualTo(pixels));
        var scaled = client.Call(TextureTool, new { packId, path, size = 32 });
        Assert.That(scaled.GetProperty("width").GetInt32(), Is.EqualTo(32));
        Assert.That(scaled.GetProperty("height").GetInt32(), Is.EqualTo(16));
        foreach (var (name, offset) in new[] { ("red", 2), ("green", 1), ("blue", 0), ("alpha", 3), ("rgb", -1) })
        {
            var image = Pixels(Preview(path, name));
            var expected = pixels.ToArray();
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (offset >= 0)
                    expected[i] = expected[i + 1] = expected[i + 2] = pixels[i + offset];
                expected[i + 3] = 255;
            }
            Assert.That(image, Is.EqualTo(expected), name);
        }
        client.Reject(TextureTool, new { packId, path, size = 769 });
        client.Reject(TextureTool, new { packId, path, channel = "unknown" });
        client.Reject(ConvertTool, new { packId, path, targetPackId = packId, targetPath = "../bad.dds" });
        client.Reject(ConvertTool, new { packId, path, targetPackId = packId, targetPath = output });
        void Convert(string input, string targetPath)
        {
            var plan = client.Call(ConvertTool, new { packId, path = input, targetPackId = packId, targetPath });
            Assert.That(plan.GetProperty("applied").GetBoolean(), Is.False);
            var expectedSha256 = PlanHash(plan);
            client.Reject(ConvertTool, new { packId, path = input, targetPackId = packId, targetPath = "other-" + targetPath, confirm = true, expectedSha256 });
            client.Reject(ConvertTool, new { packId, path = input, targetPackId = packId, targetPath, confirm = true });
            client.Reject("ae_asset_info", new { packId, path = targetPath });
            var request = new { packId, path = input, targetPackId = packId, targetPath, confirm = true, expectedSha256 };
            var result = client.Call(ConvertTool, request);
            Assert.That(result.GetProperty("written").GetProperty("needsPackSave").GetBoolean(), Is.True);
            client.Reject(ConvertTool, request);
            Assert.That(Pixels(Preview(targetPath)), Is.EqualTo(pixels));
        }
        Convert(path, dds);
        Convert(dds, output);
        var copy = $"verify-{Guid.NewGuid():N}.dds";
        client.Call("ae_export_asset", new { packId, path = dds, fileName = copy });
        using var external = Pfim.Pfimage.FromFile(Path.Combine(exchange, copy));
        Assert.That(external.Data.Take(pixels.Length).ToArray(), Is.EqualTo(pixels));
        Assert.That(Preview(path).GetProperty("sourceSha256").GetString(), Is.EqualTo(initial.GetProperty("sourceSha256").GetString()));
    }

    private static byte[] RedDxt1()
    {
        var bytes = new byte[136];
        void Put(int i, int word) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i), word);
        "DDS "u8.CopyTo(bytes);
        Put(4, 124); Put(8, 0x81007); Put(12, 4); Put(16, 4); Put(20, 8); Put(28, 1);
        Put(76, 32); Put(80, 4); "DXT1"u8.CopyTo(bytes.AsSpan(84)); Put(108, 0x1000);
        bytes[129] = 0xf8;
        return bytes;
    }

    [Test]
    public void DdsBlocksDecodeAndInvalidSurfacesAreRejected()
    {
        var packId = NewPack();
        var bytes = RedDxt1();
        void Put(int i, int word) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i), word);
        ImportFixture(packId, "red.dds", bytes);
        var red = client.Call(TextureTool, new { packId, path = "red.dds" });
        Assert.That(Pixels(red), Is.EqualTo(Enumerable.Repeat(new byte[] { 0, 0, 255, 255 }, 16).SelectMany(p => p).ToArray()));
        void Invalid(string path, byte[] data)
        {
            ImportFixture(packId, path, data);
            client.Reject(TextureTool, new { packId, path });
        }
        Invalid("bad.png", bytes);
        Invalid("short.dds", bytes[..134]);
        Put(112, 0x200); Invalid("cube.dds", bytes);
        Put(112, 0); Put(28, 40); Invalid("mips.dds", bytes);
        Put(28, 1); Put(16, 65536); Invalid("huge.dds", bytes);
    }
}
