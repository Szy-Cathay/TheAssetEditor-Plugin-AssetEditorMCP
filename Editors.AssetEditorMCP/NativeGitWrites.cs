using System.IO;
using System.Security.Cryptography;
using static AssetEditorMCP.EditorTools.GitManagerBridge;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private sealed partial class NativeGitOperation
    {
        private string? approval, backupPath;
        private bool reloadProject;

        private async Task<string> Index() => DigestPlan(await git.Read(root,token,"ls-files","--stage","-z"));

        private async Task<string> FileHash(string path)
        {
            if (!File.Exists(path)) return "missing";
            await using var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,81920,true);
            return Convert.ToHexString(await SHA256.HashDataAsync(file,token));
        }

        private async Task<object> Initialize()
        {
            if (project != null && (o.Name != null || !Flag(git.Capture(project),"GitExcluded") ||
                !File.Exists(Path.Combine(folder,"aeproject.json"))))
                throw new InvalidOperationException("Use a saved AE folder with .git excluded. Omit name for the project's default branch.");
            var plan = new { r.PackId,o.Repository,action=ActionName,o.Name,backend="git-manager",git.Version,
                settings=project==null?null:await FileHash(CheckedPath("aeproject.json")) };
            var planSha256 = DigestPlan(new { folder,plan,git.Executable });
            if (!r.Confirm) return new { plan,planSha256,applied=false };
            ConfirmPlan(r,planSha256);
            if (project != null) owner.CheckGitProject(project,Panel,true);
            token.ThrowIfCancellationRequested();
            await git.Initialize(folder,project,o.Name,token);
            approval=planSha256;
            return Result(null);
        }

        private object Result(object? changes,bool? synchronized=null) => new
        {
            backend="git-manager",gitManagerVersion=git.Version, action=ActionName,applied=true,planSha256=approval,
            backupPath,reloadProject,panelSynchronized=synchronized,panel=synchronized==true?git.PanelState():null,
            state=changes==null?null:State(changes),
            status=changes==null?null:Str(changes,"Snapshot").Replace('\0','\n')[..Math.Min(MaxText,Str(changes,"Snapshot").Length)]
        };

        public async Task<object> AfterPanelRefresh(object applied)
        {
            // Never suggest a retry of a completed write if the user has since changed projects.
            try
            {
                for (int attempt=0; attempt<3; attempt++)
                {
                    if (attempt==0) await git.Idle(token);
                    else await git.Refresh(token);
                    owner.CheckGitProject(project!,Panel,false);
                    if (Get(Panel,"_local") is not { } current) continue;
                    var actual=await Invoke(current,"Status",token);
                    owner.CheckGitProject(project!,Panel,false);
                    if (!Flag(Panel,"Busy") && Get(Panel,"_changes") is { } visible &&
                        Str(visible,"Snapshot")==Str(actual,"Snapshot") && Str(visible,"MergeHead")==Str(actual,"MergeHead") &&
                        Flag(visible,"InProgress")==Flag(actual,"InProgress"))
                        return Result(actual,true);
                }
            }
            catch (Exception) when (approval!=null) { return Result(null,false); }
            return Result(null,false);
        }

        private object[] Selection(bool undo,bool all)
        {
            var source=undo?staged:Rows(Seen,"Work").Where(f=>Entire || !Flag(f,"Outside")).ToArray();
            var selected=all ? source.Where(f=>undo || Flag(f,"Actionable")).ToArray() :
                paths.Select(p=>source.SingleOrDefault(f=>Matches(f,p)) ??
                    throw new ArgumentException("Choose a visible file from the requested area.")).Distinct().ToArray();
            if (selected.Length==0 || selected.Any(f=>!Flag(f,"Actionable")) || (all && paths.Length>0))
                throw new ArgumentException("Check selected files and scope. Bulk operations do not accept paths.");
            return selected;
        }

        private async Task<object> Modify()
        {
            object? target=null, file=null, edit=null, request=null, author=null;
            object[] selected=[];
            var input=o.Message??"";
            var action=ActionName;
            var undo=action is "unstage" or "unstageAll";
            var panelOnly=action is "setMessage" or "setScope";
            var draft=project==null?"":Str(Panel,"Message");
            var backup=action is "abort" or "ours" or "theirs" or "undoFile" or "editConflict";
            if (project!=null) owner.CheckGitProject(project,Panel,!panelOnly);
            if (panelOnly && project==null) throw new ArgumentException("Panel operations require packId.");
            if (paths.Length!=0 && action is not ("stage" or "unstage" or "restoreOne" or "undoFile" or "ours" or "theirs" or "editConflict" or "resolved"))
                throw new ArgumentException("This operation cannot be limited to paths.");
            if (!panelOnly && Flag(Seen,"Blocked") && action is not ("ours" or "theirs" or "editConflict" or "resolved" or "finish" or "abort"))
                throw new InvalidOperationException("Resolve conflicts or finish the current operation first.");
            switch (action)
            {
                case "setMessage": ArgumentNullException.ThrowIfNull(o.Message); break;
                case "setScope": ArgumentNullException.ThrowIfNull(o.Entire); break;
                case "stage": case "unstage": case "stageVisible": case "unstageAll":
                    selected=Selection(undo,action is "stageVisible" or "unstageAll");
                    break;
                case "commit": case "finish":
                    if (action=="commit" && staged.Length==0) throw new InvalidOperationException("No staged changes.");
                    if (action=="finish" && (Get(Seen,"MergeHead")==null || Flag(Seen,"Unmerged")))
                        throw new InvalidOperationException("Finish requires a resolved merge.");
                    input=o.Message??draft;
                    author=await Identity();
                    if (!Flag(author,"Valid") || string.IsNullOrWhiteSpace(input)) throw new ArgumentException("Supply a valid author and message.");
                    selected=staged;
                    break;
                case "branch": case "tag":
                    input=o.Name??throw new ArgumentException("Supply name.");
                    if (o.Revision!=null || o.SourceTag!=null)
                    {
                        if (action=="tag") throw new ArgumentException("Git Manager tags HEAD only.");
                        target=await VersionTarget();
                    }
                    break;
                case "renameBranch": case "deleteBranch": case "switch": case "merge":
                    target=await Find("Branches",o.Name);
                    if (action=="renameBranch") input=o.NewName??throw new ArgumentException("Supply newName.");
                    if (action=="merge") author=await Identity();
                    if (action is "merge" or "switch") selected=await Compare(target);
                    break;
                case "deleteTag": target=await Find("Tags",o.Name); break;
                case "stash":
                    author=await Identity();
                    selected=files.Where(f=>o.IncludeNew || Str(f,"Code")!="?").ToArray();
                    break;
                case "apply": case "pop": case "drop":
                    target=await Find("Stashes",o.Name);
                    selected=await Compare(target);
                    break;
                case "restoreOne": case "restoreAll":
                    target=await VersionTarget();
                    selected=await Compare(target);
                    if (action=="restoreOne") { file=One(selected); selected=[file]; }
                    break;
                case "undoFile":
                    file=One(files.Where(f=>Str(f,"Area")=="Work" && Str(f,"Code") is "M" or "D" or "T"));
                    selected=[file];
                    break;
                case "abort": selected=files.Where(f=>Str(f,"Code")!="?").ToArray(); break;
                case "ours": case "theirs": case "resolved": case "editConflict":
                    file=One(files.Where(f=>Str(f,"Area")=="Conflict"));
                    selected=[file];
                    if (action=="editConflict")
                    {
                        edit=Call(Local,"OpenConflict",Seen,file)!;
                        edit.GetType().GetProperty("Text")!.SetValue(edit,o.Resolution??throw new ArgumentException("Supply resolution."));
                        if (Flag(edit,"HasMarkers")) throw new ArgumentException("Remove conflict markers first.");
                    }
                    break;
                default: throw new ArgumentException("Unknown local Git action. Use actions to list supported operations.");
            }
            if (GitOperations.TryGetValue(action,out var op))
            {
                if (Flag(Seen,"Initial")) throw new InvalidOperationException("Create an initial commit first.");
                request=git.Make("Request",git.EnumValue("Operation",op),Seen,target,input,file,o.IncludeNew,o.RestoreIndex,author,edit);
                if (Flag(request,"NeedsClean") && files.Any(f=>Str(f,"Code")!="?"))
                    throw new InvalidOperationException("Git Manager requires a clean working tree.");
                if (project!=null && (Flag(request,"WritesFiles") || Flag(request,"Resolving")) && !Flag(git.Capture(project),"GitExcluded"))
                    throw new InvalidOperationException("Exclude .git from this project first.");
            }

            var inputs=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var f in selected)
                foreach (string path in Items(Call(f,"Paths")!).Cast<string>())
                    if (!inputs.ContainsKey(path)) inputs[path]=await FileHash(CheckedPath(path));
            var plan=new { backend="git-manager",git.Version,action,r.PackId,o.Repository,state=State(Seen),
                branch=Str(Seen,"Branch"),index=await Index(),scope=Entire,entire=o.Entire,o.Name,o.NewName,
                target=target==null?null:DescribeTarget(target),input,author,o.IncludeNew,o.RestoreIndex,backup,
                resolutionSha256=o.Resolution==null?null:DigestPlan(o.Resolution),count=selected.Length,
                outside=selected.Count(f=>Flag(f,"Outside")),files=selected.Take(50).Select(Describe),inputsSha256=DigestPlan(inputs) };
            var planSha256=DigestPlan(new { folder,root,git.Executable,o,plan,draft });
            if (!r.Confirm) return new { plan,planSha256,applied=false };
            ConfirmPlan(r,planSha256);
            if (project!=null)
            {
                owner.CheckGitProject(project,Panel,!panelOnly);
                if (draft!=Str(Panel,"Message") || Entire!=plan.scope) throw new InvalidOperationException("Panel changed. Review again.");
            }
            token.ThrowIfCancellationRequested();
            switch (action)
            {
                case "setMessage": Panel.GetType().GetProperty("Message")!.SetValue(Panel,input); break;
                case "setScope": Panel.GetType().GetProperty("Entire")!.SetValue(Panel,o.Entire!.Value); break;
                case "stage": case "unstage": case "stageVisible": case "unstageAll":
                    await Invoke(Local,"Stage",Seen,git.Changes(selected),undo,token);
                    break;
                case "commit":
                    if (project!=null && input==draft)
                    {
                        var review=await Invoke(Panel,"CreateReview");
                        if (Str(review,"Message")!=input || Str(Get(review,"Seen")!,"Snapshot")!=Str(Seen,"Snapshot"))
                            throw new InvalidOperationException("Commit review changed.");
                        review.GetType().GetProperty("Name")!.SetValue(review,Str(author!,"Name"));
                        review.GetType().GetProperty("Email")!.SetValue(review,Str(author!,"Email"));
                        owner.CheckGitProject(project,Panel,true);
                        await Invoke(Panel,"Submit",review);
                    }
                    else await Invoke(Local,"Commit",Seen,input,author,token,false);
                    break;
                default:
                    if (backup) backupPath=git.Backup();
                    await Invoke(Local,"Execute",request,token,backupPath);
                    reloadProject=project!=null && Flag(request!,"WritesFiles") &&
                        inputs.ContainsKey(Path.GetRelativePath(root,Path.Combine(folder,"aeproject.json")).Replace('\\','/'));
                    break;
            }
            approval=planSha256;
            return Result(project==null?await Invoke(Local,"Status",token):null);
        }
    }
}
