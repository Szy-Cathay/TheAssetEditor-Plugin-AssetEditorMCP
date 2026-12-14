using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    [Test]
    public void StdioWorksFromEmptyProfileWithoutClientOrSdkPaths()
    {
        var home = Directory.CreateDirectory(Path.Combine(exchange, "新用户 empty profile")).FullName;
        var packId = NewPack();
        const string path = "readme.txt", text = "本地 MCP 😀";
        client.Call("ae_write_text", new { packId, path, text });
        var key = NewClientKey();
        try
        {
            SetClients([Profile("fresh", key, allowUi: false, write: false)]);
            using (var missing = new StdioClient(Plugin, cleanHome: home))
                Assert.That(missing.Reject("ae_status", new { }), Does.Contain("client key"));
            using var peer = new StdioClient(Plugin, key: key, cleanHome: home);
            Assert.That(peer.Call("ae_status").GetProperty("clientName").GetString(), Is.EqualTo("fresh"));
            Assert.That(peer.Call("ae_read_text", new { packId, path }).GetProperty("text").GetString(), Is.EqualTo(text));
            Assert.That(peer.Reject("ae_write_text", new { packId, path, text }), Does.Contain("Read-only"));
        }
        finally { SetClients([], enabled: false, require: false); }
        Assert.That(Directory.EnumerateFileSystemEntries(home), Is.Empty);
    }

    [Test]
    public void OfficialWorkflowPackagesOnlyTheApprovedFiles()
    {
        // The catalog workflow compresses this directory in its entirety.
        var folder = Path.Combine(Root, "DevPlugins", "asset-editor-mcp");
        var fileList = File.ReadAllText(Path.Combine(Root, "scripts", "PluginFiles.psd1"));
        var expected = System.Text.RegularExpressions.Regex.Matches(fileList, "'([^']+)'")
            .Select(match => match.Groups[1].Value).ToArray();
        var actual = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'));
        Assert.That(actual, Is.EquivalentTo(expected));
    }

    [Test]
    public void InstalledRuntimeMatchesBuildAndThirdPartyNotices()
    {
        var manifest = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Plugin, "plugin.json")));
        var version = manifest.GetProperty("version").GetString();
        var server = Path.Combine(Plugin, "server");
        SameFile(Path.Combine(Root, "LICENSE"), Path.Combine(Plugin, "LICENSE.txt"));
        foreach (var path in new[] { Path.Combine(Plugin, "Editors.AssetEditorMCP.dll"), Path.Combine(server, "AssetEditorMCP.Server.dll") })
            Assert.That(AssemblyName.GetAssemblyName(path).Version!.ToString(3), Is.EqualTo(version));
        var deps = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(server, "AssetEditorMCP.Server.deps.json")));
        var assets = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Root, "AssetEditorMCP.Server", "obj", "project.assets.json")));
        var roots = assets.GetProperty("packageFolders").EnumerateObject().Select(x => x.Name).ToArray();
        var notices = File.ReadAllLines(Path.Combine(server, "THIRD-PARTY-NOTICES.txt"));
        var targets = deps.GetProperty("targets").GetProperty(deps.GetProperty("runtimeTarget").GetProperty("name").GetString()!);
        var assemblies = new List<string> { "AssetEditorMCP.Server.dll" };
        foreach (var library in deps.GetProperty("libraries").EnumerateObject())
        {
            if (library.Value.GetProperty("type").GetString() != "package")
                continue;
            Assert.That(notices, Does.Contain(library.Name.Replace('/', ' ')), library.Name);
            var relative = assets.GetProperty("libraries").GetProperty(library.Name).GetProperty("path").GetString()!;
            var folder = roots.Select(root => Path.Combine(root, relative)).First(Directory.Exists);
            foreach (var dll in targets.GetProperty(library.Name).GetProperty("runtime").EnumerateObject())
            {
                var name = Path.GetFileName(dll.Name);
                assemblies.Add(name);
                SameFile(Path.Combine(folder, dll.Name), Path.Combine(server, name));
            }
            var additional = Path.Combine(folder, "THIRD-PARTY-NOTICES.TXT");
            if (File.Exists(additional))
                SameFile(additional, Path.Combine(server, "Microsoft-ThirdPartyNotices.txt"));
        }
        Assert.That(Directory.GetFiles(server, "*.dll").Select(Path.GetFileName), Is.EquivalentTo(assemblies));
        SameFile(Path.Combine(Root, "AssetEditorMCP.Server", "THIRD-PARTY-NOTICES.txt"), Path.Combine(server, "THIRD-PARTY-NOTICES.txt"));
        TestContext.Out.WriteLine($"Verified {assemblies.Count - 1} package DLLs and notices for {version}.");

        static void SameFile(string expected, string actual)
            => Assert.That(SHA256.HashData(File.ReadAllBytes(actual)), Is.EqualTo(SHA256.HashData(File.ReadAllBytes(expected))), Path.GetFileName(actual));
    }
}
