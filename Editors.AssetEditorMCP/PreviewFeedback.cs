using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Rendering;
using GameWorld.Core.Rendering;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // All calls run on the AE dispatcher. Keep only bounded, short-lived frames, with no filesystem access.
    private sealed record PreviewFrame(Guid Id, Guid Session, string Tab, long Created, int Size, bool MultiView,
        float Yaw, float Pitch, Vector3 Center, float Distance, byte[] Pixels);
    private readonly Queue<PreviewFrame> recentFrames = new();

    private PreviewFrame? Baseline(Request request, PreviewOptions p)
    {
        while (recentFrames.TryPeek(out var first) && Environment.TickCount64 - first.Created >= 300_000)
            recentFrames.Dequeue();
        if (p.CompareTo == null)
            return null;
        var frame = recentFrames.SingleOrDefault(f => f.Id == p.CompareTo && f.Session == request.SessionId && f.Tab == request.TabId)
            ?? throw new ArgumentException("Unknown or expired compareTo. Get a fresh previewId in this session and tab.");
        if (p.Size != frame.Size || p.MultiView != frame.MultiView || p.Yaw != frame.Yaw || p.Pitch != frame.Pitch ||
            p.Distance != null && p.Distance != frame.Distance || Vector(p.Center, frame.Center, "center") != frame.Center)
            throw new ArgumentException("Reuse the same size, multiView, yaw and pitch for comparison. Omit center and distance to reuse the original camera.");
        return frame;
    }

    private Guid? RememberFrame(Request request, PreviewOptions p, Vector3 center, float distance, byte[] pixels)
    {
        if (request.SessionId is not Guid session || session == Guid.Empty || request.TabId == null)
            return null;
        var id = Guid.NewGuid();
        while (recentFrames.Count >= 6)
            recentFrames.Dequeue();
        recentFrames.Enqueue(new(id, session, request.TabId, Environment.TickCount64, p.Size, p.MultiView,
            p.Yaw, p.Pitch, center, distance, pixels));
        return id;
    }

    private static byte[] EncodeSheet(int size, byte[] pixels)
    {
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        if (stream.Length > 1_500_000)
            throw new InvalidOperationException("PNG too large for the local transport. Reduce size.");
        return stream.ToArray();
    }

    private static void CopyTile(byte[] png, byte[] pixels, int size, int x, int y, int tile)
    {
        using var stream = new MemoryStream(png);
        var image = new PngBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var frame = new FormatConvertedBitmap(image.Frames[0], PixelFormats.Bgra32, null, 0);
        if (frame.PixelWidth != tile || frame.PixelHeight != tile)
            throw new InvalidDataException("Unexpected preview dimensions.");
        frame.CopyPixels(System.Windows.Int32Rect.Empty, pixels, size * 4, (y * size + x) * 4);
    }

    // Coordinates are relative to this tile. A change must exceed 8 in at least one RGB channel.
    private static object? CompareTile(PreviewFrame? baseline, byte[] pixels, int x, int y, int tile)
    {
        if (baseline == null)
            return null;
        int changed = 0, left = tile, top = tile, right = -1, bottom = -1;
        for (var row = 0; row < tile; row++)
        {
            var offset = ((row + y) * baseline.Size + x) * 4;
            for (var column = 0; column < tile; column++, offset += 4)
            {
                if (Math.Abs(baseline.Pixels[offset] - pixels[offset]) <= 8 &&
                    Math.Abs(baseline.Pixels[offset + 1] - pixels[offset + 1]) <= 8 &&
                    Math.Abs(baseline.Pixels[offset + 2] - pixels[offset + 2]) <= 8)
                    continue;
                changed++;
                left = Math.Min(left, column);
                right = Math.Max(right, column);
                top = Math.Min(top, row);
                bottom = Math.Max(bottom, row);
            }
        }
        return new { changedPixels = changed, fraction = (double)changed / (tile * tile),
            bounds = changed == 0 ? null : new { x = left, y = top, width = right - left + 1, height = bottom - top + 1 } };
    }

    // Projection checks include occluded vertices. They flag framing problems, not pixel visibility.
    private static object Framing(ArcBallCamera camera, Rmv2MeshNode[] meshes)
    {
        var viewProjection = camera.ViewMatrix * camera.ProjectionMatrix;
        long outside = 0, total = 0;
        foreach (var mesh in meshes)
        {
            var pose = new RenderedMeshPose(mesh);
            var count = mesh.Geometry.VertexCount();
            total += count;
            for (var index = 0; index < count; index++)
            {
                var clip = Vector4.Transform(new Vector4(pose.GetProjectedWorldVertex(index), 1), viewProjection);
                if (!(clip.W > 0 && MathF.Abs(clip.X) <= clip.W && MathF.Abs(clip.Y) <= clip.W && clip.Z >= 0 && clip.Z <= clip.W))
                    outside++;
            }
        }
        return new { vertices = total, outsideFrame = outside, fullyFramed = outside == 0 };
    }
}
