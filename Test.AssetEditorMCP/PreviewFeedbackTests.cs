using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private static void CheckViews(JsonElement frame, int size, float yaw, float pitch)
    {
        Assert.That(frame.GetProperty("width").GetInt32(), Is.EqualTo(size));
        Assert.That(frame.GetProperty("height").GetInt32(), Is.EqualTo(size));
        Assert.That(frame.GetProperty("multiView").GetBoolean(), Is.True);
        var views = frame.GetProperty("views");
        Assert.That(views.GetArrayLength(), Is.EqualTo(4));
        for (var i = 0; i < 4; i++)
        {
            var v = views[i];
            Assert.That(v.GetProperty("x").GetInt32(), Is.EqualTo(i % 2 * (size / 2)));
            Assert.That(v.GetProperty("y").GetInt32(), Is.EqualTo(i / 2 * (size / 2)));
            Assert.That(v.GetProperty("size").GetInt32(), Is.EqualTo(size / 2));
            Assert.That(v.GetProperty("yaw").GetSingle(), Is.EqualTo(yaw + i * 90));
            Assert.That(v.GetProperty("pitch").GetSingle(), Is.EqualTo(pitch));
            Assert.That(v.GetProperty("framing").GetProperty("vertices").GetInt32(), Is.Positive);
            Assert.That(v.GetProperty("framing").GetProperty("outsideFrame").GetInt32(), Is.Zero, $"Yaw {yaw + i * 90}");
            Assert.That(v.TryGetProperty("difference", out _), Is.False);
        }
    }

    private static bool PixelChanged(byte[] a, int i, byte[] b, int j)
        => Math.Abs(a[i] - b[j]) > 8 || Math.Abs(a[i + 1] - b[j + 1]) > 8 || Math.Abs(a[i + 2] - b[j + 2]) > 8;

    private void CheckDifference(JsonElement before, JsonElement after, int minimum)
    {
        foreach (var field in new[] { "center", "distance", "yaw", "pitch", "width", "height" })
            Assert.That(after.GetProperty(field).GetRawText(), Is.EqualTo(before.GetProperty(field).GetRawText()));
        Assert.That(after.GetProperty("compareTo").GetGuid(), Is.EqualTo(before.GetProperty("previewId").GetGuid()));
        var a = Pixels(before);
        var b = Pixels(after);
        var size = before.GetProperty("width").GetInt32();
        var counts = new List<int>();
        foreach (var view in after.GetProperty("views").EnumerateArray())
        {
            var tile = view.GetProperty("size").GetInt32();
            var x = view.GetProperty("x").GetInt32();
            var y = view.GetProperty("y").GetInt32();
            var diff = view.GetProperty("difference");
            var points = new List<(int X, int Y)>();
            for (var dy = 0; dy < tile; dy++)
                for (var dx = 0; dx < tile; dx++)
                {
                    var i = 4 * ((dy + y) * size + dx + x);
                    if (PixelChanged(a, i, b, i))
                        points.Add((dx, dy));
                }
            counts.Add(points.Count);
            Assert.That(diff.GetProperty("changedPixels").GetInt32(), Is.EqualTo(points.Count));
            Assert.That(diff.GetProperty("fraction").GetDouble(), Is.EqualTo((double)points.Count / (tile * tile)).Within(1e-9));
            if (points.Count == 0)
                Assert.That(diff.TryGetProperty("bounds", out _), Is.False);
            else
            {
                var rect = diff.GetProperty("bounds");
                var left = points.Min(p => p.X);
                var top = points.Min(p => p.Y);
                Assert.That(rect.GetProperty("x").GetInt32(), Is.EqualTo(left));
                Assert.That(rect.GetProperty("y").GetInt32(), Is.EqualTo(top));
                Assert.That(rect.GetProperty("width").GetInt32(), Is.EqualTo(points.Max(p => p.X) - left + 1));
                Assert.That(rect.GetProperty("height").GetInt32(), Is.EqualTo(points.Max(p => p.Y) - top + 1));
            }
        }
        TestContext.Out.WriteLine($"Verified per-view pixel changes: {string.Join(", ", counts)}");
        Assert.That(counts.Sum(), Is.GreaterThanOrEqualTo(minimum));
    }

    [Test]
    public void MultiViewMatchesSingleRendersAndComparesOnlyTheSameSessionAndCamera()
    {
        var (_, _, tabId, nodeId) = GeometryFixture();
        const string preview = "ae_kitbash_preview";
        const int size = 512;
        const int yaw = -20;
        const int pitch = 10;
        try
        {
            var start = client.Call("ae_kitbash_scene", new { tabId });
            var sheet = client.Call(preview, new { tabId, multiView = true, size, yaw, pitch, lod = 0 });
            CheckViews(sheet, size, yaw, pitch);
            var compareTo = sheet.GetProperty("previewId").GetGuid();
            var args = new { tabId, multiView = true, size, yaw, pitch, lod = 0, compareTo };
            client.Reject(preview, new { tabId, multiView = true, size = 255 });
            client.Reject(preview, new { tabId, multiView = true, size = 511 });
            client.Reject(preview, new { tabId, size, yaw, pitch, compareTo });
            client.Reject(preview, new { tabId, size, yaw, pitch = pitch + 1, multiView = true, compareTo });
            client.Reject(preview, new { tabId, size, yaw, pitch, multiView = true, compareTo, distance = 10 });
            client.Reject(preview, new { tabId, size, yaw, pitch, multiView = true, compareTo, center = new[] { 0, 2, 0 } });
            using (var other = new StdioClient(Plugin))
                Assert.That(other.Reject(preview, args), Does.Contain("expired"));
            var (_, _, another, _) = GeometryFixture();
            try
            {
                Assert.That(client.Reject(preview, new { tabId = another, multiView = true, size, yaw, pitch, compareTo }), Does.Contain("expired"));
            }
            finally
            {
                CloseFixtureModel();
                client.Call("ae_select_tab", new { tabId });
            }
            var pixels = Pixels(sheet);
            var center = sheet.GetProperty("center").Deserialize<float[]>()!;
            var distance = sheet.GetProperty("distance").GetSingle();
            const int tile = size / 2;
            for (var i = 0; i < 4; i++)
            {
                var single = client.Call(preview, new { tabId, size = tile, yaw = yaw + 90 * i, pitch, center, distance, lod = 0 });
                var image = Pixels(single);
                var changed = 0;
                for (var row = 0; row < tile; row++)
                    for (var col = 0; col < tile; col++)
                    {
                        var offset = 4 * ((row + i / 2 * tile) * size + col + i % 2 * tile);
                        if (PixelChanged(pixels, offset, image, (row * tile + col) * 4))
                            changed++;
                    }
                Assert.That(changed, Is.LessThan(100), $"Tile {i}");
            }
            Assert.That(client.Call("ae_kitbash_scene", new { tabId }).GetRawText(), Is.EqualTo(start.GetRawText()));
            var repeat = client.Call(preview, args);
            CheckDifference(sheet, repeat, 0);
            Assert.That(DifferentPixels(sheet, repeat), Is.LessThan(200));
            var edit = client.Call("ae_kitbash_transform", new { tabId, nodeIds = new[] { nodeId }, translation = new[] { distance / 4, 0, 0 } });
            var moved = client.Call(preview, args);
            CheckDifference(sheet, moved, 100);
            client.Call("ae_kitbash_undo", new { tabId, undoId = EditId(edit) });
            Assert.That(client.Reject(preview, args), Does.Contain("expired"));
            var cropped = client.Call(preview, new { tabId, size = 128, distance, center = new[] { 50, 50, 50 } });
            var framing = cropped.GetProperty("views")[0].GetProperty("framing");
            Assert.That(framing.GetProperty("fullyFramed").GetBoolean(), Is.False);
            Assert.That(framing.GetProperty("outsideFrame").GetInt32(), Is.EqualTo(framing.GetProperty("vertices").GetInt32()));
            var singleRepeat = client.Call(preview, new { tabId, size = 128, compareTo = cropped.GetProperty("previewId").GetGuid() });
            CheckDifference(cropped, singleRepeat, 0);
        }
        finally { CloseFixtureModel(); }
    }
}
