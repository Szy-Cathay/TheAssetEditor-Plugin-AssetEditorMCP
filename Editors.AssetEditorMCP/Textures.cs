using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pfim;
using Shared.Core.Games;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed record Surface(int Width, int Height, string Format, int MipLevels, byte[] Bgra);

    private static void CheckDimensions(int width, int height)
    {
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height * 12 > GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)
            throw new InvalidDataException("Use a 2D image between 1 and 16384 pixels per side.");
    }

    private static Surface DecodePng(byte[] bytes)
    {
        if (bytes.Length < 33 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !bytes.AsSpan(8, 8).SequenceEqual("\0\0\0\rIHDR"u8))
            throw new InvalidDataException("Invalid PNG header.");
        var width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
        CheckDimensions(width, height);
        for (var i = 8; ; )
        {
            if (i > bytes.Length - 12)
                throw new InvalidDataException("Truncated PNG.");
            var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i));
            if (length < 0 || length > bytes.Length - i - 12)
                throw new InvalidDataException("Invalid PNG chunk length.");
            var tag = bytes.AsSpan(i + 4, 4);
            if (tag.SequenceEqual("acTL"u8))
                throw new InvalidDataException("Animated PNG is unsupported.");
            if (tag.SequenceEqual("IEND"u8))
                break;
            i += length + 12;
        }
        using var stream = new MemoryStream(bytes);
        var image = new PngBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var bitmap = image.Frames.Single();
        if (bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            throw new InvalidDataException("PNG dimensions do not match its header.");
        var pixels = new byte[width * height * 4];
        new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        return new(width, height, $"PNG {bitmap.Format}", 1, pixels);
    }

    private static Surface DecodeDds(byte[] bytes)
    {
        int Word(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        if (bytes.Length < 128 || !bytes.AsSpan(0, 4).SequenceEqual("DDS "u8) || Word(4) != 124 || Word(76) != 32)
            throw new InvalidDataException("Invalid DDS header.");
        int width = Word(16), height = Word(12);
        CheckDimensions(width, height);
        var mips = Word(28) == 0 ? 1 : Word(28);
        if (mips < 1 || mips > 1 + int.Log2(Math.Max(width, height)) || Word(24) is < 0 or > 1 || Word(112) != 0)
            throw new InvalidDataException("Expected one 2D DDS surface and a valid mip count.");
        var codec = Encoding.ASCII.GetString(bytes, 84, 4);
        var offset = 128;
        int block;
        if ((Word(80) & 4) == 0)
        {
            if (Word(80) != 65 || Word(88) != 32 || Word(92) != 0xff0000 || Word(96) != 0xff00 ||
                Word(100) != 0xff || Word(104) != unchecked((int)0xff000000) || Word(20) != width * 4)
                throw new InvalidDataException("Expected a tightly packed BGRA8 DDS.");
            block = 0;
            codec = "BGRA8";
        }
        else if (codec == "DX10")
        {
            if (bytes.Length < 148 || Word(132) != 3 || Word(136) != 0 || Word(140) != 1)
                throw new InvalidDataException("DDS arrays, cubes and volumes are unsupported.");
            offset = 148;
            var format = Word(128);
            block = format switch
            {
                71 or 72 or 80 => 8,
                74 or 75 or 77 or 78 or 83 or 98 or 99 => 16,
                _ => throw new InvalidDataException($"Unsupported DDS DXGI format {format}.")
            };
            codec = $"DXGI {format}";
        }
        else
            block = codec switch
            {
                "DXT1" or "ATI1" or "BC4U" => 8,
                "DXT3" or "DXT5" or "ATI2" or "BC5U" => 16,
                _ => throw new InvalidDataException("Unsupported DDS compression.")
            };
        for (int i = 0, w = width, h = height; i < mips; i++, w = Math.Max(1, w / 2), h = Math.Max(1, h / 2))
        {
            offset += block == 0 ? w * h * 4 : ((w + 3) / 4) * ((h + 3) / 4) * block;
            if (offset > bytes.Length)
                throw new InvalidDataException("Truncated DDS pixel data.");
        }
        if (block == 0)
            return new(width, height, codec, mips, bytes.AsSpan(128, width * height * 4).ToArray());
        // Decode only mip zero. Do not let padding or metadata of distant levels change the top image.
        var top = bytes.AsSpan(0, (codec.StartsWith("DXGI", StringComparison.Ordinal) ? 148 : 128)
            + ((width + 3) / 4) * ((height + 3) / 4) * block).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(top.AsSpan(28), 1);
        using var stream = new MemoryStream(top);
        using var image = Pfimage.FromStream(stream);
        var bpp = image.Format switch
        {
            ImageFormat.Rgba32 => 4,
            ImageFormat.Rgb24 => 3,
            ImageFormat.Rgb8 => 1,
            _ => throw new InvalidDataException($"Unsupported decoded DDS format {image.Format}.")
        };
        if (image.Width != width || image.Height != height || image.Stride < width * bpp ||
            (long)(height - 1) * image.Stride + width * bpp > image.Data.Length)
            throw new InvalidDataException("Invalid DDS output dimensions.");
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                int input = y * image.Stride + x * bpp, output = (y * width + x) * 4;
                for (var c = 0; c < 3; c++)
                    pixels[output + c] = image.Data[input + (bpp == 1 ? 0 : c)];
                pixels[output + 3] = bpp == 4 ? image.Data[input + 3] : (byte)255;
            }
        return new(width, height, codec, mips, pixels);
    }

    private static byte[] ToDds(Surface image)
    {
        if (image.Bgra.LongLength + 128 > AssetData.MaxSize)
            throw new InvalidDataException("Uncompressed DDS would exceed the AE byte array limit.");
        var data = new byte[128 + image.Bgra.Length];
        void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
        "DDS "u8.CopyTo(data);
        Put(4, 124);
        Put(8, 0x100f); // CAPS, HEIGHT, WIDTH, PITCH, PIXELFORMAT
        Put(12, image.Height);
        Put(16, image.Width);
        Put(20, image.Width * 4);
        Put(28, 1);
        Put(76, 32);
        Put(80, 65); // RGB with alpha
        Put(88, 32);
        Put(92, 0xff0000);
        Put(96, 0xff00);
        Put(100, 0xff);
        Put(104, unchecked((int)0xff000000));
        Put(108, 0x1000); // DDSCAPS_TEXTURE
        image.Bgra.CopyTo(data, 128);
        return data;
    }

    private static byte[] ToPng(Surface image)
    {
        var source = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Bgra, image.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        if (stream.Length > AssetData.MaxSize)
            throw new InvalidDataException("Converted PNG would exceed the AE byte array limit.");
        return stream.ToArray();
    }

    private (Surface Image, string Hash) ReadTexture(Request r)
    {
        var path = Paths.Asset(r.Path);
        var bytes = AssetData.Read(FileInPack(r));
        var image = Path.GetExtension(path) switch
        {
            ".png" => DecodePng(bytes),
            ".dds" => DecodeDds(bytes),
            _ => throw new ArgumentException("Use a .dds or .png pack asset.")
        };
        return (image, AssetData.Hash(bytes));
    }

    private Reply PreviewTexture(Request r)
    {
        var options = r.Texture ?? throw new ArgumentException("Missing texture options.");
        if (options.Size is < 32 or > 768)
            throw new ArgumentException("Choose a maximum edge from 32 to 768.");
        var channel = options.Channel switch
        {
            "rgba" => -2, "rgb" => -1, "blue" => 0, "green" => 1, "red" => 2, "alpha" => 3,
            _ => throw new ArgumentException("Use rgba, rgb, red, green, blue or alpha.")
        };
        var (image, sourceSha256) = ReadTexture(r);
        var scale = Math.Min(1d, (double)options.Size / Math.Max(image.Width, image.Height));
        int width = Math.Max(1, (int)Math.Round(image.Width * scale)), height = Math.Max(1, (int)Math.Round(image.Height * scale));
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                int sx = (2 * x + 1) * image.Width / (2 * width), sy = (2 * y + 1) * image.Height / (2 * height);
                int input = (sy * image.Width + sx) * 4, output = (y * width + x) * 4;
                for (var c = 0; c < 3; c++)
                    pixels[output + c] = image.Bgra[input + (channel < 0 ? c : channel)];
                pixels[output + 3] = channel == -2 ? image.Bgra[input + 3] : (byte)255;
            }
        var png = ToPng(new(width, height, "PNG", 1, pixels));
        if (png.Length > 1_500_000)
            throw new InvalidDataException("Preview too large. Reduce size.");
        return new(JsonSerializer.SerializeToElement(new
        {
            r.PackId, r.Path, sourceSha256, sourceWidth = image.Width, sourceHeight = image.Height, image.Format,
            image.MipLevels, options.Channel, width, height, mimeType = "image/png", bytes = png.Length, sha256 = AssetData.Hash(png)
        }, Protocol.Json), Png: png);
    }

    private object ConvertTexture(Request r)
    {
        var target = Editable(r.TargetPackId);
        var path = Paths.Asset(r.Path);
        var targetPath = Paths.Asset(r.TargetPath);
        var dds = Path.GetExtension(path) == ".png";
        if (Path.GetExtension(targetPath) != (dds ? ".dds" : ".png") || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(targetPath)))
            throw new ArgumentException("Use a new .dds for a PNG source, or a new .png for a DDS source.");
        var folder = target.ContainerType == PackFileContainerType.SystemFolder;
        if (!r.StageOnly) CheckNewAsset(target, targetPath);
        var (image, sourceSha256) = ReadTexture(r);
        var output = dds ? ToDds(image) : ToPng(image);
        if (r.StageOnly)
            return new StagedAsset(sourceSha256, output, new { image.Width, image.Height, mipLevels = 1 });
        var plan = new
        {
            r.PackId, path, sourceSha256, sourceFormat = image.Format, sourceMipLevels = image.MipLevels,
            r.TargetPackId, targetPath, image.Width, image.Height, outputFormat = dds ? "BGRA8" : "PNG RGBA8",
            mipLevels = 1, bytes = output.Length, sha256 = AssetData.Hash(output), writesImmediately = folder
        };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(plan, Protocol.Json));
        if (r.Confirm && !string.Equals(r.ExpectedSha256, planSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale expectedSha256. Review the texture conversion plan again.");
        var written = r.Confirm ? Write(new("textureConvert", r.TargetPackId, targetPath), output) : null;
        return new { plan, planSha256, applied = r.Confirm, written };
    }

    private object TextureBc(Request r)
    {
        var bytes = SourceOfType(r, ".png");
        RequireSource(r, AssetData.Hash(bytes));
        var source = DecodePng(bytes);
        var game = Editable(r.TargetPackId).PackFileSettings.Game;
        var converter = BuiltinAssembly("texture-import-export")?.GetType(
            "Editors.TextureImportExport.Importing.Importers.PngToDds.PngToDdsImporter")
            ?? throw new InvalidOperationException("Enable AE Texture Import and Export.");
        if (!Enum.TryParse<Shared.GameFormats.RigidModel.Types.TextureType>(r.Query, true, out var kind) ||
            !Enum.IsDefined(kind)) throw new ArgumentException("Unknown texture type.");
        var method = converter.GetMethod("Import", [typeof(Stream), kind.GetType(), typeof(Game), typeof(string), typeof(bool), typeof(float)])!;
        using var input = new MemoryStream(bytes, false);
        var file = (Shared.Core.PackFiles.Models.PackFile)method.Invoke(null,
            [input, kind, game, Path.GetFileName(Paths.Asset(r.TargetPath)), r.Rebuild, .5f])!;
        var output = AssetData.Read(file);
        var result = DecodeDds(output);
        if (result.Width != source.Width || result.Height != source.Height ||
            result.MipLevels != 1 + int.Log2(Math.Max(source.Width, source.Height)))
            throw new InvalidDataException("DDS mip chain or dimensions did not survive encoding.");
        return NewAssetPlan(r, ".dds", bytes, output, new { textureType = kind.ToString(), result.Width,
            result.Height, result.Format, result.MipLevels, convertSpecialTexture = r.Rebuild });
    }
}
