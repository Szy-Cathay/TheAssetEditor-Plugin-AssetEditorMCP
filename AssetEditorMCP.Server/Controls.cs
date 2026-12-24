using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetEditorMCP;

internal static partial class Tools
{
    [McpServerTool(Name = "ae_pack_action", Destructive = true, OpenWorld = false)]
    [Description("Manage a non-game pack. activate, release, reload or unload a clean pack. On the active editable pack give path for duplicate, rename (same directory), move (same filename), exclude or include when serializing. Use a full unused relative targetPath for duplicate/rename/move. remove requires a new .bak backupFileName in the exchange folder. renameFolder takes the full sibling targetPath. removeFolder requires a new .zip backupFileName. Reloading a folder returns a new packId. Folder projects write immediately. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> PackAction(string packId, string action, CancellationToken ct, string? path = null,
        string? targetPath = null, string? backupFileName = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("packAction",packId,path,Query:action,TargetPath:targetPath,FileName:backupFileName,
            Confirm:confirm,ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_editor_bind", Destructive = true, OpenWorld = false)]
    [Description("List native model slots in Keyframe, MountTool, Retarget Skeleton or VFX via action=list. Use load with zero-based slot, packId and meshPath and/or animationPath. Skeleton accepts a reference mesh only. VFX takes a .rigid_model_v2 guide at slot 0. Use an empty slot on an unmodified tab opened by this session. Preview then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> Bind(string tabId, CancellationToken ct, string action = "list", int slot = 0,
        string? packId = null, string? meshPath = null, string? animationPath = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("bind",TabId:tabId,Query:action,PackId:packId,Options:Args(new BindOptions(slot,meshPath,animationPath)),Confirm:confirm,ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_animation_frames", Destructive = false, OpenWorld = false)]
    [Description("Copy existing v7/v8 animation frames into a new asset. remove count at atFrame, insert count from fromFrame before atFrame, or replace count at atFrame from fromFrame (optionally only bones by index). Donor defaults to the same original clip. A separate donor needs matching skeleton and frame rate. Zero-based. Preview then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> Frames(string packId, string path, string sourceSha256, string targetPackId, string targetPath,
        string action, int atFrame, int count, CancellationToken ct, int fromFrame = 0, string? donorPackId = null,
        string? donorPath = null, int[]? bones = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("frames",packId,path,SourceSha256:sourceSha256,TargetPackId:targetPackId,TargetPath:targetPath,Query:action,
            Options:Args(new FrameRange(atFrame,count,fromFrame,donorPackId,donorPath,bones)),Confirm:confirm,ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_kitbash_selection", Destructive = false, OpenWorld = false)]
    [Description("Read or change the active Kitbash selection. status, clear, faces/vertices with nodeId and zero-based ids, edges with vertex index pairs, grow connected faces (weld coincident vertices), toVertices, toFaces, invert, all. mode replace/add/remove/toggle for explicit IDs. Optional vertex falloff. Results paged. For a geometry edit use the returned sourceSha256.")]
    public static Task<CallToolResult> Selection(string tabId, CancellationToken ct, string action = "status",
        string? nodeId = null, int[]? ids = null, int[][]? edges = null, bool weld = true, float falloff = 0,
        string mode = "replace", int offset = 0, int limit = 100) =>
        Bridge.Call(new("selection", TabId:tabId, Query:action, Options:Args(new SelectionOptions(nodeId,ids,edges,weld,falloff,mode)), Offset:offset, Limit:limit),ct);

    [McpServerTool(Name = "ae_kitbash_arrange", Destructive = true, OpenWorld = false)]
    [Description("Undoable Kitbash changes. sort by name within lod, order with all direct sibling nodeIds, rename one mesh, show/hide/solo selected meshes, showAll, copyPivot from first to rest, reduce one mesh by retained ratio, splitConnected one mesh, staticPose to add a static copy of one paused animated mesh, deleteLods below LOD 0. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> Arrange(string tabId, string action, CancellationToken ct, string[]? nodeIds = null,
        int lod = 0, string? name = null, float ratio = .5f, bool weld = true, bool descending = false,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("arrange", TabId:tabId, Query:action, NodeIds:nodeIds ?? [], Lod:lod,
            Options:Args(new ArrangeOptions(name,ratio,weld,descending)), Confirm:confirm, ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_viewport_render", Destructive = false, OpenWorld = false)]
    [Description("Read the active viewport render settings. To change only this session's own tab, supply settings. Colours are RGB floats in [0,1], rotations are degrees. Pass the original settings to restore. No settings dialog or desktop input.")]
    public static Task<CallToolResult> Render(string tabId, CancellationToken ct, RenderOptions? settings = null) =>
        Bridge.Call(new("render",TabId:tabId,Options:settings == null ? null : Args(settings)),ct);

    [McpServerTool(Name = "ae_viewport_camera", Destructive = false, OpenWorld = false)]
    [Description("Native 3D viewport orbit camera: status, focus selected geometry, scene, reset or set. Use lookAt [x,y,z], yaw and pitch in degrees, zoom, orthoSize, projection Perspective/Orthographic. Select the tab first. No desktop input.")]
    public static Task<CallToolResult> Camera(string tabId, CancellationToken ct, string action = "status", float[]? lookAt = null,
        float? yaw = null, float? pitch = null, float? zoom = null, float? orthoSize = null, string? projection = null) =>
        Bridge.Call(new("camera",TabId:tabId,Query:action,Options:Args(new CameraOptions(lookAt,yaw,pitch,zoom,orthoSize,projection))),ct);

    [McpServerTool(Name = "ae_editor_controls", Destructive = false, OpenWorld = false)]
    [Description("List a built-in editor's live controls and permitted operations. Start with an empty path. Follow returned paths into subpanels and indexed collections. Read scalar values, choices, available commands and snapshot support. Paths are session-local. No screen capture.")]
    public static Task<CallToolResult> Controls(string tabId, CancellationToken ct, string path = "", int offset = 0, int limit = 100) =>
        Bridge.Call(new("controls",TabId:tabId,Path:path,Offset:offset,Limit:limit),ct);

    [McpServerTool(Name = "ae_editor_control", Destructive = true, OpenWorld = false)]
    [Description("Use a path from ae_editor_controls in the active built-in tab opened by this session. action set with typed value, select with itemPath from a listed collection, or invoke an allowed command with optional itemPath. Check current values and unsaved changes. Review then repeat with confirm=true and expectedSha256=planSha256. Changes may mark the editor dirty.")]
    public static Task<CallToolResult> Control(string tabId, string action, string path, CancellationToken ct, JsonElement? value = null,
        string? itemPath = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("control",TabId:tabId,Query:action,Options:Args(new PanelOptions(path,value,itemPath)),Confirm:confirm,ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_editor_snapshot", Destructive = false, OpenWorld = false)]
    [Description("Save the current editor document to a new pack asset using its native serializer. Use ae_editor_controls for format. Skeleton writes a matching inverse matrix file as well. XML_Anim_Editor and XML_InvBoneEditor are diagnostic viewers and export only UTF-8 .txt. Does not replace or mark the original saved. Review then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> SnapshotTab(string tabId, string targetPackId, string targetPath, CancellationToken ct,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("snapshotTab",TabId:tabId,TargetPackId:targetPackId,TargetPath:targetPath,Confirm:confirm,ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_scene_element", Destructive = true, OpenWorld = false)]
    [Description("Add a native BMD or CSC element to this session's active tab without file dialogs. List valid kinds via action=list. Use action=add, kind, optional name or assetPath and packId. Inspect with ae_editor_controls. Preview then confirm with expectedSha256=planSha256.")]
    public static Task<CallToolResult> Element(string tabId, string action, CancellationToken ct, string? kind = null,
        string? name = null, string? packId = null, string? assetPath = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("element",TabId:tabId,Query:action,Text:kind,PackId:packId,Options:Args(new ElementOptions(name,assetPath)),Confirm:confirm,ExpectedSha256:expectedSha256),ct);
}
