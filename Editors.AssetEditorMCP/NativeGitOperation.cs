using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Shared.Core.PackFiles.Models;
using static AssetEditorMCP.EditorTools.GitManagerBridge;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static readonly Dictionary<string,string> GitOperations = new(StringComparer.Ordinal)
    {
        ["branch"]="NewBranch", ["renameBranch"]="RenameBranch", ["deleteBranch"]="DeleteBranch",
        ["switch"]="Switch", ["merge"]="Merge", ["tag"]="NewTag", ["deleteTag"]="DeleteTag",
        ["stash"]="Stash", ["apply"]="Apply", ["pop"]="Pop", ["drop"]="Drop",
        ["restoreOne"]="RestoreOne", ["restoreAll"]="RestoreAll", ["undoFile"]="UndoFile",
        ["ours"]="Ours", ["theirs"]="Theirs", ["resolved"]="Resolved", ["editConflict"]="EditConflict",
        ["finish"]="Finish", ["abort"]="Abort"
    };
    private static readonly string[] GitReads = ["actions","status","author","review","diff","history","details",
        "branches","tags","stashes","conflicts","compare","conflict"];
    private static readonly string[] PanelWrites = ["init","stage","unstage","stageVisible","unstageAll","commit","setScope","setMessage"];
    private static object GitActionsList(string version,bool supportsPackExclusions) => new
    {
        backend = "git-manager", version, supportsPackExclusions, reads = GitReads, writes = PanelWrites.Concat(GitOperations.Keys),
        parameters = new
        {
            repository = "Use active packId for panel sync. repository is a separate exchange directory, without panel binding.",
            paths = "Repository-relative paths. stage/unstage take paths. stageVisible follows the active panel scope. unstageAll operates on the full index.",
            scope = "setScope entire=true/false and setMessage message require packId. review lists all staged files, outside-project flags and draft.",
            identity = "For commit/finish pass message, optional authorName and authorEmail together. commit may use the panel draft.",
            history = "history/branches/tags/stashes/conflicts/status/review use offset and limit (1..50). details takes full revision.",
            diff = "Optional paths and area work/index/conflict. revision alone shows a commit. For target diff use area compare with name (branch or stash), revision or sourceTag. offset/limit page files.",
            targets = "compare accepts name (branch or stash), revision or sourceTag. branch from HEAD or revision/sourceTag. renameBranch takes name and newName.",
            recovery = "restoreOne/restoreAll use revision or sourceTag. restoreOne/undoFile/conflict/ours/theirs/editConflict/resolved require a single path in paths. editConflict requires full resolution text. Merge can need finish or abort.",
            stash = "stash accepts message and includeNew. apply/pop/drop take exact stash name. restoreIndex for apply/pop.",
            protection = "Review plan and repeat with confirm=true, expectedSha256=planSha256. Recheck status after any interrupted write."
        }
    };

    private sealed partial class NativeGitOperation(EditorTools owner, GitManagerBridge git, Request r, GitOptions o,
        string folder, IPackFileContainer? project, CancellationToken token)
    {
        private string ActionName => r.Query ?? "";
        private object Panel => git.Panel;
        private object? local, seen;
        private string root = "";
        private string[] paths = [];
        private object[] files = [];
        private object[] staged = [];
        private object Seen => seen ?? throw new InvalidOperationException("Initialize this repository first.");
        private object Local => local ?? throw new InvalidOperationException("Initialize this repository first.");
        private string Head => Str(Seen,"Head");
        private bool Entire => project == null || Flag(Panel,"Entire");
        private const int MaxText = 110000;

        public async Task<object> Run()
        {
            root=folder;
            if (r.Offset < 0 || r.Limit is < 1 or > 50) throw new ArgumentException("Use offset >= 0 and limit 1..50.");
            if (r.Confirm && GitReads.Contains(ActionName)) throw new ArgumentException("This operation is read-only.");
            paths = (o.Paths ?? []).Select(s =>
            {
                string p = s.Replace('\\','/');
                foreach (var part in p.Split('/'))
                    if (Paths.Leaf(part).Equals(".git",StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Git metadata path.");
                return p;
            }).Distinct(StringComparer.Ordinal).ToArray();
            if (project != null) owner.CheckGitProject(project,Panel,false);
            var probe = await Invoke(git.Probe,"Inspect",git.Executable,folder,token);
            var kind = Str(probe,"Kind");
            if (project != null) owner.CheckGitProject(project,Panel,false);
            if (kind == "None" && ActionName == "init" && !Path.Exists(Path.Combine(folder,".git")))
                return await Initialize();
            if (kind != "Root" && !(kind == "Nested" && project != null))
                throw new InvalidOperationException($"Git Manager repository state: {kind}. Open a trusted project or initialize it first.");
            root = Str(probe,"Root");
            Paths.Local(root);
            Paths.Local(Path.Combine(root,".git"));
            if (project == null)
            {
                if (string.Equals(Str(Panel,"RepoPath"),root,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Use packId for the repository shown by the active Git Manager panel.");
                local = git.Make("LocalGit",git.Process,git.Executable,folder,root);
            }
            else
            {
                local = Get(Panel,"_local");
                if (!string.Equals(Str(Local,"Root"),root,StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Str(Local,"Folder"),folder,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Git Manager project changed. Refresh first.");
            }
            seen = await Invoke(Local,"Status",token);
            files = Rows(Seen,"Files");
            staged = Rows(Seen,"Index");
            if (GitReads.Contains(ActionName)) return await Query();
            if (ActionName == "init") throw new InvalidOperationException("Repository already exists.");
            return await Modify();
        }

        private static object Describe(object f) => new { area=Str(f,"Area"), code=Str(f,"Code"), path=Str(f,"Path"),
            original=Get(f,"Original"), outside=Flag(f,"Outside"), directory=Flag(f,"FolderEntry"), actionable=Flag(f,"Actionable") };
        private static object DescribeTarget(object t) => new { name=Str(t,"Name"), section=Str(t,"Section"),
            id=Str(t,"Id"), summary=Str(t,"Summary") };
        private static bool Matches(object f,string path) => Str(f,"Path")==path || Str(f,"Original")==path;
        private object State(object changes) => new
        {
            head=Str(changes,"Head"), branch=Str(changes,"Branch"), mergeHead=Get(changes,"MergeHead"),
            initial=Flag(changes,"Initial"), blocked=Flag(changes,"Blocked"), unmerged=Flag(changes,"Unmerged"),
            otherOperation=Flag(changes,"OtherOperation"), snapshotSha256=DigestPlan(Str(changes,"Snapshot")),
            workCount=Rows(changes,"Work").Length, stagedCount=Rows(changes,"Index").Length,
            conflicts=Rows(changes,"Files").Count(f=>Str(f,"Area")=="Conflict")
        };
        private async Task<object[]> Targets(string section)
            => Items(await Invoke(Local,"Targets",git.EnumValue("Section",section),Seen,0,token));
        private async Task<object> Find(string section,string? name)
            => (await Targets(section)).SingleOrDefault(t=>Str(t,"Name")==name)
                ?? throw new ArgumentException($"Choose a listed target in {section}.");
        private async Task<object> VersionTarget()
        {
            if ((o.Revision == null)==(o.SourceTag == null)) throw new ArgumentException("Supply revision or sourceTag.");
            if (o.SourceTag != null) return await Find("Tags",o.SourceTag);
            var id = o.Revision!;
            if (!Regex.IsMatch(id,@"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z")) throw new ArgumentException("Use a full commit ID.");
            await git.Read(root,token,"merge-base","--is-ancestor",id,Head);
            return git.Make("Target",git.EnumValue("Section","Versions"),id,id,"",null);
        }
        private async Task<object> Comparison() => o.Name != null
            ? await Find(o.Name.StartsWith("stash@{",StringComparison.Ordinal) ? "Stashes" : "Branches",o.Name)
            : await VersionTarget();
        private async Task<object[]> Compare(object target) => Items(await Invoke(Local,"Compare",Seen,target,token));
        private async Task<object> Identity()
        {
            if ((o.AuthorName == null)!=(o.AuthorEmail == null)) throw new ArgumentException("Supply both authorName and authorEmail.");
            if (o.AuthorName != null) return git.Make("Identity",o.AuthorName,o.AuthorEmail);
            return (project != null ? Get(Panel,"_author") : null) ?? await Invoke(Local,"Author",token);
        }
        private object One(IEnumerable<object> list)
        {
            if (paths.Length!=1) throw new ArgumentException("Supply one path in paths.");
            return list.SingleOrDefault(f=>Str(f,"Path")==paths[0]) ?? throw new ArgumentException("Choose a listed file.");
        }
        private string CheckedPath(string relative)
        {
            var path = root;
            foreach (var part in relative.Split('/'))
            {
                if (Paths.Leaf(part).Equals(".git",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Git metadata path.");
                path = Path.Combine(path,part);
            }
            Paths.Local(path);
            if (Directory.Exists(path)) throw new ArgumentException("Use individual files.");
            return path;
        }

        private async Task<object> Query()
        {
            var action=ActionName;
            object? author=null, target=null;
            string? message=null, text=null, format=null, commit=null;
            int? nextOffset=null;
            var truncated=false;
            var list=new List<object>();
            var source=files;
            bool diff=action=="diff";
            if (action is "author" or "review")
            {
                var identity=await Identity();
                author=new { name=Str(identity,"Name"), email=Str(identity,"Email"), valid=Flag(identity,"Valid") };
                source=action=="review"?staged:[];
                if (action=="review") message=o.Message ?? (project!=null?Str(Panel,"Message"):"");
            }
            if (action=="history")
            {
                var commits=Items(await Invoke(Local,"History",Head,r.Offset,token));
                if (commits.Length>r.Limit || commits.Length==50) nextOffset=r.Offset+r.Limit;
                list.AddRange(commits.Take(r.Limit));
                text=string.Join('\n',list.Select(c=>Str(c,"Id")+" "+Str(c,"Subject")));
                source=[];
            }
            if (action is "branches" or "tags" or "stashes")
            {
                var refs=await Targets(action=="branches"?"Branches":action=="tags"?"Tags":"Stashes");
                list.AddRange(refs.Skip(r.Offset).Take(r.Limit).Select(DescribeTarget));
                if (r.Offset+list.Count<refs.Length) nextOffset=r.Offset+list.Count;
                text=string.Join('\n',refs.Skip(r.Offset).Take(r.Limit).Select(x=>Str(x,"Name")+" "+Str(x,"Id")));
                source=[];
            }
            if (action=="conflicts") source=files.Where(f=>Str(f,"Area")=="Conflict").ToArray();
            if (action=="conflict")
            {
                var file=One(files.Where(f=>Str(f,"Area")=="Conflict"));
                var doc=Call(Local,"OpenConflict",Seen,file)!;
                var full=Str(doc,"Text");
                var start=Math.Min(r.Offset,full.Length);
                text=full.Substring(start,Math.Min(full.Length-start,MaxText));
                if (start+text.Length<full.Length) nextOffset=start+text.Length;
                format=Str(doc,"Format");
                source=[];
            }
            if (action=="compare" || diff && (o.Area=="compare" || o.Name!=null || o.SourceTag!=null))
            {
                target=await Comparison();
                source=await Compare(target);
                commit=Head;
            }
            else if (action=="details" || diff && o.Revision!=null)
            {
                if (o.Revision==null) throw new ArgumentException("Use a full revision.");
                var details=await Invoke(Local,"CommitDetails",o.Revision,token);
                message=Str(details,"Item1");
                source=Rows(details,"Item2");
                commit=o.Revision;
            }
            else if (diff && o.Area != null)
            {
                if (o.Area is not ("work" or "index" or "conflict")) throw new ArgumentException("Use work, index, conflict or compare.");
                source=source.Where(f=>Str(f,"Area").Equals(o.Area,StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            if (paths.Length>0 && action!="conflict")
                source=source.Where(f=>paths.Any(p=>Matches(f,p))).ToArray();
            if (diff) text="";
            foreach (var f in source.Skip(r.Offset).Take(r.Limit))
            {
                if (!diff) { list.Add(Describe(f)); continue; }
                if (Flag(f,"FolderEntry")) throw new ArgumentException("Refusing a folder diff.");
                if (commit==null) _=CheckedPath(Str(f,"Path"));
                var current=target!=null && Str(target,"Section")=="Versions" && Str(target,"Id")==Head;
                var patch=await Invoke(Local,"Diff",f,current?null:commit,token,current?null:target);
                var raw=Str(patch,"Text");
                if (text!.Length>0 && text.Length+raw.Length>MaxText) break;
                var chunk=raw[..Math.Min(MaxText,raw.Length)];
                text+=chunk+"\n";
                truncated|=Flag(patch,"Truncated") || raw.Length>MaxText;
                list.Add(new { file=Describe(f), binary=Flag(patch,"Binary"), characters=chunk.Length });
            }
            if (r.Offset+list.Count<source.Length) nextOffset=r.Offset+list.Count;
            var porcelain=Str(Seen,"Snapshot").Replace('\0','\n');
            return new { backend="git-manager", gitManagerVersion=git.Version, action, branch=Str(Seen,"Branch"),
                state=State(Seen), panel=project==null?null:git.PanelState(), entire=Entire,
                target=target==null?null:DescribeTarget(target), author, message, format,
                status=action=="status"?porcelain[..Math.Min(MaxText,porcelain.Length)]:null,
                staged=action=="status"?string.Join('\n',staged.Take(50).Select(f=>Str(f,"Path"))):null,
                index=action=="status"?await Index():null, text, truncated=truncated || action=="status" && porcelain.Length>MaxText,
                items=list, r.Offset, nextOffset };
        }
    }
}
