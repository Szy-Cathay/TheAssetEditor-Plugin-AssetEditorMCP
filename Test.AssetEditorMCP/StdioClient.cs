using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Test.AssetEditorMCP;

// Deliberately independent of the server SDK. Exercise the packaged exe and its real stdio framing.
internal sealed class StdioClient : IDisposable
{
    private readonly Process process;
    private readonly Task<string> errors;
    private readonly bool stringIds;
    private int id;
    internal JsonElement Hello { get; }
    internal int ListChanges { get; private set; }

    internal StdioClient(string folder, bool pin = true, string? key = null,
        string protocolVersion = "2025-11-25", bool stringIds = false, string? cleanHome = null)
    {
        this.stringIds = stringIds;
        var start = new ProcessStartInfo(Path.Combine(folder, "server", "AssetEditorMCP.Server.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        if (cleanHome != null)
        {
            start.WorkingDirectory = cleanHome;
            start.Environment.Clear();
            start.Environment["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot");
            start.Environment["PATH"] = Environment.SystemDirectory;
            foreach (var name in new[] { "USERPROFILE", "TEMP", "TMP", "HOME", "APPDATA", "LOCALAPPDATA" })
                start.Environment[name] = cleanHome;
        }
        if (key == null)
            start.Environment.Remove("ASSETEDITOR_MCP_CLIENT_KEY");
        else
            start.Environment["ASSETEDITOR_MCP_CLIENT_KEY"] = key;
        if (pin)
            start.Environment["ASSETEDITOR_MCP_PID"] = Environment.ProcessId.ToString();
        else
            start.Environment.Remove("ASSETEDITOR_MCP_PID");
        process = Process.Start(start)!;
        errors = process.StandardError.ReadToEndAsync();
        Hello = Send("initialize", new { protocolVersion, capabilities = new { },
            clientInfo = new { name = "AE-test", version = "1.0" } });
        Assert.That(Hello.GetProperty("serverInfo").GetProperty("name").GetString(), Is.EqualTo("AssetEditorMCP"));
        process.StandardInput.WriteLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    }

    internal JsonElement Send(string method, object args)
    {
        ++id;
        object requestId = stringIds ? $"ae-{id}" : id;
        process.StandardInput.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = requestId, method, @params = args }));
        while (true)
        {
            var line = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("AE_MCP_WH3_DATA") == null ? 45 : 960)).GetAwaiter().GetResult();
            if (line == null)
                throw new IOException(errors.GetAwaiter().GetResult());
            var response = JsonSerializer.Deserialize<JsonElement>(line);
            if (response.TryGetProperty("method", out var notification) && notification.GetString() == "notifications/tools/list_changed")
            {
                ListChanges++;
                continue;
            }
            Assert.That(response.GetProperty("id").GetRawText(), Is.EqualTo(JsonSerializer.Serialize(requestId)));
            Assert.That(response.TryGetProperty("result", out var result), Is.True, line);
            return result;
        }
    }

    internal JsonElement Call(string name, object? arguments = null)
    {
        var result = Send("tools/call", new { name, arguments = arguments ?? new { } });
        Assert.That(result.TryGetProperty("isError", out var flag) && flag.GetBoolean(), Is.False, result.GetRawText());
        if (name is "ae_kitbash_preview" or "ae_vmd_preview" or "ae_texture_preview")
            VerifyImage(result, Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_EXCHANGE")!);
        return result.GetProperty("structuredContent");
    }

    internal static void VerifyImage(JsonElement response, string exchange)
    {
        var image = response.GetProperty("content").EnumerateArray().Single(c => c.GetProperty("type").GetString() == "image");
        var png = image.GetProperty("data").GetBytesFromBase64();
        var metadata = response.GetProperty("structuredContent");
        Assert.That(image.GetProperty("mimeType").GetString(), Is.EqualTo("image/png"));
        Assert.That(png.Length, Is.EqualTo(metadata.GetProperty("bytes").GetInt32()));
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png));
        Assert.That(hash, Is.EqualTo(metadata.GetProperty("sha256").GetString()));
        using var stream = new MemoryStream(png);
        var frame = new System.Windows.Media.Imaging.PngBitmapDecoder(stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.Single();
        Assert.That(frame.PixelWidth, Is.EqualTo(metadata.GetProperty("width").GetInt32()));
        Assert.That(frame.PixelHeight, Is.EqualTo(metadata.GetProperty("height").GetInt32()));
        var file = Path.Combine(exchange, $"preview-{hash[..12]}.png");
        File.WriteAllBytes(file, png);
        TestContext.Out.WriteLine($"MCP image {Path.GetFileName(file)} {frame.PixelWidth}x{frame.PixelHeight}, {png.Length} bytes.");
    }

    internal string Reject(string name, object arguments)
    {
        var result = Send("tools/call", new { name, arguments });
        Assert.That(result.TryGetProperty("isError", out var flag) && flag.GetBoolean(), Is.True, result.GetRawText());
        return result.GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    public void Dispose()
    {
        process.StandardInput.Close();
        if (!process.WaitForExit(5000))
        {
            process.Kill();
            throw new TimeoutException("The test MCP server did not exit on EOF.");
        }
        var code = process.ExitCode;
        process.Dispose();
        Assert.That(code, Is.Zero, errors.GetAwaiter().GetResult());
    }
}
