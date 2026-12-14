using System.IO;
using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [TestCase("2024-11-05")]
    [TestCase("2025-03-26")]
    [TestCase("2025-06-18")]
    [TestCase("2025-11-25")]
    public void ProtocolVersionAndTextOnlyConsumption(string protocol)
    {
        using var peer = new StdioClient(Plugin, protocolVersion: protocol, stringIds: true);
        Assert.That(peer.Hello.GetProperty("protocolVersion").GetString(), Is.EqualTo(protocol));
        var manifest = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Plugin, "plugin.json")));
        Assert.That(peer.Hello.GetProperty("serverInfo").GetProperty("version").GetString(),
            Is.EqualTo(manifest.GetProperty("version").GetString()));
        Assert.That(peer.Hello.GetProperty("capabilities").TryGetProperty("tools", out _), Is.True);
        var list = peer.Send("tools/list", new { }).GetProperty("tools").EnumerateArray().ToArray();
        var active = client.Call("ae_get_capabilities").GetProperty("tools").EnumerateArray().ToArray();
        Assert.That(list.Select(t => t.GetProperty("name").GetString()),
            Is.EquivalentTo(active.Select(t => t.GetProperty("name").GetString())));
        Assert.That(list.All(t => t.GetProperty("inputSchema").GetProperty("type").GetString() == "object"), Is.True);

        // Legacy and text-only clients may ignore both structuredContent and image blocks.
        JsonElement Text(string name, object arguments, bool checkImage = false)
        {
            var result = peer.Send("tools/call", new { name, arguments });
            Assert.That(result.TryGetProperty("isError", out var error) && error.GetBoolean(), Is.False, result.GetRawText());
            var block = result.GetProperty("content").EnumerateArray().Single(c => c.GetProperty("type").GetString() == "text");
            var data = JsonSerializer.Deserialize<JsonElement>(block.GetProperty("text").GetString()!);
            if (result.TryGetProperty("structuredContent", out var structured))
                Assert.That(JsonElement.DeepEquals(data, structured), Is.True);
            if (checkImage)
            {
                var image = result.GetProperty("content").EnumerateArray().Single(c => c.GetProperty("type").GetString() == "image");
                var bytes = image.GetProperty("data").GetBytesFromBase64();
                Assert.That(image.GetProperty("mimeType").GetString(), Is.EqualTo("image/png"));
                Assert.That(bytes.Length, Is.EqualTo(data.GetProperty("bytes").GetInt32()));
                Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
                    Is.EqualTo(data.GetProperty("sha256").GetString()));
            }
            return data;
        }

        var status = Text("ae_status", new { });
        Assert.That(status.GetProperty("processId").GetInt32(), Is.EqualTo(Environment.ProcessId));
        var packId = NewPack();
        const string path = "compatibility/test.txt", text = "测试 😀\r\n第二行";
        Text("ae_write_text", new { packId, path, text });
        Assert.That(peer.Reject("ae_write_text", new { packId, path, text = "stale" }), Is.Not.Empty);
        Assert.That(Text("ae_read_text", new { packId, path }).GetProperty("text").GetString(), Is.EqualTo(text));
        ImportFixture(packId, "compatibility/red.dds", RedDxt1());
        var preview = Text(TextureTool, new { packId, path = "compatibility/red.dds" }, checkImage: true);
        Assert.That(preview.GetProperty("width").GetInt32(), Is.EqualTo(4));
        TestContext.Out.WriteLine($"MCP {protocol}: {list.Length} tools, string IDs, text, conflict and PNG verified.");
    }
}
