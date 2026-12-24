using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetEditorMCP;

internal static partial class Tools
{
    [McpServerTool(Name = "ae_superview_tracks", Destructive = true, OpenWorld = false)]
    [Description("SuperView: list, add, load (root), edit, remove, play, pause or seek. Use a dedicated SuperView_Editor tab. add/load require packId, meshPath and animationPath. Optional metaPath and persistentPath for the root. edit/remove use trackId. Arrange tracks by index, translation [x,y,z], rotationDegrees [x,y,z], start and clip inPoint/outPoint (seconds), speed, visible and loop. seek uses seconds. Changes affect preview only. Review the plan then repeat with confirm and expectedSha256=planSha256.")]
    public static Task<CallToolResult> SuperTracks(string tabId, string action, CancellationToken ct, string? trackId = null,
        string? packId = null, string? meshPath = null, string? animationPath = null, string? label = null,
        string? metaPath = null, string? persistentPath = null, float[]? translation = null, float[]? rotationDegrees = null,
        double? start = null, double? inPoint = null, double? outPoint = null, double? speed = null,
        bool? visible = null, bool? loop = null, int? index = null, double? seconds = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("superTracks", packId, TabId: tabId, Query: action, Confirm: confirm, ExpectedSha256: expectedSha256,
            Options: Args(new TrackOptions(trackId, label, meshPath, animationPath, metaPath, persistentPath, translation,
                rotationDegrees, start, inPoint, outPoint, speed, visible, loop, index, seconds))), ct);

    [McpServerTool(Name = "ae_viewport_capture", ReadOnly = false, OpenWorld = false)]
    [Description("Capture the selected AE 3D editor's last native rendered frame as PNG, including native particles, lights and terrain where loaded. No desktop capture. Wait for rendering after changing the scene. size is the max edge, 128-768.")]
    public static Task<CallToolResult> Capture(string tabId, CancellationToken ct, int size = 640) =>
        Bridge.Call(new("viewport", TabId: tabId, Limit: size), ct);

    [McpServerTool(Name = "ae_kitbash_shader", Destructive = true, OpenWorld = false)]
    [Description("Inspect the active Kitbash mesh's shader controls. Pass values keyed by the exact field names returned for a preview. Supports booleans, scalars, vectors, gradients, tint and texture fields. Some controls are preview-only. Review then confirm with expectedSha256=planSha256. Undo with ae_kitbash_undo.")]
    public static Task<CallToolResult> Shader(string tabId, string nodeId, CancellationToken ct, Dictionary<string, JsonElement>? values = null,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("meshShader", TabId: tabId, NodeIds: [nodeId], Options: Args(values ?? []), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_soundbank_object", Destructive = false, OpenWorld = false)]
    [Description("Browse AE-decoded BNK HIRC fields by JSON pointer. Use ae_soundbank_trace for links. To edit a scalar in a round-trippable object supply pointer, value, sourceSha256 and new targetPackId/targetPath. Review then confirm with expectedSha256=planSha256. Preserves unrelated bytes.")]
    public static Task<CallToolResult> BankObject(string packId, string path, uint id, CancellationToken ct,
        string? pointer = null, JsonElement? value = null, string? sourceSha256 = null, string? targetPackId = null, string? targetPath = null,
        int offset = 0, int limit = 40, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("bankObject", packId, path, Offset: offset, Limit: limit, Options: Args(new BankObjectOptions(id,pointer,value)),
            SourceSha256: sourceSha256, TargetPackId: targetPackId, TargetPath: targetPath, Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_plugin_market", Destructive = true, OpenWorld = true)]
    [Description("AE plugin manager: browse the official list, pending, install/update by pluginId, installZip by exchange fileName, remove or cancel by pluginId. Changes staged until restart. Review authors, code origin and all dependencies with the user before confirming with expectedSha256=planSha256. isolated=true uses a separate installer in this session's scratch exchange and also supports apply there only.")]
    public static Task<CallToolResult> Market(string action, CancellationToken ct, string? pluginId = null, string? fileName = null,
        int offset = 0, int limit = 50, bool isolated = false, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("pluginMarket", Query: action, Offset:offset, Limit:limit, Options: Args(new MarketOptions(pluginId,fileName,isolated)), Confirm: confirm, ExpectedSha256: expectedSha256), ct);

    [McpServerTool(Name = "ae_git_action", Destructive = true, OpenWorld = true)]
    [Description("Use Git Manager for local Git. Supply active AE folder packId or one exchange repository directory. Read actions: actions, status, review, author, diff, history, details, branches, tags, stashes, conflicts, compare, conflict. Write: init, stage/unstage paths, stageVisible, unstageAll, commit with message, branch, renameBranch with newName, deleteBranch, switch, merge, tag, deleteTag, stash, apply/pop/drop, restoreOne/restoreAll, undoFile, ours/theirs/editConflict/resolved, finish/abort, setScope, setMessage. Select by exact name, sourceTag or full revision. Paths relative to repository root. Use actions for parameters. Writes require a reviewed plan and confirm=true with expectedSha256=planSha256. Native merge may leave conflicts or require finish. Existing fetch/pull/push commands require an existing named remote and separate authorization. No force.")]
    public static Task<CallToolResult> GitAction(string action, CancellationToken ct, string? packId = null, string? repository = null,
        string[]? paths = null, string? message = null, string? name = null, string? remote = null, bool confirm = false,
        string? expectedSha256 = null, string? newName = null, string? revision = null, string? sourceTag = null, string? area = null,
        string? authorName = null, string? authorEmail = null, bool includeNew = false, bool restoreIndex = false,
        string? resolution = null, bool? entire = null, int offset = 0, int limit = 50) =>
        Bridge.Call(new("gitAction", packId, Query: action, Offset: offset, Limit: limit,
            Options: Args(new GitOptions(repository,paths,message,name,remote,newName,revision,sourceTag,area,authorName,authorEmail,
                includeNew,restoreIndex,resolution,entire)),
            Confirm: confirm, ExpectedSha256: expectedSha256), ct);
}
