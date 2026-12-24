using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using AssetEditor.Hosting.Plugins;
using Shared.Core.Plugins;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object Market(Request r)
    {
        var o = r.Options!.Value.Deserialize<MarketOptions>(Protocol.Json)!;
        var id = o.PluginId;
        var profile = o.Isolated ? Paths.Exchange(PrivateExchange(r), "PluginSandbox", false) : null;
        var directory = profile == null ? Shared.Core.Misc.DirectoryHelper.PluginsDirectory : Path.Combine(profile,"Plugins");
        var changes = profile == null ? Shared.Core.Misc.DirectoryHelper.PluginChangesDirectory : Path.Combine(profile,"Changes");
        Paths.Local(directory);
        Paths.Local(changes);
        var installer = new PluginInstaller(directory,changes);
        var pending = installer.GetPending().OrderBy(x=>x.Id).ToArray();
        var installed = catalog.Plugins.Where(p=>p.Source==PluginSource.BuiltIn || profile == null)
            .Select(p=>(p.Id,p.Version,managed:installer.Manages(p.Folder),p.DependsOn)).ToList();
        if (profile != null && Directory.Exists(directory))
        {
            foreach (var child in Directory.GetDirectories(directory))
            {
                var path=Path.Combine(child,PluginManifest.FileName);
                Paths.Local(path);
                if (!File.Exists(path)) continue;
                var m = PluginManifest.Parse(File.ReadAllText(path));
                installed.Add((m.Id,m.Version,true,m.DependsOn));
            }
        }
        static bool Same(string? a,string? b) => StringComparer.OrdinalIgnoreCase.Equals(a,b);
        bool Present(string key) => pending.FirstOrDefault(x=>Same(x.Id,key)) is { } staged ?
            staged.Install != null : installed.Any(x=>Same(x.Id,key));
        void CheckId(string? key)
        {
            if (key == null || !PluginInstaller.IsValidId(key) || Same(key,"asset-editor-mcp") ||
                installed.Any(x=>Same(x.Id,key) && !x.managed)) throw new ArgumentException("Expected a managed plugin ID other than this MCP server.");
            Paths.Leaf(key);
            Paths.Local(Path.Combine(directory,key));
        }
        var version = Version.Parse(catalog.Plugins.First(x=>x.Source==PluginSource.BuiltIn).Version);
        var inventory = installed.Where(p=>p.managed).OrderBy(p=>p.Id).Select(p=>new {p.Id,p.Version,p.DependsOn}).ToArray();
        if (r.Query == "pending") return new { o.Isolated, installed=inventory, pending, installer.Failures };
        var cache = profile == null ? PluginListService.DefaultCacheFile : Path.Combine(profile,"plugins.json");
        using var http = new HttpClient { Timeout=TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AssetEditor");
        var service = new PluginListService(installer,http,cache);
        IReadOnlyList<PluginDownload>? downloads = null;
        PluginManifest? local = null;
        string? hash = null;
        using var input = r.Query == "installZip" ? File.OpenRead(Paths.Exchange(exchange,o.FileName,false)) : null;
        if (r.Query is "browse" or "install" or "update")
        {
            var list = Task.Run(service.GetListAsync).GetAwaiter().GetResult();
            if (r.Query == "browse")
            {
                CheckPage(r);
                var items = list.Plugins.Where(x=>id==null || Same(x.Id,id)).ToArray();
                return new { list.Error, list.SavedAt, total=items.Length, items=items.Skip(r.Offset).Take(r.Limit)
                    .Select(p=>new {p.Id,p.Name,p.Author,p.Description,p.Repo,p.Revoked,release=p.ChooseRelease(version),present=Present(p.Id)}) };
            }
            CheckId(id);
            if (r.Query=="update" && !Present(id!)) throw new ArgumentException("Select an installed plugin.");
            var plugin = list.Plugins.Single(p=>Same(p.Id,id));
            downloads=PluginListService.FindDownloads(plugin,list.Plugins,Present,version);
            foreach(var d in downloads) CheckId(d.Plugin.Id);
        }
        else if (input != null)
        {
            hash = Convert.ToHexString(SHA256.HashData(input));
            input.Position=0;
            using var archive = new ZipArchive(input,ZipArchiveMode.Read,true);
            var entry = archive.Entries.Single(x=>Same(x.Name,PluginManifest.FileName));
            if (entry.Length>1024*1024) throw new InvalidDataException("Invalid plugin manifest.");
            using var reader = new StreamReader(entry.Open());
            local = PluginManifest.Parse(reader.ReadToEnd());
            if (id!=null && !Same(id,local.Id)) throw new InvalidDataException("Wrong plugin ID.");
            id=local.Id;
            CheckId(id);
            if (Version.Parse(local.AssetEditorVersion)>version || local.DependsOn.Any(x=>!Present(x)))
                throw new InvalidOperationException("Missing dependencies or a newer AE is required.");
            if (PluginRevocations.ReadSaved(PluginListService.DefaultCacheFile).ReasonFor(id,local.Version) is string reason)
                throw new InvalidDataException("Revoked: "+reason);
        }
        else if (r.Query=="remove")
        {
            CheckId(id);
            if (!installed.Any(p=>Same(p.Id,id) && p.managed)) throw new ArgumentException("Plugin is not installed.");
            if (installed.Any(x=>Present(x.Id) && x.DependsOn.Any(d=>Same(d,id))) ||
                pending.Any(x=>x.Install?.DependsOn.Any(d=>Same(d,id))==true))
                throw new InvalidOperationException("Another plugin depends on this one.");
        }
        else if (r.Query=="cancel")
        {
            CheckId(id);
            if (!pending.Any(x=>Same(x.Id,id))) throw new ArgumentException("No pending change.");
        }
        else if (r.Query!="apply" || !o.Isolated || pending.Length==0) throw new ArgumentException("Unsupported market action or no pending changes.");
        if (r.Query is "install" or "update" or "installZip" or "remove" &&
            pending.Any(p=>Same(p.Id,id) || downloads?.Any(d=>Same(p.Id,d.Plugin.Id))==true))
            throw new InvalidOperationException("Cancel overlapping pending changes first.");
        var plan = new { r.Query, o.Isolated, id, inventory, pending, local, hash, downloads = downloads?.Select(d=>new { d.Plugin.Id,d.Plugin.Author,d.Plugin.Repo,d.Release }) };
        var planSha256 = DigestPlan(new {plan, directory});
        if (!r.Confirm) return new { plan,planSha256,applied=false };
        ConfirmPlan(r,planSha256);
        if (downloads != null) Task.Run(()=>service.InstallAsync(downloads)).GetAwaiter().GetResult();
        else if (input!=null)
        {
            input.Position=0;
            var unpacked=installer.Unpack(input);
            try
            {
                if (DigestPlan(unpacked.Manifest)!=DigestPlan(local!)) throw new InvalidDataException("Manifest mismatch.");
                installer.Stage(unpacked);
            }
            catch { installer.Discard(unpacked); throw; }
        }
        else if(r.Query=="cancel") installer.Cancel(id!);
        else if(r.Query=="remove") installer.StageRemoval(id!);
        else installer.ApplyPending();
        if(installer.Failures.Count!=0) throw new IOException(string.Join(", ",installer.Failures.Select(f=>f.Message)));
        return new {planSha256, applied=true, o.Isolated, pending=installer.GetPending(), restartRequired=!o.Isolated && installer.GetPending().Count!=0};
    }
}
