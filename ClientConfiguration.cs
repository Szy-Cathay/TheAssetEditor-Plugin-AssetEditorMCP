using System.Text.Encodings.Web;
using System.Text.Json;

namespace AssetEditorMCP;

internal static class ClientConfiguration
{
    internal const string Executable = "AssetEditorMCP.Server.exe";
    internal const string KeyVariable = "ASSETEDITOR_MCP_CLIENT_KEY";

    // Only an explicit --config request or the AE settings page should ever display this.
    internal static string Format(string format, string executable, string? clientKey = null)
    {
        var json = new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };
        var env = clientKey == null ? null : new Dictionary<string, string> { [KeyVariable] = clientKey };
        var tomlEnv = clientKey == null ? "" : $"\n[mcp_servers.asseteditor.env]\n{KeyVariable} = {JsonSerializer.Serialize(clientKey, json)}";
        return format switch
        {
            "json" => JsonSerializer.Serialize(new { mcpServers = new { asseteditor = new { command = executable, args = Array.Empty<string>(), env } } }, json),
            "vscode" => JsonSerializer.Serialize(new { servers = new { asseteditor = new { type = "stdio", command = executable, args = Array.Empty<string>(), env } } }, json),
            "codex" => $"[mcp_servers.asseteditor]\ncommand = {JsonSerializer.Serialize(executable, json)}\ntool_timeout_sec = 990{tomlEnv}",
            _ => throw new ArgumentException("Expected json, vscode or codex.")
        };
    }
}
