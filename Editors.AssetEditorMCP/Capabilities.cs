using System.IO;
using Shared.Core.Plugins;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    [Flags]
    private enum Grant { Read = 0, Ui = 1, Write = 2, Both = Ui | Write, Exchange = 4 }
    private sealed record Tool(string Name, Grant Requires = Grant.Read);

    // One policy for dispatch and discovery. Unknown operations fail before dispatch.
    private static readonly Dictionary<string, Tool> Tools = new(StringComparer.Ordinal)
    {
        ["session"] = new("ae_session"),
        ["bind"] = new("ae_editor_bind", Grant.Both),
        ["frames"] = new("ae_animation_frames", Grant.Write),
        ["openProject"] = new("ae_open_project", Grant.Both | Grant.Exchange),
        ["projectAction"] = new("ae_project_action", Grant.Both | Grant.Exchange),
        ["nativeList"] = new("ae_native_commands", Grant.Ui),
        ["nativeCall"] = new("ae_native_call", Grant.Both | Grant.Exchange),
        ["packAction"] = new("ae_pack_action", Grant.Both),
        ["selection"] = new("ae_kitbash_selection", Grant.Ui),
        ["arrange"] = new("ae_kitbash_arrange", Grant.Both),
        ["render"] = new("ae_viewport_render", Grant.Ui),
        ["camera"] = new("ae_viewport_camera", Grant.Ui),
        ["controls"] = new("ae_editor_controls", Grant.Ui),
        ["control"] = new("ae_editor_control", Grant.Both),
        ["snapshotTab"] = new("ae_editor_snapshot", Grant.Both),
        ["element"] = new("ae_scene_element", Grant.Both),
        ["superTracks"] = new("ae_superview_tracks", Grant.Both),
        ["viewport"] = new("ae_viewport_capture", Grant.Ui),
        ["meshShader"] = new("ae_kitbash_shader", Grant.Both),
        ["bankObject"] = new("ae_soundbank_object", Grant.Write),
        ["pluginMarket"] = new("ae_plugin_market", Grant.Both | Grant.Exchange),
        ["gitAction"] = new("ae_git_action", Grant.Both | Grant.Exchange),
        ["metaInspect"] = new("ae_meta_inspect"),
        ["metaEdit"] = new("ae_meta_edit", Grant.Write),
        ["meshWeightRows"] = new("ae_kitbash_weight_rows", Grant.Both),
        ["meshWrap"] = new("ae_kitbash_skin_wrap", Grant.Both),
        ["rerig"] = new("ae_model_rerig", Grant.Write),
        ["exchangePrepare"] = new("ae_exchange_prepare", Grant.Write | Grant.Exchange),
        ["animationKeys"] = new("ae_animation_keyframes", Grant.Write),
        ["playMotion"] = new("ae_kitbash_animation", Grant.Ui),
        ["animationExport"] = new("ae_animation_batch_export", Grant.Write | Grant.Exchange),
        ["meshSurface"] = new("ae_kitbash_surface", Grant.Both),
        ["glbRigExport"] = new("ae_gltf_export_rigged", Grant.Write | Grant.Exchange),
        ["glbRigImport"] = new("ae_gltf_import_rigged", Grant.Write | Grant.Exchange),
        ["rigStructure"] = new("ae_skeleton_rebuild", Grant.Write),
        ["meshObjects"] = new("ae_kitbash_objects", Grant.Both),
        ["textureBc"] = new("ae_texture_compress", Grant.Write),
        ["dataRead"] = new("ae_data_inspect"),
        ["dataEdit"] = new("ae_data_edit", Grant.Write),
        ["scenePlayback"] = new("ae_scene_playback", Grant.Ui),
        ["scenePreview"] = new("ae_scene_preview"),
        ["bankTrace"] = new("ae_soundbank_trace"),
        ["bankEvent"] = new("ae_soundbank_event", Grant.Write),
        ["bankRaw"] = new("ae_soundbank_extract_raw", Grant.Write),
        ["audioPlay"] = new("ae_audio_play", Grant.Ui),
        ["pluginPlan"] = new("ae_plugin_configure", Grant.Both),
        ["gitPanel"] = new("ae_git_status", Grant.Ui),
        ["fileReport"] = new("ae_pack_report"),
        ["meshPin"] = new("ae_kitbash_pin", Grant.Both),
        ["status"] = new("ae_status"),
        ["capabilities"] = new("ae_get_capabilities"),
        ["packs"] = new("ae_list_packs"),
        ["plugins"] = new("ae_list_plugins"),
        ["resolve"] = new("ae_resolve_asset"),
        ["search"] = new("ae_search_assets"),
        ["info"] = new("ae_asset_info"),
        ["inspect"] = new("ae_inspect_asset"),
        ["workflowIndex"] = new("ae_workflow_inspect"),
        ["workflowRun"] = new("ae_workflow_run", Grant.Write),
        ["workflowBuild"] = new("ae_workflow_build", Grant.Write | Grant.Exchange),
        ["audioInfo"] = new("ae_audio_inspect"),
        ["audioConvert"] = new("ae_audio_convert", Grant.Write),
        ["bankInfo"] = new("ae_soundbank_inspect"),
        ["bankExtract"] = new("ae_soundbank_extract", Grant.Write),
        ["bmdInfo"] = new("ae_bmd_inspect"),
        ["bmdMove"] = new("ae_bmd_move", Grant.Write),
        ["cscInfo"] = new("ae_csc_inspect"),
        ["cscEdit"] = new("ae_csc_edit", Grant.Write),
        ["vfxInfo"] = new("ae_vfx_inspect"),
        ["vfxEdit"] = new("ae_vfx_edit", Grant.Write),
        ["retarget"] = new("ae_animation_retarget", Grant.Write),
        ["rider"] = new("ae_animation_rider", Grant.Write),
        ["rigInspect"] = new("ae_skeleton_inspect"),
        ["rigEdit"] = new("ae_skeleton_edit", Grant.Write),
        ["skin"] = new("ae_kitbash_skin"),
        ["meshWeights"] = new("ae_kitbash_set_weights", Grant.Both),
        ["animSample"] = new("ae_animation_sample"),
        ["animTrim"] = new("ae_animation_trim", Grant.Write),
        ["animEntries"] = new("ae_animpack_entries"),
        ["animEdit"] = new("ae_animpack_edit", Grant.Write),
        ["glbInspect"] = new("ae_gltf_inspect", Grant.Exchange),
        ["glbExport"] = new("ae_gltf_export", Grant.Write | Grant.Exchange),
        ["glbImport"] = new("ae_gltf_import", Grant.Write | Grant.Exchange),
        ["vmdTree"] = new("ae_vmd_tree"),
        ["vmdComposition"] = new("ae_vmd_composition"),
        ["vmdIssues"] = new("ae_vmd_issues"),
        ["vmdPreview"] = new("ae_vmd_preview"),
        ["texturePreview"] = new("ae_texture_preview"),
        ["textureConvert"] = new("ae_texture_convert", Grant.Write),
        ["vmdSaveComposition"] = new("ae_vmd_save_composition", Grant.Write),
        ["vmdEdit"] = new("ae_vmd_edit", Grant.Write),
        ["text"] = new("ae_read_text"),
        ["bytes"] = new("ae_read_bytes"),
        ["editors"] = new("ae_list_editors"),
        ["editorCapabilities"] = new("ae_editor_capabilities"),
        ["tabs"] = new("ae_list_tabs"),
        ["editorState"] = new("ae_editor_state"),
        ["scene"] = new("ae_kitbash_scene"),
        ["dependencies"] = new("ae_check_model_dependencies"),
        ["preview"] = new("ae_kitbash_preview"),
        ["meshLods"] = new("ae_kitbash_generate_lods", Grant.Both),
        ["meshSelect"] = new("ae_kitbash_select", Grant.Ui),
        ["geometry"] = new("ae_kitbash_geometry"),
        ["meshVertices"] = new("ae_kitbash_edit_vertices", Grant.Both),
        ["meshFaces"] = new("ae_kitbash_edit_faces", Grant.Both),
        ["meshTransform"] = new("ae_kitbash_transform", Grant.Both),
        ["meshCopy"] = new("ae_kitbash_copy", Grant.Both),
        ["meshMerge"] = new("ae_kitbash_merge", Grant.Both),
        ["material"] = new("ae_kitbash_material"),
        ["meshMaterial"] = new("ae_kitbash_set_material", Grant.Both),
        ["meshSync"] = new("ae_kitbash_sync_material", Grant.Both),
        ["saveModel"] = new("ae_kitbash_save_model", Grant.Both),
        ["meshUndo"] = new("ae_kitbash_undo", Grant.Both),
        ["meshRedo"] = new("ae_kitbash_redo", Grant.Both),
        ["openEditor"] = new("ae_open_editor", Grant.Ui),
        ["closeTab"] = new("ae_close_tab", Grant.Ui),
        ["open"] = new("ae_open_asset", Grant.Ui),
        ["select"] = new("ae_select_tab", Grant.Ui),
        ["importTab"] = new("ae_import_into_tab", Grant.Both),
        ["create"] = new("ae_create_pack", Grant.Write),
        ["load"] = new("ae_load_pack", Grant.Ui | Grant.Exchange),
        ["replace"] = new("ae_replace_text", Grant.Write),
        ["write"] = new("ae_write_text", Grant.Write),
        ["copy"] = new("ae_copy_asset", Grant.Write),
        ["projectCopy"] = new("ae_project_copy", Grant.Write),
        ["projectVerify"] = new("ae_project_verify"),
        ["import"] = new("ae_import_asset", Grant.Write | Grant.Exchange),
        ["export"] = new("ae_export_asset", Grant.Write | Grant.Exchange),
        ["save"] = new("ae_save_pack", Grant.Write)
    };

    private Grant Granted => (ui ? Grant.Ui : Grant.Read) | (writes ? Grant.Write : Grant.Read)
        | (current.Exchange ? Grant.Exchange : Grant.Read);

    private void Authorize(string operation)
    {
        if (operation == null || !Tools.TryGetValue(operation, out var tool))
            throw new InvalidDataException("Unknown AssetEditor tool.");
        var missing = tool.Requires & ~Granted;
        if (missing.HasFlag(Grant.Ui))
            throw new InvalidOperationException(current.Name != null
                ? "UI access is disabled. Check both the client and global permissions in AssetEditor."
                : "Enable UI access in AssetEditor or start AE with ASSETEDITOR_MCP_ALLOW_UI=1.");
        if (missing.HasFlag(Grant.Write))
            throw new InvalidOperationException(current.Name != null
                ? "Read-only session. Check both the client and global write permissions in AssetEditor."
                : "Read-only session. Enable write access in AssetEditor or start AE with ASSETEDITOR_MCP_ALLOW_WRITE=1.");
        if (missing.HasFlag(Grant.Exchange))
            throw new UnauthorizedAccessException("This client does not have exchange folder access.");
    }

    private object Capabilities()
    {
        var registrations = database.GetEditorInfos();
        var granted = Granted;
        return new
        {
            allowUi = ui, allowWrite = writes, allowExchange = current.Exchange,
            exchangeConfigured = !string.IsNullOrWhiteSpace(exchange),
            vfxPluginLoaded = BuiltinAssembly(VfxPlugin) != null,
            cscPluginLoaded = BuiltinAssembly(CscPlugin) != null,
            gltfPluginLoaded = NativeGltf.Available(catalog),
            retargetPluginLoaded = BuiltinAssembly(RemapPlugin) != null, riderPluginLoaded = BuiltinAssembly(RiderPlugin) != null,
            transport = new { connectionSlots = Listener.Slots, serializedEditorCalls = true, sessionReservations = true, instanceRole = Listener.Role, maxFrameBytes = Protocol.MaxFrame },
            directPackEditing = settings.CurrentSettings.EnableDirectPackEditing,
            tools = Tools.Values.Select(t => new
            {
                t.Name, requiresUi = t.Requires.HasFlag(Grant.Ui), requiresWrite = t.Requires.HasFlag(Grant.Write),
                requiresExchange = t.Requires.HasFlag(Grant.Exchange), permitted = granted.HasFlag(t.Requires)
            }).ToArray(),
            editorCount = registrations.Count,
            opensWithoutFile = registrations.Where(OpensWithoutFile).Select(e => e.Id.Value).ToArray(),
            opensWithFile = registrations.Where(OpensWithFile).Select(e => e.Id.Value).ToArray(),
            acceptsImports = registrations.Where(AcceptsImports).Select(e => e.Id.Value).ToArray()
        };
    }

    private EditorInfo Editor(string? id) => database.GetEditorInfos().Find(e => e.Id.Value == id)
        ?? throw new ArgumentException("Unknown editorId. Use ae_list_editors.");

    private EditorInfo? Registration(IEditorInterface tab) =>
        database.GetEditorInfos().Find(e => e.ViewModel == tab.GetType());

    private PluginRecord? Owner(EditorInfo info) =>
        catalog.Plugins.FirstOrDefault(p => p.Status == PluginStatus.Loaded && p.Editors.Contains(info));

    private bool OpensWithoutFile(EditorInfo info) => info.ShowInToolsMenu && Owner(info)?.Source == PluginSource.BuiltIn;
    private static bool OpensWithFile(EditorInfo info) =>
        info.Extensions.Count != 0 && typeof(IFileEditor).IsAssignableFrom(info.ViewModel);
    private static bool AcceptsImports(EditorInfo info) => typeof(IAcceptsImportedFile).IsAssignableFrom(info.ViewModel);
    private static bool TracksChanges(EditorInfo info) => typeof(ISaveableEditor).IsAssignableFrom(info.ViewModel);

    private object DescribeEditor(EditorInfo info) => new
    {
        editorId = info.Id.Value, info.DisplayName, localizedName = localization.GetEditorName(info),
        info.Extensions, info.FolderRules, info.ShowInToolsMenu, menuSection = info.ShowInToolsMenu ? info.ToolsMenuSection : null,
        pluginId = Owner(info)?.Id, opensWithoutFile = OpensWithoutFile(info), opensWithFile = OpensWithFile(info),
        tracksChanges = TracksChanges(info), acceptsImports = AcceptsImports(info),
        fileTracking = typeof(IMultiFileEditor).IsAssignableFrom(info.ViewModel) ? "multiple"
            : typeof(IFileEditor).IsAssignableFrom(info.ViewModel) ? "single"
            : typeof(IHasOpenFiles).IsAssignableFrom(info.ViewModel) ? "other" : "none"
    };

    private object EditorCapabilities(EditorInfo info)
    {
        var tabTools = new List<string> { "ae_editor_state", "ae_select_tab", "ae_editor_controls", "ae_editor_control", "ae_native_commands", "ae_native_call" };
        if (SnapshotFormat(info.Id.Value) != null) tabTools.Add("ae_editor_snapshot");
        if (info.Id.Value is "BMD_Editor" or "Csc_Editor") tabTools.Add("ae_scene_element");
        if (HasSlots(info.Id.Value)) tabTools.Add("ae_editor_bind");
        if (HasCamera(info.Id.Value)) tabTools.AddRange(["ae_viewport_camera","ae_viewport_render"]);
        tabTools.Add("ae_close_tab");
        if (info.Id.Value is "Csc_Editor" or "Vfx_Editor" or "SuperView_Editor")
            tabTools.Add("ae_scene_playback");
        if (info.Id.Value is "Csc_Editor" or "Vfx_Editor" or "SuperView_Editor" or "BMD_Editor" or "Kitbash_Editor")
            tabTools.AddRange(["ae_scene_preview", "ae_viewport_capture"]);
        if (info.Id.Value == "SuperView_Editor") tabTools.Add("ae_superview_tracks");
        if (AcceptsImports(info))
            tabTools.Add("ae_import_into_tab");
        if (info.Id.Value == "Kitbash_Editor")
        {
            tabTools.AddRange(Tools.Values.Select(t => t.Name).Where(n => n.StartsWith("ae_kitbash_", StringComparison.Ordinal)));
            tabTools.Add("ae_vmd_preview");
        }
        return new
        {
            editor = DescribeEditor(info), tabTools,
            canOpenWithoutFile = ui && OpensWithoutFile(info),
            canOpenWithFile = ui && OpensWithFile(info),
            canRequestImport = ui && writes && AcceptsImports(info),
            openTabIds = editors.GetAllEditors().Where(t => t.GetType() == info.ViewModel).Select(Id).ToArray()
        };
    }
}
