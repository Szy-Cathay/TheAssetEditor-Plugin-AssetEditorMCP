using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shared.Core.Games;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // A fixed vocabulary of Git operations. No command line, repo URL or executable from the client.
    private object RemoteGitAction(Request r, GitOptions o)
    {
        if (r.Query is not ("fetch" or "pull" or "push")) throw new ArgumentException("Expected an existing remote action.");
        if ((o.Repository == null) == (r.PackId == null)) throw new ArgumentException("Choose one folder project or exchange repository.");
        var project = r.PackId == null ? null : Editable(r.PackId);
        if (project != null && project.ContainerType != PackFileContainerType.SystemFolder)
            throw new ArgumentException("Git requires a folder project.");
        var folder = project?.SystemFilePath ?? Paths.Exchange(exchange,o.Repository,false);
        Paths.Local(folder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Repository directory missing.");
        var git = Path.Combine(folder,".git");
        Paths.Local(git);
        if (!Directory.Exists(git))
            throw new InvalidOperationException("Select an existing repository root.");
        var executable = (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(p=>Path.Combine(p.Trim('"'),"git.exe")).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("Install Git for Windows and include it on PATH.");
        string Run(params string[] args)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true, StandardOutputEncoding=Encoding.UTF8 };
            foreach(var key in start.Environment.Keys.Where(k=>k.StartsWith("GIT_",StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_TERMINAL_PROMPT"]="0";
            start.Environment["GCM_INTERACTIVE"]="Never";
            start.Environment["GIT_OPTIONAL_LOCKS"]="0";
            foreach (var arg in new[] {"--no-pager","--literal-pathspecs","-c","core.quotePath=false",
                "-c","color.ui=false","-c","core.fsmonitor=false","-c","credential.interactive=false","-c","protocol.ext.allow=never"}.Concat(args))
                start.ArgumentList.Add(arg);
            using var child=Process.Start(start) ?? throw new IOException("Cannot launch Git.");
            child.StandardInput.Close();
            var output=child.StandardOutput.ReadToEndAsync();
            var error=child.StandardError.ReadToEndAsync();
            if (!child.WaitForExit(60000))
            {
                child.Kill(true);
                throw new TimeoutException("Git timed out. Check local and remote state before retrying.");
            }
            if (child.ExitCode!=0)
            {
                var detail=Regex.Replace(error.GetAwaiter().GetResult(),@"\S+://\S+","[remote]");
                throw new InvalidOperationException("Git: "+detail[..Math.Min(1024,detail.Length)]);
            }
            return output.GetAwaiter().GetResult().TrimEnd();
        }
        var files=(o.Paths??[]).Select(p =>
        {
            string path=p.Replace('\\','/');
            foreach(var part in path.Split('/'))
                if (Paths.Leaf(part).Equals(".git",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Git metadata path.");
            var full=Path.Combine(folder,path);
            Paths.Local(full);
            if (Directory.Exists(full)) throw new ArgumentException("Supply individual files.");
            return path;
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var status=Run("status","--porcelain=v2","--branch","--untracked-files=all");
        var index=DigestPlan(Run("ls-files","--stage","-z"));
        var remote = o.Remote??"origin";
        var staged=Run("diff","--cached","--no-ext-diff","--no-textconv","--name-status");
        var branch=Run("branch","--show-current");
        string[] args;
        string? destination = null;
        switch(r.Query)
        {
            case "fetch": case "pull": case "push":
                if(!Regex.IsMatch(remote,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z") || !Run("remote").Split('\n').Contains(remote) || branch.Length==0)
                    throw new ArgumentException("Use a named remote and attached branch.");
                destination=r.Query=="push"?Run("remote","get-url","--push","--all",remote):Run("remote","get-url",remote);
                if (destination.Contains('\n') || destination.StartsWith('-') || destination.Contains("::"))
                    throw new InvalidOperationException("Choose a single standard remote.");
                args=r.Query switch
                {
                    "fetch"=>["fetch","--no-recurse-submodules",remote],
                    "push"=>["push","--no-force",remote,"HEAD:refs/heads/"+branch],
                    _=>["pull","--ff-only","--no-rebase","--no-recurse-submodules",remote,branch]
                };
                break;
            default: throw new ArgumentException("Unsupported Git action.");
        }
        if (project != null && (editors.HasUnsavedChanges() || packs.HasUnsavedChanges(project)))
            throw new InvalidOperationException("Save outstanding editor and project changes first.");
        if (r.Query == "pull" && status.Split('\n').Any(line=>!line.StartsWith("# ")))
            throw new InvalidOperationException("Use a clean working tree before switching or integrating changes.");
        var inputs=files.Select(p=>{
            var path=Path.Combine(folder,p);
            if(!File.Exists(path)) return new {path=p,hash="missing"};
            using var stream=File.OpenRead(path);
            return new {path=p,hash=Convert.ToHexString(SHA256.HashData(stream))};
        }).ToArray();
        string? target = null;
        var plan=new {r.PackId,o.Repository,action=r.Query,branch,status,staged,index,inputs,o.Name,o.Message,target,
            remote=destination==null?null:remote,remoteFingerprint=destination==null?null:DigestPlan(destination),
            reloadProject=project!=null && r.Query == "pull"};
        var planSha256=DigestPlan(new {folder,plan});
        if (!r.Confirm) return new { plan,planSha256,applied=false };
        ConfirmPlan(r,planSha256);
        var output=Run(args);
        return new {applied=true,planSha256,plan.reloadProject,output=output[..Math.Min(4000,output.Length)],
            status=Run("status","--porcelain=v2","--branch","--untracked-files=all")};
    }
}
