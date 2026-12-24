using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetEditorMCP;

internal static partial class Tools
{
    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);

    [McpServerTool(Name = "ae_meta_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("List .anm.meta, .snd.meta or .meta events with zero-based indices, tag versions, editable fields and values. Unknown layouts are preserved as opaque records. Offset >= 0, limit 1-100.")]
    public static Task<CallToolResult> MetaInspect(string packId, string path, CancellationToken ct, int offset = 0, int limit = 40) =>
        Bridge.Call(new("metaInspect", packId, path, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_meta_edit", Destructive = false, OpenWorld = false)]
    [Description("Create a new META copy. Ordered changes use current indices. set or duplicate with fields keyed as returned by ae_meta_inspect, remove, move with toIndex, or add with tag, version and fields. Times in seconds. Duplicate inserts after index. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> MetaEdit(string packId, string path, string sourceSha256, string targetPackId,
        string targetPath, MetaChange[] changes, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("metaEdit", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId,
            TargetPath: targetPath, Options: Args(changes), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_weight_rows", Destructive = true, OpenWorld = false)]
    [Description("Assign independent weights per vertex in a weighted mesh. rows [{vertexId,boneIndices,weights}], unique ids, use ae_kitbash_skin digest. Confirm planSha256 via expectedSha256 for one undoable operation.")]
    public static Task<CallToolResult> MeshWeightRows(string tabId, string nodeId, string sourceSha256, VertexWeight[] rows,
        CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshWeightRows", TabId: tabId, NodeIds: [nodeId], SourceSha256: sourceSha256, Options: Args(rows),
            Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_skin_wrap", Destructive = true, OpenWorld = false)]
    [Description("Transfer weights from closest triangles of aligned weighted meshes on the same skeleton in bind space. Optional vertexIds and positive maxDistance. Leaves position, UV and normals intact. Review and confirm expectedSha256=planSha256.")]
    public static Task<CallToolResult> MeshWrap(string tabId, string nodeId, string sourceSha256, string[] fromNodeIds,
        CancellationToken ct, int[]? vertexIds = null, float? maxDistance = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshWrap", TabId: tabId, NodeIds: [nodeId], SourceSha256: sourceSha256,
            Options: Args(new WrapOptions(fromNodeIds, vertexIds, maxDistance)), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_model_rerig", Destructive = false, OpenWorld = false)]
    [Description("Rebind every weighted LOD in a saved RMV2 to a target skeleton, matching names with optional {source,target} bone overrides. Reject unmapped influences. Writes a new RMV2 only after confirmation with expectedSha256=planSha256.")]
    public static Task<CallToolResult> Rerig(string packId, string path, string sourceSha256, string skeletonPackId,
        string skeletonPath, string targetPackId, string targetPath, CancellationToken ct, BoneLink[]? links = null,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("rerig", packId, path, TargetPackId: targetPackId, TargetPath: targetPath, SourceSha256: sourceSha256,
            Transfer: new(skeletonPackId, skeletonPath, Links: links), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_exchange_prepare", Destructive = false, OpenWorld = false)]
    [Description("Report the exchange path. If not configured, confirm=true creates an isolated local directory for this client session only. Does not change AE settings. Files remain after disconnect.")]
    public static Task<CallToolResult> ExchangePrepare(CancellationToken ct, bool confirm = false) =>
        Bridge.Call(new("exchangePrepare", Confirm: confirm), ct);

    [McpServerTool(Name = "ae_animation_keyframes", Destructive = false, OpenWorld = false)]
    [Description("Edit v7/v8 clip in skeleton-local space using keys [{bone,frame,translation:[x,y,z],rotation:[x,y,z,w]}]. Zero-based active skeleton indices. Interpolate linearly or spherically between keys per channel when requested. Creates a new .anim. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> AnimationKeys(string packId, string path, string sourceSha256, string targetPackId, string targetPath, MotionKey[] keys, bool interpolate, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("animationKeys", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath, Options: Args(new MotionEdits(keys, interpolate)), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_animation", Destructive = false, OpenWorld = false)]
    [Description("Kitbash timeline. load packId/path paused at frame 0 or specified frame. play, pause, seek with frame, stop for bind pose, status. Use ae_kitbash_preview for the posed scene.")]
    public static Task<CallToolResult> PlayMotion(string tabId, string action, CancellationToken ct, string? packId = null, string? path = null, int? frame = null, bool? loop = null) =>
        Bridge.Call(new("playMotion", packId, path, TabId: tabId, Query: action, Frame: frame, Options: Args(new { loop })), ct);

    [McpServerTool(Name = "ae_animation_batch_export", Destructive = false, OpenWorld = false)]
    [Description("Batch export [{packId,path,fileName}] as individual .anim files in exchange. Preflight all destinations, confirm planSha256 and read back. On I/O failure inspect already written files.")]
    public static Task<CallToolResult> AnimationExport(AnimationExport[] files, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("animationExport", Options: Args(files), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_surface", Destructive = true, OpenWorld = false)]
    [Description("Set rows [{vertexId,position,uv,uv1,normal}] in bind space. fitTo donor node IDs projects onto nearest world triangle with blend 0..1, offset and optional maxDistance. bakePose bakes paused pose to bind coordinates retaining weights, stop playback to view. vertexIds masks fit or bake. normals and tangents rebuild the whole mesh. Undoable. Confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> MeshSurface(string tabId, string nodeId, string sourceSha256, SurfaceOptions edit, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshSurface", TabId: tabId, NodeIds: [nodeId], SourceSha256: sourceSha256, Options: Args(edit), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_gltf_export_rigged", Destructive = false, OpenWorld = false)]
    [Description("Export a skinned WSModel or RMV2 through AE to a new embedded GLB including weights, rig, optional active animation paths and Blender material conversion. Review the plan and confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> GlbRigExport(string packId, string path, string fileName, CancellationToken ct, string[]? animationPaths = null, bool materials = true, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("glbRigExport", packId, path, FileName: fileName, Options: Args(new RigExportOptions(animationPaths, materials)), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_gltf_import_rigged", Destructive = false, OpenWorld = false)]
    [Description("Use native AE skinned GLB import. Material textures, animations and new skeletons may add separate entries. Inspect the full plan before confirming expectedSha256=planSha256. No overwrite.")]
    public static Task<CallToolResult> GlbRigImport(string fileName, string targetPackId, string targetDirectory, CancellationToken ct, bool meshes = true, bool materials = true, bool animations = true, string? newSkeletonName = null, bool confirm = false, string? expectedSha256 = null, int offset = 0, int limit = 50) =>
        Bridge.Call(new("glbRigImport", FileName: fileName, TargetPackId: targetPackId, TargetPath: targetDirectory, Options: Args(new RigImportOptions(meshes, materials, animations, newSkeletonName)), Confirm: confirm, ExpectedSha256: expectedSha256, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_skeleton_rebuild", Destructive = false, OpenWorld = false)]
    [Description("Create a skeleton and matching inverse matrices from an ordered list of {name,parentId,sourceId?,translation?,rotation?}. Earlier parent or -1. Use sourceId to copy local transforms, omit to add an identity bone. Omit old entries to remove. Models and clips referencing the old order need separate remapping. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> RigStructure(string packId, string path, string sourceSha256, string targetPackId, string targetPath, BoneDefinition[] bones, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("rigStructure", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath, Options: Args(bones), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_kitbash_objects", Destructive = true, OpenWorld = false)]
    [Description("Use editable mesh IDs. delete removes whole meshes, pivot sets [x,y,z], group groups siblings, ungroup takes every mesh child. box, plane or sphere creates an AE primitive with a single template mesh material and rig, size is diameter for sphere. Requires confirm=true. One undo step.")]
    public static Task<CallToolResult> MeshObjects(string tabId, string[] nodeIds, string action, CancellationToken ct, bool confirm = false, float[]? pivot = null, int resolution = 8, float size = 1) =>
        Bridge.Call(new("meshObjects", TabId: tabId, NodeIds: nodeIds, Query: action, Confirm: confirm, Pivot: pivot, Limit: resolution, Scale: [size]), ct);

    [McpServerTool(Name = "ae_texture_compress", Destructive = false, OpenWorld = false)]
    [Description("Use AE native PNG to DDS with full mip chain. WH3 BaseColour, MaterialMap, Diffuse and Specular use BC1. Normal, Gloss and Mask use BC3. convertSpecialTexture applies native normal or material channel conversion. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> TextureBc(string packId, string path, string sourceSha256, string targetPackId, string targetPath, string textureType, bool convertSpecialTexture, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("textureBc", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath, Query: textureType, Rebuild: convertSpecialTexture, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_data_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Browse data one level at a time by JSON pointer. Supports BMD including terrain and deployment, campaign animation .bin v3, music .dat, .mproj and .aproj, TWUI .twui.xml, .material and VFX XML including curves and behaviours, CSC elements and channel keys. Use returned pointers.")]
    public static Task<CallToolResult> DataRead(string packId, string path, CancellationToken ct, string pointer = "", int offset = 0, int limit = 50) =>
        Bridge.Call(new("dataRead", packId, path, Query: pointer, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_data_edit", Destructive = false, OpenWorld = false)]
    [Description("Write a new structured asset from ordered changes [{pointer,value,action}]. Use ae_data_inspect first. set scalar, append to list, insert before or remove at index (value null for remove). XML preserves element order. CSC supports setting timing and existing channel keys. DAT edits are limited to initial values and string data. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> DataEdit(string packId, string path, string sourceSha256, string targetPackId, string targetPath, DataChange[] changes, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("dataEdit", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath, Options: Args(changes), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_scene_playback", Destructive = false, OpenWorld = false)]
    [Description("Control VFX, CSC and SuperView preview in a live tab. status, play, pause, seek (seconds), stop. speed is VFX-only. Loop applies to playback.")]
    public static Task<CallToolResult> ScenePlayback(string tabId, CancellationToken ct, string action = "status", double? seconds = null, bool? loop = null, double? speed = null) =>
        Bridge.Call(new("scenePlayback", TabId: tabId, Query: action, Options: Args(new PlaybackOptions(seconds, loop, speed))), ct);

    [McpServerTool(Name = "ae_scene_preview", ReadOnly = true, OpenWorld = false)]
    [Description("Render visible RMV meshes from a live AE 3D scene such as BMD, CSC, SuperView, or VFX. Uses current pose. Excludes particles, lights, terrain and editor overlays.")]
    public static Task<CallToolResult> ScenePreview(string tabId, CancellationToken ct, int size = 512, float yaw = 15, float pitch = 5, float[]? center = null, float? distance = null, bool multiView = false, Guid? compareTo = null) =>
        Bridge.Call(new("scenePreview", TabId: tabId, Preview: new(size, yaw, pitch, true, center, distance, null, multiView, compareTo)), ct);

    [McpServerTool(Name = "ae_soundbank_trace", ReadOnly = true, OpenWorld = false)]
    [Description("Trace an object across selected BNKs by numeric ID. Follows events, actions, sounds, switches, mixes, random/sequence, layers, dialogue decision trees and music containers. Check decoded and unresolved endpoints.")]
    public static Task<CallToolResult> BankTrace(BankSource[] banks, uint id, CancellationToken ct, int offset = 0, int limit = 50) =>
        Bridge.Call(new("bankTrace", Audio: new(Id: id), Options: Args(banks), Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_soundbank_event", Destructive = false, OpenWorld = false)]
    [Description("Replace the ordered list of action IDs of an existing modern Wwise event. Produces a new .bnk with updated HIRC sizes. Use ae_soundbank_trace to verify external references. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> BankEvent(string packId, string path, string sourceSha256, string targetPackId, string targetPath, uint id, uint[] actionIds, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("bankEvent", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath, Audio: new(Id: id), Options: Args(actionIds), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_soundbank_extract_raw", Destructive = false, OpenWorld = false)]
    [Description("Extract one DIDX payload without decoding to a new .wem even for partial or non-RIFF data. Raw bytes may not play independently. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> BankRaw(string packId, string path, string sourceSha256, string targetPackId, string targetPath, uint id, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("bankRaw", packId, path, SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath, Audio: new(Id: id), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_audio_play", Destructive = false, OpenWorld = false)]
    [Description("Preview a WAV or supported WEM through the AE computer speakers. play with packId, path and confirm=true starts local audio. Omit confirm for silent validation. stop ends the current MCP playback.")]
    public static Task<CallToolResult> AudioPlay(string action, CancellationToken ct, string? packId = null, string? path = null, bool confirm = false) =>
        Bridge.Call(new("audioPlay", packId, path, Query: action, Confirm: confirm), ct);

    [McpServerTool(Name = "ae_plugin_configure", Destructive = true, OpenWorld = false)]
    [Description("Review configuration of an installed plugin. enabled changes next startup for switchable plugins. values edits whitelisted BetterUI or BlenderControls preferences. Refuses dependency conflicts. Confirm planSha256 to persist AE settings. isolated=true uses a separate settings profile starting from defaults in this session’s private exchange. Never downloads or executes installers.")]
    public static Task<CallToolResult> PluginPlan(string pluginId, CancellationToken ct, bool? enabled = null, Dictionary<string, JsonElement>? values = null, bool confirm = false, string? expectedSha256 = null, bool isolated = false) =>
        Bridge.Call(new("pluginPlan", Query: pluginId, Options: Args(new PluginChange(enabled, values, isolated)), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_git_status", Destructive = false, OpenWorld = false)]
    [Description("Read the GitManager panel for the current AE folder project. With refresh=true wait for the native panel to refresh. Reports work, staged and conflict counts, project state, draft and scope. No commit, network sync, checkout or installation.")]
    public static Task<CallToolResult> GitPanel(CancellationToken ct, bool refresh = false) =>
        Bridge.Call(new("gitPanel", Rebuild: refresh), ct);

    [McpServerTool(Name = "ae_pack_report", ReadOnly = true, OpenWorld = false)]
    [Description("Page over a complete pack with optional path substring and extension filters. text searches literal UTF-8/UTF-16LE in decoded bytes. inspect adds AE model, animation and material details or a per-file reason. For indexed CA databases use ae_search_assets.")]
    public static Task<CallToolResult> FileReport(string packId, CancellationToken ct, string extension = "", string query = "", string? text = null, bool inspect = false, int offset = 0, int limit = 50) =>
        Bridge.Call(new("fileReport", packId, Query: query, Extension: extension, Text: text, Rebuild: inspect, Offset: offset, Limit: limit), ct);

    [McpServerTool(Name = "ae_kitbash_pin", Destructive = true, OpenWorld = false)]
    [Description("Pin an entire mesh to the influences of a donor vertex. Accepts a static target, adopts donor format and the main skeleton, resets pivot. Use skin_wrap afterwards for nonuniform weights. Undoable. Confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> MeshPin(string tabId, string nodeId, string sourceSha256, string fromNodeId, int vertexId, CancellationToken ct, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshPin", TabId: tabId, NodeIds: [nodeId], SourceSha256: sourceSha256, Options: Args(new PinOptions(fromNodeId, vertexId)), Confirm: confirm, ExpectedSha256: expectedSha256), ct);
}
