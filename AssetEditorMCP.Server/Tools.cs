using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetEditorMCP;

internal static partial class Tools
{
    [McpServerTool(Name = "ae_session", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Manage this MCP connection. list discovers AE processes without opening a project. select with instanceId from list previews a switch, confirm=true applies it unless PID-pinned. refresh reloads the installed tool catalog and asks the client to list tools again. locks inspects reservations. reserve or release with confirm=true protects a tabId, an editable packId or the entire editor (omit both). Reserve expires after 15-600 seconds or client exit. Release before switching. Never reuse pack/tab IDs across instances.")]
    public static Task<CallToolResult> Session(CancellationToken ct, string action = "list",
        string? instanceId = null, string? packId = null, string? tabId = null, int seconds = 120, bool confirm = false) =>
        action is "locks" or "reserve" or "release"
            ? Bridge.Call(new("session", Query: action, PackId: packId, TabId: tabId, Limit: seconds, Confirm: confirm), ct)
            : Bridge.Manage(action, instanceId, confirm, ct);

    [McpServerTool(Name = "ae_status", ReadOnly = true, OpenWorld = false)]
    [Description("Return connected AssetEditor process, game, plugin version, permissions and unsaved state.")]
    public static Task<CallToolResult> Status(CancellationToken ct) => Bridge.Call(new("status"), ct);

    [McpServerTool(Name = "ae_get_capabilities", ReadOnly = true, OpenWorld = false)]
    [Description("Discover this AE instance's permissions, tool groups and registered editor IDs by entry point. Permission does not guarantee that a particular asset, tab or project is ready. Check ae_editor_capabilities and ae_editor_state for details.")]
    public static Task<CallToolResult> Capabilities(CancellationToken ct) => Bridge.Call(new("capabilities"), ct);

    [McpServerTool(Name = "ae_list_packs", ReadOnly = true, OpenWorld = false)]
    [Description("List active game packs with stable session IDs, type, file count and editing state.")]
    public static Task<CallToolResult> Packs(CancellationToken ct) => Bridge.Call(new("packs"), ct);

    [McpServerTool(Name = "ae_list_plugins", ReadOnly = true, OpenWorld = false)]
    [Description("List AssetEditor plugins, load status, registered editors, settings pages and menu registrations. Menu names are informational only.")]
    public static Task<CallToolResult> Plugins(CancellationToken ct) => Bridge.Call(new("plugins"), ct);

    [McpServerTool(Name = "ae_resolve_asset", ReadOnly = true, OpenWorld = false)]
    [Description("Look up an exact relative asset path across active packs. Find the winning pack and all copies in load order.")]
    public static Task<CallToolResult> Resolve(string path, CancellationToken ct) => Bridge.Call(new("resolve", Path: path), ct);

    [McpServerTool(Name = "ae_search_assets", ReadOnly = true, OpenWorld = false)]
    [Description("Search filenames by literal substring in one or all active packs. Optional extension suffix, e.g. .wsmodel. Offset starts at 0, limit 1-200. Narrow searches for large game packs.")]
    public static Task<CallToolResult> Search(CancellationToken ct, string query = "", string? packId = null,
        string? extension = null, int offset = 0, int limit = 50) =>
        Bridge.Call(new("search", packId, Query: query, Extension: extension, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_asset_info", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect one pack entry, supported editor IDs, size, compression and SHA-256 when within the read limit.")]
    public static Task<CallToolResult> Info(string packId, string path, CancellationToken ct) =>
        Bridge.Call(new("info", packId, path), ct);

    [McpServerTool(Name = "ae_inspect_asset", ReadOnly = true, OpenWorld = false)]
    [Description("Use AssetEditor format readers for .rigid_model_v2 LODs, .anim header, .variantmeshdefinition slots, .wsmodel geometry/materials or .xml.material texture references.")]
    public static Task<CallToolResult> Inspect(string packId, string path, CancellationToken ct) =>
        Bridge.Call(new("inspect", packId, path), ct);

    [McpServerTool(Name = "ae_workflow_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Inventory a loaded non-game project, with sorted receipt and model dependency checks. Page files with offset and limit (1-128). Pass returned snapshot for subsequent pages of the same review. Omit for a fresh scan. For large builds use the complete manifestSha256. Review blockers and unchecked files before ae_workflow_build. Does not include unsaved editor tabs.")]
    public static Task<CallToolResult> WorkflowInspect(string packId, CancellationToken ct, int offset = 0, int limit = 128, string? snapshot = null) =>
        Bridge.Call(new("workflowIndex", PackId: packId, Offset: offset, Limit: limit, SourceSha256: snapshot), ct);

    [McpServerTool(Name = "ae_workflow_run", Destructive = false, OpenWorld = false)]
    [Description("Stage one or more steps in memory for one editable targetPackId. Each step specifies tool, packId, path, sourceSha256, targetPath and options (only operation-specific parameters). Supported: ae_vfx_edit, ae_bmd_move, ae_csc_edit, ae_audio_convert, ae_soundbank_extract, ae_animation_trim, ae_texture_convert, ae_copy_asset, ae_soundbank_extract_raw, ae_soundbank_event, ae_texture_compress, ae_meta_edit, ae_data_edit, ae_animation_keyframes, and link_csc {index,scenePath} referencing another CSC output. Sources must exist before the run. No overwrite. Review canApply, steps and receipt then repeat with confirm=true and expectedSha256=planSha256. Folder writes are immediate. On interruption verify receipt, replan with resumeSha256=manifestSha256. Does not save a pack.")]
    public static Task<CallToolResult> WorkflowRun(string targetPackId, WorkflowStep[] steps, CancellationToken ct,
        string? resumeSha256 = null, bool confirm = false, string? expectedSha256 = null, int offset = 0, int limit = 128) =>
        Bridge.Call(new("workflowRun", Offset: offset, Limit: limit, TargetPackId: targetPackId, Steps: steps, SourceSha256: resumeSha256,
            Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_workflow_build", Destructive = false, OpenWorld = false)]
    [Description("Build the entire active mod pack or folder into a NEW .pack in the exchange folder. For an existing pack, builds a detached copy without saving the original. Requires either complete receipt or manifestSha256 from ae_workflow_inspect, clean tabs and model checks. Only after reviewing unresolved references set allowDependencyIssues=true to package unchanged content with warnings. Review plan, then repeat with confirm=true and expectedSha256=planSha256. Reopens the saved pack read-only for hash verification. Never publishes.")]
    public static Task<CallToolResult> WorkflowBuild(string packId, string fileName, CancellationToken ct, ReceiptFile[]? receipt = null, string? manifestSha256 = null, bool allowDependencyIssues = false,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("workflowBuild", PackId: packId, SourceSha256: manifestSha256, AllowDependencyIssues: allowDependencyIssues, Receipt: receipt, FileName: fileName,
            Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_audio_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Decode a PCM16 WAV or Wwise V132 Vorbis WEM using AE. Returns sample rate, channels, frame count, seconds, peak, RMS and 32 time bins of normalized peaks. Mono/stereo <=60 seconds. No playback.")]
    public static Task<CallToolResult> AudioInspect(string packId, string path, CancellationToken ct) =>
        Bridge.Call(new("audioInfo", packId, path), ct);

    [McpServerTool(Name = "ae_audio_convert", Destructive = false, OpenWorld = false)]
    [Description("Render a WAV/WEM to a NEW .wav (PCM16) or .wem (lossy Vorbis V132). Optional decoded sample frame range [startFrame,endFrame), gainDb -60 to +12. No resampling. Does not copy cues or loop metadata. Review plan then repeat with confirm=true, expectedSha256=planSha256. Folder projects write immediately.")]
    public static Task<CallToolResult> AudioConvert(string packId, string path, string sourceSha256, string targetPackId, string targetPath,
        CancellationToken ct, int startFrame = 0, int? endFrame = null, float gainDb = 0, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("audioConvert", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath,
            Confirm: confirm, ExpectedSha256: expectedSha256, Audio: new(startFrame, endFrame, gainDb)), ct);

    [McpServerTool(Name = "ae_soundbank_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Index an AE .bnk sound bank. Page HIRC objects and embedded media (DIDX) with optional exact numeric id. Offset >= 0, limit 1-100. Embedded media can be partial. Does not play or edit events.")]
    public static Task<CallToolResult> BankInspect(string packId, string path, CancellationToken ct, uint? id = null, int offset = 0, int limit = 50) =>
        Bridge.Call(new("bankInfo", packId, path, Offset: offset, Limit: limit, Audio: new(Id: id)), ct);

    [McpServerTool(Name = "ae_soundbank_extract", Destructive = false, OpenWorld = false)]
    [Description("Extract a unique, complete V132 WEM by embedded media id from ae_soundbank_inspect to a NEW .wem. Keeps original encoded bytes. Review plan then repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately.")]
    public static Task<CallToolResult> BankExtract(string packId, string path, uint id, string sourceSha256, string targetPackId,
        string targetPath, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("bankExtract", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath,
            Confirm: confirm, ExpectedSha256: expectedSha256, Audio: new(Id: id)), ct);

    [McpServerTool(Name = "ae_bmd_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("List supported objects in a FASTBIN0 .bmd prefab or AE battle-map BMD .bin. Optional exact kind: prop, prefab, vfx, csc, pointLight, spotLight, sound. Index is zero-based inside kind. Sounds are read-only. Offset >= 0 and limit 1-100.")]
    public static Task<CallToolResult> BmdInspect(string packId, string path, CancellationToken ct,
        string? kind = null, int offset = 0, int limit = 50) =>
        Bridge.Call(new("bmdInfo", packId, path, Query: kind, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_bmd_move", Destructive = false, OpenWorld = false)]
    [Description("Set one movable BMD object's absolute stored position [x,y,z] by kind, index and sourceSha256 from ae_bmd_inspect. Keeps rotation/scale. New same-format target only. Inspect plan, then repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately.")]
    public static Task<CallToolResult> BmdMove(string packId, string path, string sourceSha256, string kind, int index,
        float[] position, string targetPackId, string targetPath, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("bmdMove", packId, path, Query: kind, Offset: index, Translation: position, SourceSha256: sourceSha256,
            TargetPackId: targetPackId, TargetPath: targetPath, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_csc_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Use AE's built-in CSC editor to read a .csc scene header and page its elements including nested elements, parent IDs, asset paths and timing. Offset >= 0 and limit 1-100.")]
    public static Task<CallToolResult> CscInspect(string packId, string path, CancellationToken ct, int offset = 0, int limit = 50) =>
        Bridge.Call(new("cscInfo", packId, path, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_csc_edit", Destructive = false, OpenWorld = false)]
    [Description("Set positive duration and/or focusPoint [x,y,z] from ae_csc_inspect in a NEW .csc. Does not retime tracks or move elements. Review plan, then repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately.")]
    public static Task<CallToolResult> CscEdit(string packId, string path, string sourceSha256, string targetPackId, string targetPath,
        CancellationToken ct, float? duration = null, float[]? focusPoint = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("cscEdit", packId, path, Duration: duration, Translation: focusPoint, SourceSha256: sourceSha256,
            TargetPackId: targetPackId, TargetPath: targetPath, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_vfx_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect a vfx/*.xml effect using AE's VFX editor. Use section emitters or effect_render_stacks, quality tier 0-2 and optional exact component id. Pages effective properties, inherited tier and editable numericFields (value/min/max). Offset starts at zero, limit 1-100.")]
    public static Task<CallToolResult> VfxInspect(string packId, string path, CancellationToken ct, string section = "emitters",
        int tier = 0, string? id = null, int offset = 0, int limit = 50) =>
        Bridge.Call(new("vfxInfo", packId, path, Offset: offset, Limit: limit, Vfx: new(section, tier, id)), ct);

    [McpServerTool(Name = "ae_vfx_edit", Destructive = false, OpenWorld = false)]
    [Description("Set one existing numeric value, min or max from ae_vfx_inspect. Creates a NEW vfx/*.xml. By default only the requested quality tier changes. linked=true also changes tiers sharing the old text value. Inspect before/after for tiers 0,1,2, then repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately.")]
    public static Task<CallToolResult> VfxEdit(string packId, string path, string sourceSha256, string id, string property,
        float value, string targetPackId, string targetPath, CancellationToken ct, string section = "emitters",
        int tier = 0, string field = "value", bool linked = false, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("vfxEdit", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId,
            TargetPath: targetPath, Confirm: confirm, ExpectedSha256: expectedSha256,
            Vfx: new(section, tier, id, property, field, value, linked)), ct);

    [McpServerTool(Name = "ae_animation_retarget", Destructive = false, OpenWorld = false)]
    [Description("Use AE's built-in retargeter to transfer a loaded v7/v8 motion to another skeleton. The source bind rig resolves from animations/skeletons/<name>.anim. Map matching names, optionally override with links [{target,source}] of bone names. Requires a mapped root. Review mapping, unmapped bones and relativeScale before repeating with confirm=true, expectedSha256=planSha256. Only new .anim files. Folder projects write immediately.")]
    public static Task<CallToolResult> AnimationRetarget(string packId, string path, string skeletonPackId, string skeletonPath,
        string targetPackId, string targetPath, CancellationToken ct, BoneLink[]? links = null, bool relativeScale = true,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("retarget", packId, path, TargetPackId: targetPackId, TargetPath: targetPath,
            Transfer: new(skeletonPackId, skeletonPath, Links: links, RelativeScale: relativeScale),
            Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_animation_rider", Destructive = false, OpenWorld = false)]
    [Description("Convert a WH3 rider .anim using AE's built-in rider converter. Supply the matching mount motion, the mount tech skeleton and attachment bone name. The two bind rigs resolve from active animations/skeletons. direction is attached or synchronized (desired output). Review plan then repeat with confirm=true and expectedSha256=planSha256. Creates a NEW rider .anim only. Does not modify slot assignments. Folder projects write immediately.")]
    public static Task<CallToolResult> AnimationRider(string packId, string path, string mountPackId, string mountPath,
        string techPackId, string techPath, string attachBone, string direction, string targetPackId, string targetPath,
        CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("rider", packId, path, TargetPackId: targetPackId, TargetPath: targetPath,
            Transfer: new(techPackId, techPath, mountPackId, mountPath, attachBone, direction),
            Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_skeleton_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Read a bind skeleton .anim, hierarchy, local transforms and world joint positions. Optionally check a .bone_inv_trans_mats file in the same pack. Page bones with offset and limit 1-128.")]
    public static Task<CallToolResult> SkeletonInspect(string packId, string path, CancellationToken ct,
        string? inversePath = null, int offset = 0, int limit = 64) =>
        Bridge.Call(new("rigInspect", packId, path, Offset: offset, Limit: limit, Rig: new(InversePath: inversePath)), ct);

    [McpServerTool(Name = "ae_skeleton_edit", Destructive = false, OpenWorld = false)]
    [Description("Offset one bind bone by a local XYZ vector in a v7/v8 skeleton. Use the sourceSha256 from inspection. Creates a new .anim and sibling .bone_inv_trans_mats. Target filename stem is the new skeleton name. Does not rebind existing meshes or motions. Review receipt and plan, then repeat with confirm=true and expectedSha256=planSha256. Folder writes are immediate. After interruption verify receipt and replan to fill missing outputs only.")]
    public static Task<CallToolResult> SkeletonEdit(string packId, string path, string sourceSha256, int boneId,
        float[] translation, string targetPackId, string targetPath, CancellationToken ct,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("rigEdit", packId, path, SourceSha256: sourceSha256, Translation: translation,
            TargetPackId: targetPackId, TargetPath: targetPath, Rig: new(BoneId: boneId), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_skin", ReadOnly = true, OpenWorld = false)]
    [Description("Summarize a weighted editable Kitbash mesh. Inspect skeleton indices, per-bone influence counts, normalization and invalid vertex IDs. Use the sourceSha256 for ae_kitbash_set_weights and ae_kitbash_geometry for individual vertices.")]
    public static Task<CallToolResult> KitbashSkin(string tabId, string nodeId, CancellationToken ct) =>
        Bridge.Call(new("skin", TabId: tabId, NodeIds: [nodeId]), ct);

    [McpServerTool(Name = "ae_kitbash_set_weights", Destructive = true, OpenWorld = false)]
    [Description("Replace influences on selected vertices of one editable weighted mesh in the active Kitbash tab. Supply sourceSha256, distinct boneIndices and matching positive weights. Normalizes to byte precision. Review plan and repeat with confirm=true and expectedSha256=planSha256. Returns an undoId. Does not save files.")]
    public static Task<CallToolResult> KitbashSetWeights(string tabId, string nodeId, string sourceSha256, int[] vertexIds,
        int[] boneIndices, float[] weights, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshWeights", TabId: tabId, NodeIds: [nodeId], SourceSha256: sourceSha256,
            Rig: new(VertexIds: vertexIds, BoneIndices: boneIndices, Weights: weights), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_animation_sample", ReadOnly = true, OpenWorld = false)]
    [Description("Read a .anim clip, duration, parts, hierarchy and local XYZ translations and XYZW rotations. By default frame is global and zero-based. Set part >= 0 to sample relative to that part. Missing channels are omitted. Page bones with offset and limit (1-128).")]
    public static Task<CallToolResult> AnimationSample(string packId, string path, CancellationToken ct,
        int part = -1, int frame = 0, int offset = 0, int limit = 64) =>
        Bridge.Call(new("animSample", packId, path, Frame: frame, Offset: offset, Limit: limit, Part: part), ct);

    [McpServerTool(Name = "ae_animation_trim", Destructive = false, OpenWorld = false)]
    [Description("Save an inclusive global range of zero-based frames from a dynamic clip to a NEW .anim. Keep at least two frames per retained part. Preserves packing, tracks and frame rate. External events are unchanged. Review plan then repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately.")]
    public static Task<CallToolResult> AnimationTrim(string packId, string path, int firstFrame, int lastFrame,
        string targetPackId, string targetPath, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("animTrim", packId, path, Frame: firstFrame, LastFrame: lastFrame, TargetPackId: targetPackId,
            TargetPath: targetPath, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_animpack_entries", ReadOnly = true, OpenWorld = false)]
    [Description("List the inner files of a loaded .animpack with stable zero-based indices for this sourceSha256. Optional literal query in entry names. Offset pages matching items, limit 1-100. Entries are opaque binary data.")]
    public static Task<CallToolResult> AnimpackEntries(string packId, string path, CancellationToken ct,
        string query = "", int offset = 0, int limit = 50) =>
        Bridge.Call(new("animEntries", packId, path, Query: query, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_animpack_edit", Destructive = false, OpenWorld = false)]
    [Description("Use sourceSha256 and index from ae_animpack_entries. extract creates a NEW pack asset with the same extension. rename (newName is an internal path with the same extension), remove or replace creates a NEW .animpack preserving all other raw files. For replace supply replacementPackId and replacementPath for a loaded asset with matching extension. Does not validate inner file semantics. Review plan, repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately.")]
    public static Task<CallToolResult> AnimpackEdit(string packId, string path, string sourceSha256, int index,
        string action, string targetPackId, string targetPath, CancellationToken ct, string? replacementPackId = null,
        string? replacementPath = null, string? newName = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("animEdit", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId,
            TargetPath: targetPath, Entry: new(index, action, replacementPackId, replacementPath, newName), Confirm: confirm,
            ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_project_copy", Destructive = false, OpenWorld = false)]
    [Description("Plan pack assets (offset, limit 1-256 page the report, full plan applies) [{packId,path,targetPath?}] for the active editable targetPackId. Deduplicates matching destinations, skips identical existing files and never replaces a different file. includeDependencies requires unchanged model paths and expands non-game references. Other mod dependencies require includeExternal. Check canApply, items and overrides, then repeat with confirm=true and expectedSha256=planSha256. Check state and each receipt page. If interrupted verify with ae_project_verify, replan with resumeSha256=manifestSha256 and confirm the new plan. Requires writes. Folder projects write immediately. Does not save a pack.")]
    public static Task<CallToolResult> ProjectCopy(string targetPackId, ProjectFile[] files, CancellationToken ct,
        bool includeDependencies = false, bool includeExternal = false, string? resumeSha256 = null,
        bool confirm = false, string? expectedSha256 = null, int offset = 0, int limit = 128) =>
        Bridge.Call(new("projectCopy", TargetPackId: targetPackId, Project: new(files, includeDependencies, includeExternal),
            SourceSha256: resumeSha256, Confirm: confirm, ExpectedSha256: expectedSha256, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_project_verify", ReadOnly = true, OpenWorld = false)]
    [Description("Verify the receipt [{path,sha256}] from ae_project_copy in any one loaded packId, including a reloaded pack. Reports matching, changed, missing and excluded entries without modifying files or requiring exchange access. Only listed paths are checked.")]
    public static Task<CallToolResult> ProjectVerify(string packId, ReceiptFile[] receipt, CancellationToken ct, int offset = 0, int limit = 128) =>
        Bridge.Call(new("projectVerify", PackId: packId, Receipt: receipt, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_gltf_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Validate a self-contained static binary glTF 2.0 (.glb) in the exchange folder. Returns file SHA-256 and scene statistics. No external URIs, skins, animations, morphs or compressed geometry. Requires exchange access and AE's built-in glTF plugin.")]
    public static Task<CallToolResult> GltfInspect(string fileName, CancellationToken ct) =>
        Bridge.Call(new("glbInspect", FileName: fileName), ct);

    [McpServerTool(Name = "ae_gltf_export", Destructive = false, OpenWorld = false)]
    [Description("Export saved LOD 0 of a .rigid_model_v2 or .wsmodel in a loaded pack as a NEW self-contained binary glTF .glb in the exchange folder. Static geometry, normals, tangents and primary UV only. Skinned sources use bind pose without weights. No game materials, textures, animation or unsaved tab changes. Requires write and exchange access. Review plan, then repeat with confirm=true and expectedSha256=planSha256.")]
    public static Task<CallToolResult> GltfExport(string packId, string path, string fileName, CancellationToken ct,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("glbExport", packId, path, FileName: fileName, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_gltf_import", Destructive = false, OpenWorld = false)]
    [Description("Build a NEW static single-LOD .rigid_model_v2 in the active editable pack from a self-contained .glb in the exchange folder. Imports default scene geometry and transforms using AE's mesh builder, no material or animation conversion. Requires write and exchange access. Review plan, then repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately. Does not save a pack.")]
    public static Task<CallToolResult> GltfImport(string fileName, string targetPackId, string targetPath, CancellationToken ct,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("glbImport", FileName: fileName, TargetPackId: targetPackId, TargetPath: targetPath,
            Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_vmd_tree", ReadOnly = true, OpenWorld = false)]
    [Description("Read a .variantmeshdefinition as a flat tree with parentId, nested slots, candidates, attachments and probability. Node numbers are local to the returned sourceSha256. Referenced VMDs have their own trees. Limit 1-100.")]
    public static Task<CallToolResult> VariantTree(string packId, string path, CancellationToken ct, int offset = 0, int limit = 50) =>
        Bridge.Call(new("vmdTree", packId, path, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_vmd_composition", ReadOnly = true, OpenWorld = false)]
    [Description("Resolve VMD slots, model and geometry pack origins, failed candidates and fallbacks. First usable inline mesh, then references. Pass choices [{slotKey,candidateNodeId}] from the returned items to override individual occurrences including nested files. Keep parent choices when selecting a child. Root-file candidateNodeIds still require sourceSha256. No edits or tab. Use ae_vmd_issues for diagnostic traces. Limit 1-100.")]
    public static Task<CallToolResult> VariantComposition(string packId, string path, CancellationToken ct,
        int[]? candidateNodeIds = null, string? sourceSha256 = null, int offset = 0, int limit = 50, VariantChoice[]? choices = null) =>
        Bridge.Call(new("vmdComposition", packId, path, Offset: offset, Limit: limit,
            CandidateNodeIds: candidateNodeIds, SourceSha256: sourceSha256, Choices: choices), ct);

    [McpServerTool(Name = "ae_vmd_issues", ReadOnly = true, OpenWorld = false)]
    [Description("Trace missing or invalid resources from a VMD through nested slots to models, materials and textures. Includes failed attempts before fallback. Pass the same choices as ae_vmd_composition, even for a candidate that could not render. Limit 1-50. Set findMatches=true (limit up to 10) for same-filename suggestions from loaded packs, without replacing anything. To check all alternatives use ae_check_model_dependencies.")]
    public static Task<CallToolResult> VariantIssues(string packId, string path, CancellationToken ct,
        VariantChoice[]? choices = null, int[]? candidateNodeIds = null, string? sourceSha256 = null,
        bool findMatches = false, int offset = 0, int limit = 10) =>
        Bridge.Call(new("vmdIssues", packId, path, Offset: offset, Limit: limit, Choices: choices,
            CandidateNodeIds: candidateNodeIds, SourceSha256: sourceSha256, FindMatches: findMatches), ct);

    [McpServerTool(Name = "ae_texture_preview", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect a 2D DDS or PNG in a loaded pack, without opening an editor. Returns the top mip as PNG plus source dimensions, format, mip count and sourceSha256. size is the maximum edge 32-768, never upscale. channel: rgba, rgb, red, green, blue or alpha. No material-specific processing.")]
    public static Task<CallToolResult> TexturePreview(string packId, string path, CancellationToken ct,
        int size = 512, string channel = "rgba") =>
        Bridge.Call(new("texturePreview", packId, path, Texture: new(size, channel)), ct);

    [McpServerTool(Name = "ae_texture_convert", Destructive = false, OpenWorld = false)]
    [Description("Convert a pack DDS to a NEW 8-bit PNG or PNG to a NEW uncompressed BGRA8 DDS. Top mip only, no BC compression, no automatic game texture or normal map adjustments. Requires write access to the active editable targetPackId. Inspect output format and bytes. Repeat with confirm=true and expectedSha256=planSha256. Folder projects write immediately. Does not save a pack.")]
    public static Task<CallToolResult> TextureConvert(string packId, string path, string targetPackId, string targetPath,
        CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("textureConvert", packId, path, TargetPackId: targetPackId, TargetPath: targetPath, Confirm: confirm,
            ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_vmd_preview", ReadOnly = true, OpenWorld = false)]
    [Description("Render a saved VMD composition to PNG on a Kitbash tab without changing the tab or camera. Same choices [{slotKey,candidateNodeId}], candidateNodeIds and sourceSha256 as ae_vmd_composition. Supply a matching .anim animationPath and optional zero-based frame or omit for bind pose. lod starts at 0, shorter models use their last level. Check composition.warnings and composition.issueCount. " + PreviewHelp)]
    public static Task<CallToolResult> VariantPreview(string packId, string path, string tabId, CancellationToken ct,
        int[]? candidateNodeIds = null, string? sourceSha256 = null, int size = 512, float yaw = 15,
        float pitch = 5, float[]? center = null, float? distance = null, int lod = 0, string? animationPath = null, int? frame = null,
        VariantChoice[]? choices = null, bool multiView = false, Guid? compareTo = null) =>
        Bridge.Call(new("vmdPreview", packId, path, TabId: tabId, SourceSha256: sourceSha256, CandidateNodeIds: candidateNodeIds,
            Preview: new(size, yaw, pitch, false, center, distance, lod, multiView, compareTo), AnimationPath: animationPath, Frame: frame, Choices: choices), ct);

    [McpServerTool(Name = "ae_vmd_save_composition", Destructive = false, OpenWorld = false)]
    [Description("Save the chosen VMD appearance as NEW variant definitions. Use packId, path, sourceSha256 and the same choices as ae_vmd_composition. Keeps one candidate per nonempty slot, including defaults and hidden slots. Copies each nested VMD occurrence separately, retaining model and texture references. Review files, canWrite and dependencies before repeating with confirm=true and expectedSha256=planSha256. Requires write access to the selected targetPackId. Folder projects write immediately. Does not save the pack.")]
    public static Task<CallToolResult> SaveVariantComposition(string packId, string path, string sourceSha256, string targetPackId,
        string targetPath, CancellationToken ct, VariantChoice[]? choices = null, int[]? candidateNodeIds = null,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("vmdSaveComposition", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId,
            TargetPath: targetPath, Choices: choices, CandidateNodeIds: candidateNodeIds, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_vmd_edit", Destructive = false, OpenWorld = false)]
    [Description("Edit a VMD copy at a NEW targetPath in the selected pack. Supply sourceSha256 and original nodeId values from ae_vmd_tree. Each change uses action set, remove (subtree), addSlot (on a mesh, name required, optionally model or definition), addMesh (on a slot, model required) or addReference (on a slot, definition required). set accepts model/imposterModel/decalDiffuse/decalNormal on meshes, name/attachPoint/probability on slots or definition on references. Review changes and dependencies, then repeat with confirm=true and expectedSha256=planSha256. Requires write access. No pack save.")]
    public static Task<CallToolResult> EditVariant(string packId, string path, string sourceSha256, string targetPackId,
        string targetPath, VariantEdit[] changes, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("vmdEdit", packId, path, TargetPackId: targetPackId, TargetPath: targetPath, SourceSha256: sourceSha256,
            Changes: changes, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_read_text", ReadOnly = true, OpenWorld = false)]
    [Description("Read UTF-8 text from the pack, including its SHA-256. Offset and limit in UTF-16 code units, limit up to 65536. This excludes unsaved tab edits.")]
    public static Task<CallToolResult> ReadText(string packId, string path, CancellationToken ct, int offset = 0, int limit = 8192) =>
        Bridge.Call(new("text", packId, path, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_read_bytes", ReadOnly = true, OpenWorld = false)]
    [Description("Read a base64 slice from a decoded pack entry. Offset in bytes, limit 1-65536.")]
    public static Task<CallToolResult> ReadBytes(string packId, string path, CancellationToken ct, int offset = 0, int limit = 4096) =>
        Bridge.Call(new("bytes", packId, path, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_list_editors", ReadOnly = true, OpenWorld = false)]
    [Description("Discover editor IDs, owning plugins, extensions, folder rules and import interfaces. Use ae_asset_info to check eligible editors for a specific file. Registration alone does not guarantee editing support.")]
    public static Task<CallToolResult> Editors(CancellationToken ct) => Bridge.Call(new("editors"), ct);

    [McpServerTool(Name = "ae_editor_capabilities", ReadOnly = true, OpenWorld = false)]
    [Description("Check one editorId from ae_list_editors. Returns its plugin, file and Tools menu entry points, change tracking, import interface and supported tab tools. Does not create a tab.")]
    public static Task<CallToolResult> EditorCapabilities(string editorId, CancellationToken ct) =>
        Bridge.Call(new("editorCapabilities", EditorId: editorId), ct);

    [McpServerTool(Name = "ae_list_tabs", ReadOnly = true, OpenWorld = false)]
    [Description("List open tabs, their files, the selected tab, import capability and unsaved state.")]
    public static Task<CallToolResult> Tabs(CancellationToken ct) => Bridge.Call(new("tabs"), ct);

    [McpServerTool(Name = "ae_editor_state", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect an open tab's files, selection, change tracking, session ownership and close eligibility. Optionally supply both packId and path to check AE's CanImport without importing. Does not select the tab.")]
    public static Task<CallToolResult> EditorState(string tabId, CancellationToken ct, string? packId = null, string? path = null) =>
        Bridge.Call(new("editorState", packId, path, TabId: tabId), ct);

    [McpServerTool(Name = "ae_kitbash_scene", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect Kitbash. Returns mesh nodeIds, LOD, reference status, selection, effective visibility and local bounds. Use current nodeIds for edits. Limit 1-200.")]
    public static Task<CallToolResult> Scene(string tabId, CancellationToken ct, int offset = 0, int limit = 100) =>
        Bridge.Call(new("scene", TabId: tabId, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_check_model_dependencies", ReadOnly = true, OpenWorld = false)]
    [Description("Check a saved .variantmeshdefinition, .wsmodel, .rigid_model_v2 or .xml.material. Trace all nested VMD alternatives, geometry, LOD/part bindings and textures. Reports cycles, external packs, ignored, shadowed, invalid and missing references. ready requires only local and game assets. issuesOnly filters the page, not counts. Limit 1-100.")]
    public static Task<CallToolResult> Dependencies(string packId, string path, CancellationToken ct,
        bool issuesOnly = false, int offset = 0, int limit = 50) =>
        Bridge.Call(new("dependencies", packId, path, IssuesOnly: issuesOnly, Offset: offset, Limit: limit), ct);

    private const string PreviewHelp = "Size 128-768. Yaw and pitch in degrees. multiView=true returns one 2x2 PNG (even total size 256-768) at yaw offsets 0/90/180/270 in reading order. Check views[].framing.outsideFrame. To measure RGB changes set compareTo to a recent previewId in this session and tab, repeat size, multiView, yaw, pitch and omit center and distance to reuse that camera.";

    [McpServerTool(Name = "ae_kitbash_preview", ReadOnly = true, OpenWorld = false)]
    [Description("Render a Kitbash PNG without moving the viewport camera. Defaults to auto-framing. includeReferences=false shows the editable model alone. Optional zero-based lod renders that editable level in isolation, even if hidden, excluding all references. " + PreviewHelp)]
    public static Task<CallToolResult> Preview(string tabId, CancellationToken ct, int size = 512, float yaw = 15,
        float pitch = 5, bool includeReferences = true, float[]? center = null, float? distance = null, int? lod = null,
        bool multiView = false, Guid? compareTo = null) =>
        Bridge.Call(new("preview", TabId: tabId, Preview: new(size, yaw, pitch, includeReferences, center, distance, lod, multiView, compareTo)), ct);

    [McpServerTool(Name = "ae_kitbash_generate_lods", Destructive = true, OpenWorld = false)]
    [Description("Plan lower LODs from explicit editable LOD 0 nodeIds. Default appends reduced copies of NEW parts to existing levels, matching authored density when possible. rebuild=true replaces all lower meshes and requires every LOD 0 mesh ID. Single-level models require all meshes and default to 4 levels. Optional ratios are decreasing fractions of LOD 0 triangles per lower level, e.g. [0.75,0.45,0.3]. Review plan, repeat with confirm=true for one undoable edit. Requires UI and writes. Preview each lod, then save separately.")]
    public static Task<CallToolResult> GenerateLods(string tabId, string[] nodeIds, CancellationToken ct,
        float[]? ratios = null, bool rebuild = false, bool confirm = false) =>
        Bridge.Call(new("meshLods", TabId: tabId, NodeIds: nodeIds, Ratios: ratios, Rebuild: rebuild, Confirm: confirm), ct);

    [McpServerTool(Name = "ae_kitbash_select", Destructive = false, OpenWorld = false)]
    [Description("Replace Kitbash object selection in the active tab with editable mesh nodeIds, or [] to clear. Requires UI access. Edits always target explicit IDs.")]
    public static Task<CallToolResult> SelectMeshes(string tabId, string[] nodeIds, CancellationToken ct) =>
        Bridge.Call(new("meshSelect", TabId: tabId, NodeIds: nodeIds), ct);

    [McpServerTool(Name = "ae_kitbash_geometry", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect one mesh from ae_kitbash_scene. element is vertices (local and posed world positions, UVs, normals, bone weights) or faces (3 vertex IDs, local centroid and area). Zero-based offset, limit 1-200. Alternatively supply 1-200 distinct ids. IDs are valid only for this nodeId and sourceSha256. Does not select or edit.")]
    public static Task<CallToolResult> Geometry(string tabId, string nodeId, CancellationToken ct,
        string element = "vertices", int offset = 0, int limit = 50, int[]? ids = null) =>
        Bridge.Call(new("geometry", TabId: tabId, NodeIds: [nodeId], Offset: offset, Limit: limit, Geometry: new(element, ids)), ct);

    [McpServerTool(Name = "ae_kitbash_edit_vertices", Destructive = true, OpenWorld = false)]
    [Description("Move specific vertices of one editable mesh in the active Kitbash tab by translation [x,y,z] in local bind space and/or uvOffset [u,v] on the primary UV. Preserves authored normals, tangents and weights. Use distinct vertexIds and sourceSha256 from ae_kitbash_geometry. Review affected faces, then repeat with confirm=true and expectedSha256=planSha256. One undoable edit. Requires UI and writes. No save.")]
    public static Task<CallToolResult> EditVertices(string tabId, string nodeId, int[] vertexIds, string sourceSha256,
        CancellationToken ct, float[]? translation = null, float[]? uvOffset = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshVertices", TabId: tabId, NodeIds: [nodeId], SourceSha256: sourceSha256, Translation: translation,
            Geometry: new("vertices", vertexIds, uvOffset), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_edit_faces", Destructive = true, OpenWorld = false)]
    [Description("Edit one mesh in the active Kitbash tab. action copy duplicates the chosen triangles as a new sibling, split separates them from the remainder, remove keeps only the remainder. Use distinct zero-based faceIds and sourceSha256 from ae_kitbash_geometry. Cannot leave an empty mesh. Review counts, then repeat with confirm=true and expectedSha256=planSha256. Use returned nodeIds and re-query geometry after edits. Requires UI and writes. Undoable, no save.")]
    public static Task<CallToolResult> EditFaces(string tabId, string nodeId, int[] faceIds, string action, string sourceSha256,
        CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshFaces", TabId: tabId, NodeIds: [nodeId], SourceSha256: sourceSha256,
            Geometry: new(action, faceIds), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_transform", Destructive = true, OpenWorld = false)]
    [Description("Transform editable meshes in the active Kitbash tab as one undoable edit. Use [x,y,z] vectors. Apply positive scale factors, X then Y then Z rotationDegrees around the world pivot (defaults to combined bounds center), then translation in AE world units. Only named mesh nodes change, not other LODs. Requires UI and writes. Does not save.")]
    public static Task<CallToolResult> Transform(string tabId, string[] nodeIds, CancellationToken ct,
        float[]? translation = null, float[]? rotationDegrees = null, float[]? scale = null, float[]? pivot = null) =>
        Bridge.Call(new("meshTransform", TabId: tabId, NodeIds: nodeIds, Translation: translation,
            RotationDegrees: rotationDegrees, Scale: scale, Pivot: pivot), ct);

    [McpServerTool(Name = "ae_kitbash_copy", Destructive = false, OpenWorld = false)]
    [Description("Copy meshes from compatible references or the editable model into an existing editable LOD of the active Kitbash tab. Returns new editable nodeIds. Originals remain in place. Preview without references to inspect the result. Requires UI and writes. Undoable, no save.")]
    public static Task<CallToolResult> CopyMeshes(string tabId, string[] nodeIds, CancellationToken ct, int lod = 0) =>
        Bridge.Call(new("meshCopy", TabId: tabId, NodeIds: nodeIds, Lod: lod), ct);

    [McpServerTool(Name = "ae_kitbash_merge", Destructive = true, OpenWorld = false)]
    [Description("Combine at least two compatible editable sibling meshes into one in the active Kitbash tab. Requires matching material, vertex format, attachment and LOD, confirm=true, UI and writes. Returns replacement nodeId and undoId. No save.")]
    public static Task<CallToolResult> MergeMeshes(string tabId, string[] nodeIds, bool confirm, CancellationToken ct) =>
        Bridge.Call(new("meshMerge", TabId: tabId, NodeIds: nodeIds, Confirm: confirm), ct);

    [McpServerTool(Name = "ae_kitbash_material", ReadOnly = true, OpenWorld = false)]
    [Description("Read the current material on one editable or reference mesh. Returns shader type, source material, texture slots and paths, alpha and available emissive parameters. Use nodeId from ae_kitbash_scene.")]
    public static Task<CallToolResult> Material(string tabId, string nodeId, CancellationToken ct) =>
        Bridge.Call(new("material", TabId: tabId, NodeIds: [nodeId]), ct);

    [McpServerTool(Name = "ae_kitbash_set_material", Destructive = true, OpenWorld = false)]
    [Description("Change materials on editable meshes in the active Kitbash tab in one undoable command. textures maps slot names from ae_kitbash_material to existing DDS pack paths, e.g. BaseColour or Normal. Only supplied fields change. Emissive shaders support nonnegative strength and RGB tint [0..1,0..1,0..1]. Requires UI and writes. Preview and save a new .wsmodel separately.")]
    public static Task<CallToolResult> SetMaterial(string tabId, string[] nodeIds, CancellationToken ct,
        Dictionary<string, string>? textures = null, bool? useAlpha = null, float? emissiveStrength = null, float[]? emissiveTint = null) =>
        Bridge.Call(new("meshMaterial", TabId: tabId, NodeIds: nodeIds, Material: new(textures, useAlpha, emissiveStrength, emissiveTint)), ct);

    [McpServerTool(Name = "ae_kitbash_sync_material", Destructive = true, OpenWorld = false)]
    [Description("Plan copying selected material fields from one editable LOD 0 sourceNodeId to lower LOD meshes. Omit targetNodeIds for automatic matching across all lower levels, or provide explicit targets for ambiguous or merged parts. slots defaults to enabled textures. Use [] for parameter-only sync. Alpha and emissive parameters are opt-in. Review each target and repeat with confirm=true and expectedSha256=planSha256. One undoable edit. Requires UI and writes, no save.")]
    public static Task<CallToolResult> SyncMaterial(string tabId, string sourceNodeId, CancellationToken ct,
        string[]? targetNodeIds = null, string[]? slots = null, bool includeAlpha = false, bool includeEmissive = false,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshSync", TabId: tabId, NodeIds: [sourceNodeId, .. targetNodeIds ?? []],
            Sync: new(slots, includeAlpha, includeEmissive, targetNodeIds == null), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_save_model", Destructive = false, OpenWorld = false)]
    [Description("Plan a copy of the active editable model into the selected pack. Use a NEW .wsmodel path for geometry plus material links, or .rigid_model_v2 for basic embedded materials. Includes existing LODs and hidden meshes, excludes references. Generate LODs separately first. Inspect files and dependencies, then repeat with confirm=true and expectedSha256 from planSha256 to write. Dependency issues are advisory here. Pass modelPaths to ae_save_pack for strict checks. Requires UI and writes. Preserves source tab and history. Folder writes are immediate.")]
    public static Task<CallToolResult> SaveModel(string tabId, string packId, string path, CancellationToken ct,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("saveModel", packId, path, TabId: tabId, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_undo", Destructive = true, OpenWorld = false)]
    [Description("Undo only this session's latest MCP edit when it is still the top native command in the active Kitbash tab. Requires its returned undoId, UI and writes. Does not clear AE's unsaved flag.")]
    public static Task<CallToolResult> UndoMeshEdit(string tabId, string undoId, CancellationToken ct) =>
        Bridge.Call(new("meshUndo", TabId: tabId, UndoId: undoId), ct);

    [McpServerTool(Name = "ae_kitbash_redo", Destructive = true, OpenWorld = false)]
    [Description("Redo an edit just undone via ae_kitbash_undo in this session and active tab. Pass the original undoId. Requires the next tracked redo entry, with no intervening native history operation. Requires UI and writes. No save.")]
    public static Task<CallToolResult> RedoMeshEdit(string tabId, string undoId, CancellationToken ct) =>
        Bridge.Call(new("meshRedo", TabId: tabId, UndoId: undoId), ct);

    [McpServerTool(Name = "ae_open_editor", Destructive = false, OpenWorld = false)]
    [Description("Create a new tab without a file using a built-in AE Tools menu editorId with opensWithoutFile=true. Requires UI access. To open a specific file use ae_open_asset instead. For untracked editors check ae_editor_state.canCloseUntracked.")]
    public static Task<CallToolResult> OpenEditor(string editorId, CancellationToken ct) =>
        Bridge.Call(new("openEditor", EditorId: editorId), ct);

    [McpServerTool(Name = "ae_close_tab", Destructive = true, OpenWorld = false)]
    [Description("Close one clean, change-tracked tab created by this stdio session. Check ae_editor_state.canClose first. Requires UI access and confirm=true. For tabs without change tracking only, allowUntracked=true with write access accepts risk of discarding unreported edits. Only if canCloseReverted=true, closeReverted=true and write access allow closing a Kitbash tab after all edits by this session were undone, or a VFX tab restored byte-for-byte to its unchanged source. Other unsaved changes remain blocked. Cannot close pre-existing tabs or separate windows.")]
    public static Task<CallToolResult> CloseTab(string tabId, bool confirm, CancellationToken ct, bool allowUntracked = false, bool closeReverted = false) =>
        Bridge.Call(new("closeTab", TabId: tabId, Confirm: confirm, AllowUntracked: allowUntracked, CloseReverted: closeReverted), ct);

    [McpServerTool(Name = "ae_open_asset", Destructive = false, OpenWorld = false)]
    [Description("Open or select an asset tab in AE. Specify editorId from ae_asset_info if multiple editors match. Requires UI control.")]
    public static Task<CallToolResult> Open(string packId, string path, CancellationToken ct, string? editorId = null) =>
        Bridge.Call(new("open", packId, path, EditorId: editorId), ct);

    [McpServerTool(Name = "ae_select_tab", Destructive = false, OpenWorld = false)]
    [Description("Select an existing AssetEditor tab by session tabId. Requires UI control.")]
    public static Task<CallToolResult> Select(string tabId, CancellationToken ct) =>
        Bridge.Call(new("select", TabId: tabId), ct);

    [McpServerTool(Name = "ae_import_into_tab", Destructive = true, OpenWorld = false)]
    [Description("Import a loaded reference asset into a compatible open tab such as Kitbash. Modifies editor state. Requires UI control and writes.")]
    public static Task<CallToolResult> ImportTab(string tabId, string packId, string path, CancellationToken ct) =>
        Bridge.Call(new("importTab", packId, path, TabId: tabId), ct);

    [McpServerTool(Name = "ae_create_pack", Destructive = false, OpenWorld = false)]
    [Description("Create a new in-memory MOD pack and select it for editing. Requires writes and AE direct pack editing. Use a plain name without directory.")]
    public static Task<CallToolResult> Create(string name, CancellationToken ct) =>
        Bridge.Call(new("create", FileName: name), ct);

    [McpServerTool(Name = "ae_load_pack", Destructive = false, OpenWorld = false)]
    [Description("Load a .pack from the exchange folder as a read-only reference. Requires UI access and game packs already loaded. May change asset resolution order.")]
    public static Task<CallToolResult> Load(string fileName, CancellationToken ct) =>
        Bridge.Call(new("load", FileName: fileName), ct);

    [McpServerTool(Name = "ae_replace_text", Destructive = true, OpenWorld = false)]
    [Description("Replace a single unique literal fragment of UTF-8 text in the selected editable pack. Requires current SHA-256. Folder projects write immediately.")]
    public static Task<CallToolResult> Replace(string packId, string path, string find, string replacement, string expectedSha256, CancellationToken ct) =>
        Bridge.Call(new("replace", packId, path, Text: replacement, ExpectedSha256: expectedSha256, Find: find), ct);

    [McpServerTool(Name = "ae_write_text", Destructive = true, OpenWorld = false)]
    [Description("Write UTF-8 text up to 256 KiB to the selected editable pack. Omit expectedSha256 for creation, supply the current hash for replacement. Preserves UTF-8 BOM. Folder projects write to disk immediately.")]
    public static Task<CallToolResult> Write(string packId, string path, string text, CancellationToken ct, string? expectedSha256 = null) =>
        Bridge.Call(new("write", packId, path, Text: text, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_copy_asset", Destructive = true, OpenWorld = false)]
    [Description("Copy decoded bytes from a pack to the selected editable pack. Supply expectedSha256 of the destination only for replacement. Folder projects write immediately.")]
    public static Task<CallToolResult> Copy(string packId, string path, string targetPackId, string targetPath,
        CancellationToken ct, string? expectedSha256 = null) =>
        Bridge.Call(new("copy", packId, path, TargetPackId: targetPackId, TargetPath: targetPath, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_import_asset", Destructive = true, OpenWorld = false)]
    [Description("Import a raw file from the AE exchange folder to the selected editable pack. Use a plain fileName. Supply expectedSha256 only for replacement. Folder projects write immediately.")]
    public static Task<CallToolResult> Import(string packId, string path, string fileName, CancellationToken ct, string? expectedSha256 = null) =>
        Bridge.Call(new("import", packId, path, FileName: fileName, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_export_asset", Destructive = false, OpenWorld = false)]
    [Description("Export one decoded asset to a NEW file in the AE exchange folder. Use a plain fileName. Requires writes.")]
    public static Task<CallToolResult> Export(string packId, string path, string fileName, CancellationToken ct) =>
        Bridge.Call(new("export", packId, path, FileName: fileName), ct);

    [McpServerTool(Name = "ae_save_pack", Destructive = true, OpenWorld = false)]
    [Description("Save all pending pack changes with AE first-save backup. Provide a NEW .pack fileName in the exchange folder for a new pack or folder. For an existing pack, omit fileName to update in place or supply a new fileName to save a detached copy without changing the original or its pending changes. Confirm with confirm=true only when the user intends to save. Unsaved tabs block saving by default. On a new output with UI access, packFilesOnly=true excludes unsaved tabs. Supply nonempty modelPaths to recheck dependencies and block saving if any listed model is not ready.")]
    public static Task<CallToolResult> Save(string packId, bool confirm, CancellationToken ct, string? fileName = null,
        bool packFilesOnly = false, string[]? modelPaths = null) =>
        Bridge.Call(new("save", packId, FileName: fileName, Confirm: confirm, PackFilesOnly: packFilesOnly, ModelPaths: modelPaths), ct);
}
