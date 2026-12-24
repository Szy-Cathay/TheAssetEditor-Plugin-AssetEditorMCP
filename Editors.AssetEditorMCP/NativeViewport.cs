using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameWorld.Core.Components.Rendering;
using Microsoft.Xna.Framework.Graphics;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static string DigestPlan(object plan) => AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(plan, Protocol.Json));

    private static void ConfirmPlan(Request r, string hash)
    {
        if (!r.Confirm || !string.Equals(r.ExpectedSha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale approval. Review the new planSha256 before confirmation.");
    }

    private Reply Viewport(Request r)
    {
        var tab = Tab(r.TabId);
        if (editors.GetAllEditors().IndexOf(tab) != editors.GetCurrentEditor() || r.Limit is < 128 or > 768)
            throw new ArgumentException("Select the viewport tab first and use a size of 128-768.");
        var engine = scopes.GetRequiredService<RenderEngineComponent>(tab);
        var frame = engine.LastFrame;
        if (frame == null || frame.IsDisposed || frame.Width < 2 || frame.Height < 2)
            throw new InvalidOperationException("No rendered frame yet. Wait for the 3D view to draw.");
        // Only read the selected scope's render target, including its real VFX/terrain passes.
        var pixels = new byte[checked(frame.Width * frame.Height * 4)];
        frame.GetData(pixels);
        if (frame.Format is not (SurfaceFormat.Color or SurfaceFormat.Bgra32))
            throw new InvalidDataException($"Unsupported native format {frame.Format}.");
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (frame.Format == SurfaceFormat.Color) (pixels[i], pixels[i+2]) = (pixels[i+2], pixels[i]);
            pixels[i+3] = 255;
        }
        var source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, pixels, frame.Width*4);
        var edge = Math.Max(frame.Width, frame.Height);
        var scale = Math.Min(1, r.Limit / (double)edge);
        using var stream = new MemoryStream();
        BitmapSource output;
        do
        {
            output = scale == 1 ? source : new TransformedBitmap(source, new ScaleTransform(scale, scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(output));
            stream.SetLength(0);
            encoder.Save(stream);
            scale *= 0.8;
        } while (stream.Length > 1350000);
        var png = stream.ToArray();
        return new Reply(JsonSerializer.SerializeToElement(new { r.TabId, nativeWidth = frame.Width, nativeHeight = frame.Height,
            width = output.PixelWidth, height = output.PixelHeight, format = frame.Format.ToString(), bytes = png.Length,
            editor = Registration(tab)?.Id.Value, sha256 = AssetData.Hash(png) }, Protocol.Json), Png: png);
    }
}
