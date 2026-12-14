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
    float[]? Ratios = null, bool Rebuild = false, bool IssuesOnly = false, string[]? ModelPaths = null,
    string? SourceSha256 = null, VariantEdit[]? Changes = null, SyncOptions? Sync = null,
    int[]? CandidateNodeIds = null, string? AnimationPath = null, int? Frame = null,
    VariantChoice[]? Choices = null, bool FindMatches = false, Guid? SessionId = null, string? ClientKey = null,
    GeometryOptions? Geometry = null, TextureOptions? Texture = null, ProjectCopyOptions? Project = null,
    ReceiptFile[]? Receipt = null, int Part = 0, int? LastFrame = null, EntryOptions? Entry = null,
    RigOptions? Rig = null, TransferOptions? Transfer = null, VfxOptions? Vfx = null, float? Duration = null,
    AudioOptions? Audio = null, WorkflowStep[]? Steps = null)
{
    // Internal execution mode only, never accepted from the transport.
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

internal sealed record EntryOptions(int Index, string Action, string? ReplacementPackId, string? ReplacementPath);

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
