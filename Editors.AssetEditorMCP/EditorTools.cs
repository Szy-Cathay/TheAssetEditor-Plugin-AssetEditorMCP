using System.IO;
using System.Runtime.CompilerServices;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.SceneNodes;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Utility;
using Shared.Core.Plugins;
using Shared.Core.Services;
using Shared.Core.Settings;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools(IPackFileService packs, ApplicationSettingsService settings,
    IEditorManager editors, IEditorDatabase database, IScopeRepository scopes, PluginCatalog catalog,
    LocalizationManager localization, CallHistory history, IServiceProvider services)
{
    // Read the live AE settings on the dispatcher. Clients cannot change their own permissions.
    private readonly McpSettings.Session session = new();
    private McpSettings Access => settings.GetPluginSettings<McpSettings>("asset-editor-mcp");

    // Do not keep closed editors or unloaded packs alive.
    private readonly ConditionalWeakTable<object, string> ids = new();
    private string Id(object value) => ids.GetValue(value, _ => Guid.NewGuid().ToString("N"));

    private object Dispatch(Request r) => r.Tool switch
    {
        "openProject" or "projectAction" => ProjectAction(r),
        "nativeList" => NativeCommands(r),
        "nativeCall" => NativeCall(r),
        "packAction" => PackAction(r),
        "selection" => MeshSelection(r),
        "arrange" => EditMeshes(r),
        "render" => RenderControl(r),
        "camera" => CameraControl(r),
        "bind" => BindScene(r),
        "frames" => Frames(r),
        "controls" => ControlList(r),
        "control" => ControlEdit(r),
        "snapshotTab" => SnapshotTab(r),
        "element" => SceneElement(r),
        "superTracks" => SuperTracks(r),
        "viewport" => Viewport(r),
        "meshShader" => EditMeshes(r),
        "bankObject" => BankObject(r),
        "pluginMarket" => Market(r),
        "metaInspect" => ReadMeta(r),
        "metaEdit" => ReadMeta(r),
        "meshWeightRows" => EditMeshes(r),
        "meshWrap" => EditMeshes(r),
        "rerig" => Rerig(r),
        "exchangePrepare" => PrepareExchange(r),
        "animationKeys" => AnimationKeys(r),
        "playMotion" => PlayMotion(r),
        "animationExport" => AnimationExportBatch(r),
        "meshSurface" => EditMeshes(r),
        "glbRigExport" => Gltf(r),
        "glbRigImport" => Gltf(r),
        "rigStructure" => RigStructure(r),
        "meshObjects" => EditMeshes(r),
        "textureBc" => TextureBc(r),
        "dataRead" => StructuredData(r),
        "dataEdit" => StructuredData(r),
        "scenePlayback" => ScenePlayback(r),
        "scenePreview" => ScenePreview(r),
        "bankTrace" => TraceBanks(r),
        "bankEvent" => BankEvent(r),
        "bankRaw" => SoundBank(r),
        "audioPlay" => PlayAudio(r),
        "pluginPlan" => ConfigurePlugin(r),
        "fileReport" => PackReport(r),
        "meshPin" => EditMeshes(r),
        "status" => Status(),
        "capabilities" => Capabilities(),
        "packs" => new { packs = packs.GetActiveGamePackFileContainers().Select(PackInfo).ToArray() },
        "plugins" => new { plugins = catalog.Plugins.Select(p => new { p.Id, p.Name, p.Version, status = p.Status.ToString(),
            source = p.Source.ToString(), editorIds = p.Editors.Select(e => e.Id.Value).ToArray(), p.HasSettingsPage,
            menuItems = p.MenuItems.Select(m => new { m.Menu, m.LanguageKey }).ToArray() }).ToArray() },
        "resolve" => Resolve(r),
        "search" => Search(r),
        "info" => Info(r),
        "inspect" => Inspector.Read(FileInPack(r)),
        "workflowIndex" => WorkflowPage(r),
        "workflowRun" => RunWorkflow(r),
        "workflowBuild" => BuildWorkflow(r),
        "audioInfo" => AudioAsset(r),
        "audioConvert" => AudioAsset(r),
        "bankInfo" => SoundBank(r),
        "bankExtract" => SoundBank(r),
        "bmdInfo" => BmdScene(r),
        "bmdMove" => BmdScene(r),
        "cscInfo" => CompositeScene(r),
        "cscEdit" => CompositeScene(r),
        "vfxInfo" => Vfx(r),
        "vfxEdit" => Vfx(r),
        "retarget" => TransferMotion(r),
        "rider" => TransferMotion(r),
        "rigInspect" => InspectRig(r),
        "rigEdit" => EditRig(r),
        "skin" => InspectSkin(r),
        "meshWeights" => EditMeshes(r),
        "animSample" => SampleAnimation(r),
        "animTrim" => TrimAnimation(r),
        "animEntries" => AnimationEntries(r),
        "animEdit" => EditAnimationPack(r),
        "glbExport" or "glbInspect" or "glbImport" => Gltf(r),
        "projectCopy" => CopyProject(r),
        "projectVerify" => VerifyProject(r),
        "texturePreview" => PreviewTexture(r),
        "textureConvert" => ConvertTexture(r),
        "vmdTree" => VariantTree(r),
        "vmdComposition" => DescribeVariant(r),
        "vmdIssues" => DescribeVariantIssues(r),
        "vmdPreview" => PreviewVariant(r),
        "vmdEdit" => EditVariant(r),
        "vmdSaveComposition" => SaveVariantComposition(r),
        "dependencies" => CheckDependencies(r),
        "text" => AssetData.Text(FileInPack(r), r.Offset, r.Limit),
        "bytes" => AssetData.Bytes(FileInPack(r), r.Offset, r.Limit),
        "editors" => new { editors = database.GetEditorInfos().Select(DescribeEditor).ToArray() },
        "editorCapabilities" => EditorCapabilities(Editor(r.EditorId)),
        "editorState" => EditorState(r),
        "tabs" => new { tabs = editors.GetAllEditors().Select(TabInfo).ToArray() },
        "scene" => Scene(r),
        "preview" => Preview(r),
        "material" => InspectMaterial(r),
        "geometry" => InspectGeometry(r),
        "meshSelect" or "meshTransform" or "meshCopy" or "meshMerge" or "meshUndo" or "meshRedo"
            or "meshMaterial" or "meshLods" or "meshSync" or "meshVertices" or "meshFaces" => EditMeshes(r),
        "saveModel" => SaveModel(r),
        "openEditor" => OpenEditor(r),
        "closeTab" => CloseTab(r),
        "load" => Load(r),
        "open" => Open(r),
        "select" => Select(r),
        "importTab" => ImportTab(r),
        "create" => Create(r),
        "write" or "replace" or "import" or "copy" => Write(r),
        "export" => Export(r),
        "save" => Save(r),
        _ => throw new InvalidDataException("Unknown AssetEditor tool.")
    };

    private object Status() => new
    {
        processId = Environment.ProcessId, instanceRole = Listener.Role,
        pluginVersion = typeof(Plugin).Assembly.GetName().Version!.ToString(3),
        assetEditorVersion = catalog.Plugins.FirstOrDefault(p => p.Source == PluginSource.BuiltIn)?.Version,
        game = settings.CurrentSettings.CurrentGame.ToString(),
        allowWrite = writes, allowUi = ui, allowExchange = current.Exchange, exchangeFolder = exchange,
        accessSource = current.Source, clientName = current.Name,
        directPackEditing = settings.CurrentSettings.EnableDirectPackEditing,
        editablePackId = packs.GetEditablePack() is { } p ? Id(p) : null,
        unsavedEditorChanges = editors.HasUnsavedChanges(),
        activePacks = packs.GetActiveGamePackFileContainers().Count,
        tabs = editors.GetAllEditors().Count, maxAssetBytes = AssetData.MaxSize
    };

    private IPackFileContainer Pack(string? id) =>
        packs.GetActiveGamePackFileContainers().FirstOrDefault(p => Id(p) == id)
        ?? throw new InvalidDataException("Unknown or inactive packId. Refresh ae_list_packs.");

    private object Resolve(Request request)
    {
        var path = Paths.Asset(request.Path);
        var active = packs.FindFile(path);
        var source = active == null ? null : packs.GetPackFileContainer(active);
        var copies = packs.GetActiveGamePackFileContainers().Where(p => p.ContainsFile(path))
            .Select(p => new { packId = Id(p), p.Name, selectedByAE = p == source }).ToArray();
        return new { path, found = active != null, packId = source == null ? null : Id(source), copies };
    }

    private object Load(Request r)
    {
        var path = Paths.Exchange(exchange, r.FileName, false);
        if (!path.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new FileNotFoundException("Expected an existing .pack in the exchange folder.");
        if (packs.IsPackFileLoaded(path))
            throw new InvalidOperationException("Pack already loaded. Use ae_list_packs.");
        if (!packs.GetActiveGamePackFileContainers().Any(p => p.IsCaPackFile))
            throw new InvalidOperationException("Load the current game's files in AE first.");
        var loader = scopes.GetRequiredServiceRootScope<IPackFileContainerLoader>();
        var reference = loader.CreateFromPackFile(PackFileContainerType.Normal, path, loadAsReadOnly: true);
        return PackInfo(packs.AddContainer(reference) ?? throw new IOException("AssetEditor rejected this pack."));
    }

    private object PackInfo(IPackFileContainer p) => new
    {
        packId = Id(p), p.Name, type = p.ContainerType.ToString(), game = p.PackFileSettings.Game.ToString(),
        files = p.GetFileCount(), p.IsCaPackFile, p.IsReadOnly, selected = packs.GetEditablePack() == p,
        systemFilePath = current.Exchange ? p.SystemFilePath : null,
        writesImmediately = p.ContainerType == PackFileContainerType.SystemFolder,
        pendingPackChanges = !p.IsReadOnly && packs.HasUnsavedChanges(p)
    };

    private PackFile FileInPack(Request r)
    {
        var pack = Pack(r.PackId);
        var path = Paths.Asset(r.Path);
        var file = pack.FindFile(path) ?? throw new FileNotFoundException("Asset not found in the selected pack.");
        if (pack.ContainerType == PackFileContainerType.SystemFolder)
            Paths.CheckProject(pack, path, file);
        return file;
    }

    private object Search(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 200)
            throw new ArgumentException("Use offset >= 0 and limit 1-200.");
        var query = r.Query?.Trim() ?? "";
        var suffix = r.Extension?.Trim() ?? "";
        if (query.Length > 255 || suffix.Length > 100 || query.IndexOfAny(['/', '\\']) >= 0)
            throw new ArgumentException("Use a filename fragment, without directories.");
        if (suffix.Length > 0 && !suffix.StartsWith('.'))
            suffix = "." + suffix;
        List<IPackFileContainer> targets = r.PackId == null ? packs.GetActiveGamePackFileContainers() : [Pack(r.PackId)];
        var items = new List<object>();
        var skipped = 0;
        foreach (var pack in targets)
        {
            // AE's database provider materializes every match. Avoid unfiltered game-wide queries.
            if ((pack.IsCaPackFile || pack.ContainerType == PackFileContainerType.Database)
                && query.Count(char.IsLetterOrDigit) < 3)
                throw new ArgumentException("For game packs use at least three letters or digits in the filename query.");
            foreach (var (path, file) in pack.SearchFiles(query, suffix == "" ? null : [suffix]))
            {
                if (!file.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    !path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || skipped++ < r.Offset)
                    continue;
                if (items.Count == r.Limit)
                    return new { items, nextOffset = r.Offset + items.Count };
                items.Add(new { packId = Id(pack), path, bytes = AssetData.Size(file) });
            }
        }
        return new { items, nextOffset = (int?)null };
    }

    private object Info(Request r)
    {
        var file = FileInPack(r);
        return new
        {
            r.PackId, path = Paths.Asset(r.Path), file.Name, bytes = AssetData.Size(file),
            storedBytes = file.DataSource.Size, compression = file.DataSource.CompressionFormat.ToString(),
            sha256 = AssetData.CanRead(file) ? AssetData.Hash(AssetData.Read(file)) : null,
            editorIds = Candidates(file).Select(e => e.Id.Value).ToArray()
        };
    }

    // Mirror EditorDatabase's longest-suffix rule before CreateFromFile, avoiding a modal chooser.
    private List<EditorInfo> Candidates(PackFile file)
    {
        var full = packs.GetFullPath(file);
        var matches = database.GetEditorInfos()
            .Where(e => e.FolderRules.Count == 0 || e.FolderRules.Any(rule => full.Contains(rule, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(e => e.Extensions.Where(x => full.EndsWith(x.Extension, StringComparison.OrdinalIgnoreCase))
                .Select(x => (Editor: e, Length: x.Extension.Length, x.Priority))).ToList();
        if (matches.Count == 0)
            return [];
        var longest = matches.Max(m => m.Length);
        return matches.Where(m => m.Length == longest).OrderByDescending(m => m.Priority)
            .Select(m => m.Editor).Distinct().ToList();
    }

    private IEditorInterface Tab(string? id) =>
        editors.GetAllEditors().FirstOrDefault(t => Id(t) == id)
        ?? throw new InvalidDataException("Tab no longer open. Refresh ae_list_tabs.");

    private object TabInfo(IEditorInterface tab) => new
    {
        tabId = Id(tab), tab.DisplayName, editorId = Registration(tab)?.Id.Value,
        selected = editors.GetAllEditors().IndexOf(tab) == editors.GetCurrentEditor(),
        tracksChanges = tab is ISaveableEditor,
        modified = tab is ISaveableEditor { HasUnsavedChanges: true },
        acceptsImports = tab is IAcceptsImportedFile,
        files = (tab as IHasOpenFiles)?.OpenFiles.Select(f => new
        {
            packId = packs.GetPackFileContainer(f) is { } p ? Id(p) : null, path = packs.TryGetFullPath(f)
        }).ToArray()
    };

    private object Open(Request r)
    {
        var file = FileInPack(r);
        var candidates = Candidates(file);
        if (candidates.Count == 0)
            throw new InvalidOperationException("No registered editor for this asset.");
        var editor = r.EditorId == null && candidates.Count == 1 ? candidates[0]
            : candidates.Find(e => e.Id.Value == r.EditorId)
            ?? throw new ArgumentException("Specify editorId from: " + string.Join(", ", candidates.Select(e => e.Id.Value)));
        return OpenTab(r, () => editors.CreateFromFile(file, editor.Id));
    }

    private object Select(Request r)
    {
        var tab = Tab(r.TabId);
        editors.SetEditorAsCurrent(tab);
        return TabInfo(tab);
    }

    private object ImportTab(Request r)
    {
        var tab = Tab(r.TabId);
        var file = FileInPack(r);
        if (tab is not IAcceptsImportedFile target || !target.CanImport(file))
            throw new InvalidOperationException("Selected tab cannot import this asset.");
        var references = ReferenceGroup(tab);
        var before = references?.Children.Count;
        target.Import(file);
        if (references != null && references.Children.Count <= before)
            throw new InvalidOperationException("Kitbash did not add a reference. Check model dependencies and the AE log.");
        return TabInfo(tab);
    }

    private SceneManager? Kitbash(IEditorInterface tab) =>
        database.GetEditorInfos().Any(e => e.ViewModel == tab.GetType() && e.Id.Value == "Kitbash_Editor")
            ? scopes.GetRequiredService<SceneManager>(tab) : null;

    private GroupNode? ReferenceGroup(IEditorInterface tab) => Kitbash(tab)?.GetNodeByName<GroupNode>(SpecialNodes.ReferenceMeshs);

    private object Scene(Request request)
    {
        if (request.Offset < 0 || request.Limit is < 1 or > 200)
            throw new ArgumentException("Use offset >= 0 and limit 1-200.");
        var tab = Tab(request.TabId);
        var scene = Kitbash(tab) ?? throw new ArgumentException("Expected an open Kitbash tab.");
        var selection = scopes.GetRequiredService<SelectionManager>(tab).GetState();
        var selected = selection.SelectedObjects().OfType<Rmv2MeshNode>().ToHashSet();
        var references = ReferenceGroup(tab);
        var nodes = scene.GetEnumeratorConditional(_ => true).Skip(request.Offset).Take(request.Limit + 1).ToList();
        var items = nodes.Take(request.Limit).Select(n => new
        {
            nodeId = Id(n), parentId = n.Parent == null ? null : Id(n.Parent), n.Name, type = n.GetType().Name,
            n.IsEditable, n.IsVisible, visibleInScene = Ancestors(n).All(x => x.IsVisible), children = n.Children.Count,
            mesh = n is Rmv2MeshNode m ? new { vertices = m.Geometry.VertexCount(), indices = m.Geometry.GetIndexCount(),
                pivot = Values(m.PivotPoint), selected = selected.Contains(m), m.IsSelectable, reference = Ancestors(m).Any(a => a == references),
                lod = Ancestors(m).OfType<Rmv2LodNode>().FirstOrDefault()?.LodValue,
                localMin = Values(m.Geometry.BoundingBox.Min), localMax = Values(m.Geometry.BoundingBox.Max),
                vertexFormat = m.Geometry.VertexFormat.ToString(), m.Geometry.SkeletonName,
                m.AttachmentPointName, material = m.RmvMaterial.MaterialId.ToString() } : null
        }).ToArray();
        return new { request.TabId, referenceCount = references?.Children.Count ?? 0, selectionMode = selection.Mode.ToString(), items,
            nextOffset = nodes.Count > request.Limit ? request.Offset + request.Limit : (int?)null };
    }
}
