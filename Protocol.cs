using System.Buffers.Binary;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AssetEditorMCP;

// Compiled into both endpoints. No SDK dependencies in the editor process.
internal sealed record Request(string Tool, string? PackId = null, string? Path = null,
    string? Query = null, string? Extension = null, int Offset = 0, int Limit = 50,
    string? Text = null, string? ExpectedSha256 = null, string? FileName = null,
    string? TargetPackId = null, string? TargetPath = null, string? EditorId = null,
    string? TabId = null, bool Confirm = false, string? Find = null,
    string[]? NodeIds = null, float[]? Translation = null, float[]? RotationDegrees = null,
    float[]? Scale = null, float[]? Pivot = null, string? UndoId = null, int Lod = 0,
    PreviewOptions? Preview = null, MaterialPatch? Material = null, bool PackFilesOnly = false,
    float[]? Ratios = null, bool Rebuild = false, bool IssuesOnly = false, bool AllowDependencyIssues = false, bool AllowUntracked = false, bool CloseReverted = false, string[]? ModelPaths = null,
    string? SourceSha256 = null, VariantEdit[]? Changes = null, SyncOptions? Sync = null,
    int[]? CandidateNodeIds = null, string? AnimationPath = null, int? Frame = null,
    VariantChoice[]? Choices = null, bool FindMatches = false, Guid? SessionId = null, string? ClientKey = null,
    GeometryOptions? Geometry = null, TextureOptions? Texture = null, ProjectCopyOptions? Project = null,
    ReceiptFile[]? Receipt = null, int Part = 0, int? LastFrame = null, EntryOptions? Entry = null,
    RigOptions? Rig = null, TransferOptions? Transfer = null, VfxOptions? Vfx = null, float? Duration = null,
    AudioOptions? Audio = null, WorkflowStep[]? Steps = null, JsonElement? Options = null, bool Activate = true, bool Interactive = false)
{
    // Internal execution mode only, never accepted from the transport.
    internal bool IsBulk => Tool is "openProject" or "projectAction" or "nativeCall" or "pluginMarket" or "gitAction" or "bankObject" or "workflowIndex" or "workflowBuild" or "save" or "animEdit" or "meshLods" or "saveModel" or "meshWrap" or "projectCopy" or "projectVerify"
        or "glbRigExport" or "glbRigImport" or "fileReport" or "textureBc" or "bankTrace" or "meshSurface"
        or "animationKeys" or "animationExport" or "rerig" or "dataRead" or "dataEdit" or "animEntries" or "workflowRun" or "vmdSaveComposition" or "audioConvert" or "bankEvent";
    internal bool StageOnly { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record WorkflowStep(string Tool, string PackId, string Path, string SourceSha256, string TargetPath,
    JsonElement? Options = null);

internal sealed record AudioOptions(int Start = 0, int? End = null, float GainDb = 0, uint? Id = null);

internal sealed record VfxOptions(string Section, int Tier, string? Id, string? Property = null, string? Field = null,
    float? Value = null, bool Linked = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BoneLink(string Target, string Source);

internal sealed record TransferOptions(string SkeletonPackId, string SkeletonPath, string? MountPackId = null,
    string? MountPath = null, string? AttachBone = null, string? Direction = null, BoneLink[]? Links = null, bool RelativeScale = true);

internal sealed record RigOptions(int? BoneId = null, string? InversePath = null, int[]? VertexIds = null,
    int[]? BoneIndices = null, float[]? Weights = null);

internal sealed record EntryOptions(int Index, string Action, string? ReplacementPackId, string? ReplacementPath, string? NewName = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProjectFile(string PackId, string Path, string? TargetPath = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiptFile(string Path, string Sha256);

internal sealed record ProjectCopyOptions(ProjectFile[] Files, bool IncludeDependencies, bool IncludeExternal);

internal sealed record TextureOptions(int Size, string Channel);

internal sealed record GeometryOptions(string Operation, int[]? Ids, float[]? UvOffset = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record VariantChoice(string SlotKey, int CandidateNodeId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record VariantEdit(int NodeId, string Action, string? Model = null, string? Definition = null,
    string? Name = null, string? AttachPoint = null, float? Probability = null, string? ImposterModel = null,
    string? DecalDiffuse = null, string? DecalNormal = null);

internal sealed record SyncOptions(string[]? Slots, bool IncludeAlpha, bool IncludeEmissive, bool Automatic);

internal sealed record MaterialPatch(Dictionary<string, string>? Textures, bool? UseAlpha,
    float? EmissiveStrength, float[]? EmissiveTint);

internal sealed record PreviewOptions(int Size, float Yaw, float Pitch, bool IncludeReferences,
    float[]? Center, float? Distance, int? Lod, bool MultiView = false, Guid? CompareTo = null);

internal sealed record Reply(JsonElement? Data = null, string? Error = null, byte[]? Png = null);

internal static class Protocol
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static string Prefix
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            return $"AssetEditorMCP.v1.{user.User!.Value}.";
        }
    }

    internal static bool StandardPlugin(string? folder) => folder != null &&
        Path.TrimEndingDirectorySeparator(folder).Equals(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AssetEditor", "Plugins", "asset-editor-mcp"),
            StringComparison.OrdinalIgnoreCase);

    internal static string RoleMarker(int pid, long start, string role) =>
        $@"Local\{Prefix}role.{pid}.{start}.{role}";

    internal static string ClientMarker(Guid id) => $@"Local\{Prefix}client.{id:N}";

    internal static bool Signalled(string marker)
    {
        if (!EventWaitHandle.TryOpenExisting(marker, out var handle)) return false;
        using (handle) return handle.WaitOne(0);
    }

    internal const int MaxFrame = 2 * 1024 * 1024;

    internal static async Task SendAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        Validate(payload.Length);
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, payload.Length);
        await stream.WriteAsync(size, token);
        await stream.WriteAsync(payload, token);
        await stream.FlushAsync(token);
    }

    internal static async Task<T> ReceiveAsync<T>(Stream stream, CancellationToken token)
    {
        var size = new byte[4];
        await stream.ReadExactlyAsync(size, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(size);
        Validate(length);
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token);
        return JsonSerializer.Deserialize<T>(payload, Json) ?? throw new InvalidDataException("Empty message.");
    }

    private static void Validate(int length)
    {
        if (length is < 1 or > MaxFrame)
            throw new InvalidDataException("Message outside 1 byte to 2 MiB. Request less data.");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MetaChange(string Action, int? Index = null, Dictionary<string, JsonElement>? Fields = null,
    int? ToIndex = null, string? Tag = null, int? Version = null, string? Layout = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record VertexWeight(int VertexId, int[] BoneIndices, float[] Weights);
internal sealed record WrapOptions(string[] FromNodeIds, int[]? VertexIds, float? MaxDistance);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MotionKey(int Bone, int Frame, float[]? Translation = null, float[]? Rotation = null);
internal sealed record MotionEdits(MotionKey[] Keys, bool Interpolate);
internal sealed record AnimationExport(string PackId, string Path, string FileName);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SurfaceRow(int VertexId, float[]? Position = null, float[]? Uv = null, float[]? Uv1 = null, float[]? Normal = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SurfaceOptions(SurfaceRow[]? Rows = null, bool Normals = false, bool Tangents = false,
    string[]? FitTo = null, float Blend = 1, float Offset = 0, float? MaxDistance = null, int[]? VertexIds = null,
    bool BakePose = false);

internal sealed record RigExportOptions(string[]? AnimationPaths, bool Materials);
internal sealed record RigImportOptions(bool Meshes, bool Materials, bool Animations, string? NewSkeletonName);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BoneDefinition(string Name, int ParentId, int? SourceId = null, float[]? Translation = null, float[]? Rotation = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DataChange(string Pointer, JsonElement Value, string Action = "set");

internal sealed record PlaybackOptions(double? Seconds, bool? Loop, double? Speed);

internal sealed record BankSource(string PackId, string Path);

internal sealed record PluginChange(bool? Enabled, Dictionary<string, JsonElement>? Values, bool Isolated = false);

internal sealed record PinOptions(string FromNodeId, int VertexId);

internal sealed record TrackOptions(string? TrackId, string? Label, string? MeshPath, string? AnimationPath,
    string? MetaPath, string? PersistentPath, float[]? Translation, float[]? RotationDegrees, double? Start, double? InPoint,
    double? OutPoint, double? Speed, bool? Visible, bool? Loop, int? Index, double? Seconds);
internal sealed record MarketOptions(string? PluginId, string? FileName, bool Isolated);
internal sealed record GitOptions(string? Repository, string[]? Paths, string? Message, string? Name, string? Remote,
    string? NewName = null, string? Revision = null, string? SourceTag = null, string? Area = null,
    string? AuthorName = null, string? AuthorEmail = null, bool IncludeNew = false, bool RestoreIndex = false,
    string? Resolution = null, bool? Entire = null);
internal sealed record BankObjectOptions(uint Id, string? Pointer, JsonElement? Value);

internal sealed record SelectionOptions(string? NodeId, int[]? Ids, int[][]? Edges, bool Weld, float Falloff, string Mode);
internal sealed record ArrangeOptions(string? Name, float Ratio, bool Weld, bool Descending);
internal sealed record RenderOptions(bool? BackfaceCulling = null, bool? LargeSceneCulling = null,
    bool? ShowGrid = null, float[]? GridColour = null, float? LightIntensity = null, float[]? LightColour = null,
    float? EnvironmentY = null, float? DirectX = null, float? DirectY = null, float[]? Faction0 = null,
    float[]? Faction1 = null, float[]? Faction2 = null);
internal sealed record CameraOptions(float[]? LookAt, float? Yaw, float? Pitch, float? Zoom, float? OrthoSize, string? Projection);
internal sealed record PanelOptions(string Path, JsonElement? Value, string? ItemPath);
internal sealed record BindOptions(int Slot, string? MeshPath, string? AnimationPath);
internal sealed record FrameRange(int At, int Count, int From, string? DonorPackId, string? DonorPath, int[]? Bones);
internal sealed record ElementOptions(string? Name, string? AssetPath);
