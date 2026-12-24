using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AssetEditorMCP;

internal static partial class Tools
{
    [McpServerTool(Name = "ae_open_project", Destructive = true, OpenWorld = false)]
    [Description("Open an EXISTING AssetEditor folder project from disk (打开文件夹工程). Give its absolute local directory containing aeproject.json. No packId or exchange copy needed. Loads the configured game if missing, attaches the native watched folder and selects it for editing by default. AE may normalize project metadata. Review the preview, repeat with confirm=true and expectedSha256=planSha256. Returns packId. Use ae_project_action for new projects or .pack files.")]
    public static Task<CallToolResult> OpenProject(string path, CancellationToken ct, bool activate = true,
        bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("openProject", Path:path, Query:"open", Activate:activate,
            Confirm:confirm, ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_project_action", Destructive = true, OpenWorld = false)]
    [Description("AssetEditor disk and workspace actions. recent lists projects and packs, reopen uses their absolute path, clearRecent clears the list. openGame loads configured game files (optional game enum). create initializes path as a new folder project, importPack extracts sourcePackPath into empty path. Optional outputPath is an absolute .pack destination for project settings. openPack edits a .pack at path if enabled, reference loads it read-only. settings reads packId, configure updates outputPath or corruptionDetection. build saves packId via AE at its configured location or outputPath. Replacing a pack requires a new .bak backupFileName in the exchange directory. Review then confirm changes with expectedSha256=planSha256.")]
    public static Task<CallToolResult> ProjectAction(string action, CancellationToken ct, string? path = null,
        string? sourcePackPath = null, string? backupFileName = null, string? outputPath = null, string? packId = null, string? game = null,
        bool? corruptionDetection = null, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("projectAction", PackId:packId, Path:path, Query:action, FileName:action == "build" ? backupFileName : sourcePackPath,
            TargetPath:outputPath, Text:game, Options:corruptionDetection.HasValue ? Args(corruptionDetection.Value) : null,
            Confirm:confirm, ExpectedSha256:expectedSha256),ct);

    [McpServerTool(Name = "ae_native_commands", Destructive = false, OpenWorld = false)]
    [Description("Discover live AE native commands, parameter types and availability. Omit tabId for the host or specify a tabId and optional panel path /Property/0. Search by command or type with query. Includes editor/reorder and editor/reload for eligible tabs, plus campaign/fragments, campaign/generate and campaign/freeze in the host. Use returned ids with ae_native_call. When a service lists opensDialog, poll the host (without tabId) after confirmation for dialog state, view commands and its session-owned close id. Use query=@context to list scene node IDs, timelines and window-specific settings, selection and import state. Discovery never executes commands.")]
    public static Task<CallToolResult> NativeCommands(CancellationToken ct, string? tabId = null,
        string? path = null, string? query = null, int offset = 0, int limit = 100) =>
        Bridge.Call(new("nativeList", TabId:tabId, Path:path, Query:query, Offset:offset, Limit:limit),ct);

    [McpServerTool(Name = "ae_native_call", Destructive = true, OpenWorld = false)]
    [Description("Run a discovered native AssetEditor command by exact id with the same tabId and panel path. Supply arguments as a JSON object matching its parameters. Use {packId,path} for a file, {nodeId} for a mesh, {tabId} for a tab, {slot} for bound motion or skeleton, {audioRow:0} for a selected viewer row. Use {slot,startFrame,endFrame} to copy a clip range without the OS clipboard, {original,replacement} for index remapping, {columns:{...}} for audio rows, {itemId} for settings entries. Supply exchangeFile to use a specific import file. Commands may open AE dialogs, use the clipboard or change the workspace. When the preview indicates requiresInteractive, use interactive=true only with permission for native UI and side effects. Preview first. Confirm with expectedSha256=planSha256. Listed opensDialog services return queued=true. Check ae_native_commands for dialog state. For unattended workflows prefer the dedicated tools.")]
    public static Task<CallToolResult> NativeCall(string id, CancellationToken ct, string? tabId = null, string? path = null,
        JsonElement? arguments = null, bool interactive = false, bool confirm = false, string? expectedSha256 = null) =>
        Bridge.Call(new("nativeCall", Query:id, TabId:tabId, Path:path, Options:arguments, Interactive:interactive,
            Confirm:confirm, ExpectedSha256:expectedSha256),ct);
}
