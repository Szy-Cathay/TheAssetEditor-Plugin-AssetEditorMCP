using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Shared.Core.Games;
using Shared.Core.PackFiles.Models;
using Shared.Core.Plugins;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // The optional plugin is loaded by AE, not linked or copied into the MCP package.
    // Its model and domain objects are internal. Member names are fixed here and never supplied by a client.
    internal sealed class GitManagerBridge
    {
        private readonly IServiceProvider services;
        private object? panel, process, probe;
        internal object Panel => panel ??= Service("GitPanelModel");
        internal object Process => process ??= Service("IGitProcess");
        internal object Probe => probe ??= Service("ProjectProbe");
        internal readonly string Version;
        private readonly Assembly assembly;
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        internal GitManagerBridge(PluginCatalog catalog, IServiceProvider services)
        {
            var plugin = catalog.Plugins.SingleOrDefault(p => p.Id == "git-manager" && p.Status == PluginStatus.Loaded);
            assembly = plugin?.Assembly ?? throw new InvalidOperationException("Load Git Manager before using local Git.");
            if (assembly.GetName().Name != "Editors.GitManager")
                throw new InvalidOperationException("Unexpected Git Manager assembly.");
            Version = plugin!.Version ?? "";
            this.services = services;
        }

        // Version is diagnostic only. Resolve each service when an operation actually needs it.
        private object Service(string name) => services.GetService(TypeOf(name))
            ?? throw new InvalidOperationException($"Missing Git Manager {name}.");
        private Type TypeOf(string name) => assembly.GetType("Editors.GitManager."+name)
            ?? throw new InvalidOperationException($"Git Manager does not provide {name}.");

        private const BindingFlags StaticMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        internal bool SupportsPackExclusions =>
            assembly.GetType("Editors.GitManager.PackExclusions") is { } exclusions &&
            Supports(exclusions,StaticMembers,"Pending",typeof(string[]),typeof(IPackFileContainer)) &&
            Supports(exclusions,StaticMembers,"Fingerprint",typeof(string),typeof(IPackFileContainer)) &&
            Supports(exclusions,StaticMembers,"Apply",typeof(void),typeof(IPackFileContainer),typeof(string[]),typeof(string)) &&
            assembly.GetType("Editors.GitManager.GitPanelModel") is { } model &&
            Supports(model,Members,"Refresh",typeof(void));

        private static bool Supports(Type type,BindingFlags flags,string name,Type result,params Type[] types) =>
            type.GetMethods(flags).Any(m => m.Name == name && m.ReturnType == result && Compatible(m,types));

        private Type Exclusions()
        {
            if (!SupportsPackExclusions)
                throw new InvalidOperationException("This Git Manager does not expose the Pack exclusion interface.");
            _ = Panel;
            return TypeOf("PackExclusions");
        }

        public string MetadataFingerprint(IPackFileContainer pack, string path)
        {
            var type = Exclusions();
            if (!((string[])Call(type,"Pending",pack)!).Contains(path))
                throw new InvalidOperationException("Choose an unexcluded Git metadata file in this project.");
            return (string)Call(type,"Fingerprint",pack)!;
        }
        public void ExcludeMetadata(IPackFileContainer pack, string path, string expected)
        {
            Call(Exclusions(),"Apply",pack,new[]{path},expected);
            Call(Panel,"Refresh");
        }
        public object EnumValue(string type, string name) => Enum.Parse(TypeOf(type),name);
        // A new overload or trailing optional argument must not disable an existing operation.
        // Resolve once before invoking. Never retry a Git operation after it has started.
        private static bool Compatible(MethodBase method,Type?[] types)
        {
            var parameters = method.GetParameters();
            if (method.ContainsGenericParameters || parameters.Length < types.Length) return false;
            for (var i=0; i<types.Length; i++)
            {
                var expected = parameters[i].ParameterType;
                if (types[i] is { } actual ? !expected.IsAssignableFrom(actual) :
                    expected.IsValueType && Nullable.GetUnderlyingType(expected) == null) return false;
            }
            return parameters.Skip(types.Length).All(p => p.HasDefaultValue);
        }

        private static T Bind<T>(IEnumerable<T> candidates,string name,ref object?[] args) where T:MethodBase
        {
            var types = args.Select(a => a?.GetType()).ToArray();
            var matches = candidates.Where(m => Compatible(m,types))
                .OrderBy(m => m.GetParameters().Length).Take(2).ToArray();
            if (matches.Length == 0) throw new InvalidOperationException($"Missing compatible Git Manager {name}.");
            var parameters = matches[0].GetParameters();
            if (matches.Length > 1 && parameters.Length == matches[1].GetParameters().Length)
                throw new InvalidOperationException($"Ambiguous Git Manager {name}.");
            args = args.Concat(parameters.Skip(args.Length).Select(p => p.DefaultValue)).ToArray();
            return matches[0];
        }

        public object Make(string type, params object?[] args)
        {
            var constructor = Bind(TypeOf(type).GetConstructors(Members),type,ref args);
            return constructor.Invoke(args);
        }
        public Array Changes(IEnumerable<object> files)
        {
            var list = files.ToArray();
            var result = Array.CreateInstance(TypeOf("Change"),list.Length);
            Array.Copy(list,result,list.Length);
            return result;
        }
        public static object? Get(object model, string key)
        {
            var t = model.GetType();
            if (t.GetProperty(key,Members) is { } prop) return prop.GetValue(model);
            if (t.GetField(key,Members) is { } field) return field.GetValue(model);
            throw new MissingMemberException(t.Name,key);
        }
        public static string Str(object model,string key) => Get(model,key)?.ToString() ?? "";
        public static bool Flag(object model,string key) => Get(model,key) is true;
        public static object[] Items(object list) => ((IEnumerable)list).Cast<object>().ToArray();
        public static object[] Rows(object model,string key) => Items(Get(model,key)!);
        public static object? Call(object obj,string method, params object?[] args)
        {
            var t = obj as Type ?? obj.GetType();
            var flags = obj is Type ? StaticMembers : Members;
            var action = Bind(t.GetMethods(flags).Where(m => m.Name == method),t.Name+"."+method,ref args);
            try { return action.Invoke(obj is Type ? null : obj,args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
        public static async Task<object> Invoke(object model,string method,params object?[] args)
        {
            var task = (Task)Call(model,method,args)!;
            await task;
            return task.GetType().GetProperty("Result")?.GetValue(task) ?? task;
        }

        public object Capture(IPackFileContainer pack) => Call(TypeOf("Project"),"Capture",pack)!;
        public string Backup() => (string)Call(TypeOf("LocalGit"),"NewBackup")!;
        public string Executable => Get(Panel,"GitPath") as string ?? throw new InvalidOperationException("Git Manager has not detected Git.");
        public async Task Initialize(string folder, IPackFileContainer? project, string? name, CancellationToken token)
        {
            if (project != null)
            {
                if (name != null) throw new ArgumentException("Git Manager honors init.defaultBranch for AE projects. Omit name.");
                var state = Capture(project);
                await Invoke(TypeOf("LocalGit"),"Initialize",Process,Executable,state,token);
                return;
            }
            // An exchange scratch directory has no aeproject.json. Use the same Git Manager process service
            // for this legacy, non-project entry point. No process is launched by this adapter.
            var branch = name ?? "main";
            if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') || branch.Contains('\0'))
                throw new ArgumentException("Invalid initial branch.");
            string[] args = ["init","--quiet","--initial-branch="+branch];
            var request = Make("GitRequest",args,null,true,32*1024*1024,true);
            var result = await Invoke(Process,"Run",Executable,folder,token,request);
            if ((int)Get(result,"Code")! != 0) throw new InvalidOperationException("Git Manager rejected repository initialization.");
        }

        public async Task<string> Read(string root,CancellationToken token,params string[] args)
        {
            var result = await Invoke(Process,"Read",Executable,root,token,args);
            if ((int)Get(result,"Code")! != 0 || Flag(result,"Truncated"))
                throw new InvalidOperationException("Git Manager could not verify the repository or reference.");
            return Str(result,"Output");
        }
        public async Task Idle(CancellationToken token)
        {
            for (var i=0; i<300 && Flag(Panel,"Busy") && Flag(Panel,"CanRefresh"); i++) await Task.Delay(40,token);
            if (Flag(Panel,"Busy") || Flag(Panel,"_confirming") || Flag(Panel,"_disposed"))
                throw new InvalidOperationException("Git Manager is busy. Recheck the panel.");
        }
        public async Task Refresh(CancellationToken token)
        {
            await Idle(token);
            await Invoke(Panel,"RefreshAsync");
            await Idle(token);
        }
        public object PanelState()
        {
            var result = new[] { "Ready","Busy","CanRefresh","GitTitle","ProjectName","HasProject","Branch","Revision",
                "RemoteInfo","Lfs","Manager","HasWarning","HasRepo","CanInitialize","CanRead","CanWrite","CanStage",
                "CanUnstage","CanCommit","CanHistory","HasOutside","Entire","Clean","ConflictCount","Warning","Notice" }
                .ToDictionary(k=>k,k=>Get(Panel,k));
            result["workCount"] = Rows(Panel,"Work").Length;
            result["stagedCount"] = Rows(Panel,"Staged").Length;
            result["hasDraft"] = Str(Panel,"Message").Length != 0;
            result["backend"] = "git-manager";
            result["gitManagerVersion"] = Version;
            if (Panel.GetType().GetProperty("PendingLfs",Members) is { CanRead:true } pending)
                result["pendingLfs"] = pending.GetValue(Panel);
            if (Panel.GetType().GetProperty("HasPackMetadata",Members) is { CanRead:true } metadata)
                result["hasPackMetadata"] = metadata.GetValue(Panel);
            return result;
        }
        public async Task<object> Perform(Func<Task<object>> operation, CancellationToken token)
        {
            // Perform owns the plugin's busy flag, draft lifecycle and awaited post-write RefreshAsync.
            // Preserve the actual exception because the panel also translates it into a UI warning.
            object? value = null;
            Exception? failure = null;
            Func<Task> body = async () =>
            {
                try { value = await operation(); }
                catch (Exception e) { failure = e; throw; }
            };
            await Invoke(Panel,"Perform",body);
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            if (value == null) throw new InvalidOperationException("Git Manager did not start the operation. Check the project and panel.");
            return value;
        }
    }

    private async Task<object> GitPanelAsync(Request r,CancellationToken token)
    {
        var git = new GitManagerBridge(catalog,services);
        if (r.Rebuild) await git.Refresh(token);
        return git.PanelState();
    }

    private async Task<object> GitActionAsync(Request r,CancellationToken token)
    {
        var o = r.Options!.Value.Deserialize<GitOptions>(Protocol.Json)!;
        if (r.Query is "push" or "fetch" or "pull") return RemoteGitAction(r,o);
        if (o.Remote != null) throw new ArgumentException("No remote option for a local operation.");
        var bridge = new GitManagerBridge(catalog,services);
        if (r.Query == "actions") return GitActionsList(bridge.Version,bridge.SupportsPackExclusions);
        if ((o.Repository == null) == (r.PackId == null)) throw new ArgumentException("Choose one folder project or exchange repository.");
        var project = r.PackId == null ? null : Editable(r.PackId);
        if (project != null && project.ContainerType != PackFileContainerType.SystemFolder)
            throw new ArgumentException("Git requires an editable folder project.");
        var folder = Path.TrimEndingDirectorySeparator(project?.SystemFilePath ?? Paths.Exchange(exchange,o.Repository,false));
        Paths.Local(folder);
        Paths.Local(Path.Combine(folder,".git"));
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Repository directory missing.");
        try
        {
            if (project != null || !GitManagerBridge.Flag(bridge.Panel,"Ready")) await bridge.Refresh(token);
            else await bridge.Idle(token);
            if (project != null) CheckGitProject(project,bridge.Panel,false);
            var op = new NativeGitOperation(this,bridge,r,o,folder,project,token);
            if (!r.Confirm || project == null) return await op.Run();
            var applied = await bridge.Perform(op.Run,token);
            return await op.AfterPanelRefresh(applied);
        }
        catch (Exception e) when (e.GetType().FullName == "Editors.GitManager.GitProblem")
        {
            var message = e.Message.Length > 800 ? e.Message[..800] : e.Message;
            throw new InvalidOperationException($"Git Manager {GitManagerBridge.Str(e,"Key")}: {message}",e);
        }
    }

    private void CheckGitProject(IPackFileContainer project,object panel,bool writing)
    {
        if (!ReferenceEquals(packs.GetEditablePack(),project) || project.IsReadOnly || project.IsCaPackFile ||
            !string.Equals(GitManagerBridge.Str(panel,"ProjectPath"),project.SystemFilePath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Active Git Manager project changed.");
        if (writing && (editors.HasUnsavedChanges() || packs.HasUnsavedChanges(project)))
            throw new InvalidOperationException("Save outstanding editor and project changes first.");
    }
}
