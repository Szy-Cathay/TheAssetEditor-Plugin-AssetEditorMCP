using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Test.AssetEditorMCP;

// Opt-in interoperability check. Private CODEX_HOME, ephemeral thread, no model turn.
internal static class CodexProbe
{
    internal static void Run(string exe, string folder, string exchange, string key, Action<Func<string, object, JsonElement>>? exercise = null)
    {
        var home = Directory.CreateDirectory(Path.Combine(exchange, "codex")).FullName;
        var command = Path.Combine(folder, "server", "AssetEditorMCP.Server.exe");
        File.WriteAllText(Path.Combine(home, "config.toml"), $"""
            [mcp_servers.asseteditor]
            command = {JsonSerializer.Serialize(command)}
            env_vars = ["ASSETEDITOR_MCP_CLIENT_KEY"]
            [mcp_servers.asseteditor.env]
            ASSETEDITOR_MCP_PID = "{Environment.ProcessId}"
            """);
        var start = new ProcessStartInfo(exe, "app-server --stdio")
        {
            WorkingDirectory = home, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["CODEX_HOME"] = home;
        start.Environment["ASSETEDITOR_MCP_CLIENT_KEY"] = key;
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            JsonElement Ask(int id, string method, object parameters)
            {
                process.StandardInput.WriteLine(JsonSerializer.Serialize(new { id, method, @params = parameters }));
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                while (true)
                {
                    var line = process.StandardOutput.ReadLineAsync(wait.Token).AsTask().GetAwaiter().GetResult();
                    if (line == null)
                        throw new IOException("Codex exited before replying to " + method);
                    var message = JsonSerializer.Deserialize<JsonElement>(line);
                    if (!message.TryGetProperty("id", out var key) || key.ToString() != id.ToString())
                        continue;
                    if (message.TryGetProperty("error", out var error))
                        throw new InvalidOperationException(method + " " + error);
                    return message.GetProperty("result");
                }
            }

            Ask(1, "initialize", new { clientInfo = new { name = "asset_editor_mcp_test", version = "0.5.0" },
                capabilities = new { experimentalApi = true } });
            process.StandardInput.WriteLine("""{"method":"initialized"}""");
            var thread = Ask(2, "thread/start", new { ephemeral = true, cwd = home });
            var threadId = thread.GetProperty("thread").GetProperty("id").GetString();
            var inventory = Ask(3, "mcpServerStatus/list", new { threadId, serverName = "asseteditor" });
            var tools = inventory.GetProperty("data")[0].GetProperty("tools");
            Assert.That(tools.EnumerateObject().Count(), Is.EqualTo(129), inventory.GetRawText());
            var nextId = 3;
            JsonElement Call(string tool, object arguments)
            {
                var response = Ask(++nextId, "mcpServer/tool/call", new { threadId, server = "asseteditor", tool, arguments });
                Assert.That(response.TryGetProperty("isError", out var error) && error.GetBoolean(), Is.False, response.GetRawText());
                Assert.That(response.TryGetProperty("structuredContent", out var data), Is.True, response.GetRawText());
                if (tool is "ae_kitbash_preview" or "ae_vmd_preview" or "ae_texture_preview" or "ae_scene_preview")
                    StdioClient.VerifyImage(response, exchange);
                return data;
            }
            var status = Call("ae_status", new { });
            Assert.That(status.GetProperty("processId").GetInt32(), Is.EqualTo(Environment.ProcessId));
            Assert.That(status.GetProperty("clientName").GetString(), Is.EqualTo("Codex test"));
            var caps = Call("ae_get_capabilities", new { });
            Assert.That(caps.GetProperty("editorCount").GetInt32(), Is.EqualTo(22));
            var tabId = Call("ae_open_editor", new { editorId = "XML_Editor" }).GetProperty("tabId").GetString();
            Assert.That(Call("ae_editor_state", new { tabId }).GetProperty("canClose").GetBoolean(), Is.True);
            Assert.That(Call("ae_close_tab", new { tabId, confirm = true }).GetProperty("closed").GetBoolean(), Is.True);
            if (exercise != null)
            {
                exercise(Call);
                TestContext.Out.WriteLine($"Codex app-server discovered {tools.EnumerateObject().Count()} tools and completed {nextId - 3} tool calls.");
                return;
            }
            Assert.That(Call("ae_list_packs", new { }).GetProperty("packs").ValueKind, Is.EqualTo(JsonValueKind.Array));
            var packId = Call("ae_create_pack", new { name = "codex-test" }).GetProperty("packId").GetString();
            const string path = "tests/codex.txt";
            const string text = "智能体测试 ✓";
            var saved = Call("ae_write_text", new { packId, path, text });
            var read = Call("ae_read_text", new { packId, path });
            Assert.That(read.GetProperty("text").GetString(), Is.EqualTo(text));
            Assert.That(read.GetProperty("sha256").GetString(), Is.EqualTo(saved.GetProperty("sha256").GetString()));
            TestContext.Out.WriteLine($"Codex app-server discovered {tools.EnumerateObject().Count()} tools, called ae_status and ae_list_packs, created a pack and round-tripped UTF-8 text.");
        }
        finally
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(5000))
                process.Kill(entireProcessTree: true);
            File.WriteAllText(Path.Combine(home, "probe.log"), errors.GetAwaiter().GetResult());
        }
    }
}
