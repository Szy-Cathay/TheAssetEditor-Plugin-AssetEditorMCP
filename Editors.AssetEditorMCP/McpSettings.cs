using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace AssetEditorMCP;

public sealed class ClientGrant
{
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool AllowUi { get; set; }
    public bool AllowWrite { get; set; }
    public bool AllowExchange { get; set; }

    internal string IssueKey()
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        KeyHash = Hash(key);
        return key;
    }

    internal static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}

public sealed class McpSettings
{
    public bool Enabled { get; set; }
    public bool AllowUi { get; set; }
    public bool AllowWrite { get; set; }
    public string? ExchangeFolder { get; set; }
    public bool RequireClientKey { get; set; }
    public ObservableCollection<ClientGrant> Clients { get; set; } = [];

    // An explicit 0/1 launch mode overrides the entire saved grant. Never inherit
    // a persistent write grant in a read-only developer session.
    internal sealed class Session
    {
        private readonly string? write = Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_ALLOW_WRITE");
        private readonly string? ui = Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_ALLOW_UI");
        public bool Overrides => write is "0" or "1" || ui is "0" or "1";
        public bool Write => write == "1";
        public bool Ui => ui == "1";
        public string? Folder { get; } = Environment.GetEnvironmentVariable("ASSETEDITOR_MCP_EXCHANGE");
    }
}
