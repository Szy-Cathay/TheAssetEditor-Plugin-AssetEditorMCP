using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using GameWorld.Core.Animation;
using Microsoft.Xna.Framework;
using Shared.ByteParsing;
using Shared.Core.Games;
using Shared.GameFormats.Animation;
using Shared.GameFormats.RigidModel.Transforms;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private const string InverseExtension = ".bone_inv_trans_mats";

    private static GameSkeleton BindSkeleton(AnimationFile file)
    {
        var parts = file.AnimationParts;
        var count = file.Bones.Length;
        if (parts.Count != 1 || parts[0].DynamicFrames.Count == 0)
            throw new ArgumentException("Use a single-part bind skeleton with one or more identical full frames.");
        if (file.Bones.Any(b => b.ParentId >= b.Id))
            throw new ArgumentException("Expected each parent before its children.");
        if (file.Bones.Any(b => string.IsNullOrWhiteSpace(b.Name)) ||
            file.Bones.Select(b => b.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != count)
            throw new ArgumentException("Use a bind skeleton with unique, nonempty bone names.");
        if (file.Bones.Any(b => parts[0].TranslationMappings[b.Id].FileWriteValue != b.Id ||
                                 parts[0].RotationMappings[b.Id].FileWriteValue != b.Id))
            throw new ArgumentException("Use a bind skeleton with full ordered channels.");
        var pose = parts[0].DynamicFrames[0];
        if (parts[0].DynamicFrames.Any(f => !f.Transforms.SequenceEqual(pose.Transforms) || !f.Quaternion.SequenceEqual(pose.Quaternion)))
            throw new ArgumentException("Bind frames must be identical.");
        var skeleton = new GameSkeleton(file, new AnimationPlayer());
        for (int i = 0; i < count; i++)
        {
            var size = skeleton.Rotation[i].LengthSquared();
            var matrix = skeleton.GetWorldTransform(i);
            if (size is < .98f or > 1.02f || !MatrixValues(matrix).All(float.IsFinite) || Math.Abs(matrix.Determinant()) < 1e-6)
                throw new InvalidDataException($"Invalid bind transform at bone {i}.");
        }
        return skeleton;
    }

    private static float[] MatrixValues(Matrix m) => [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];

    private object InspectRig(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 128)
            throw new ArgumentException("Use offset >= 0 and limit 1-128.");
        var bytes = SourceOfType(r, ".anim");
        var file = AnimationLayout.Parse(bytes).File;
        var skeleton = BindSkeleton(file);
        var computed = skeleton.CreateInvMatrixFile();
        object? inverse = null;
        if (r.Rig?.InversePath is { } path)
        {
            var data = SourceOfType(r with { Path = path }, InverseExtension, 8 + 256 * 48);
            if (data.Length != 8 + skeleton.BoneCount * 48 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) != skeleton.BoneCount)
                throw new InvalidDataException("Inverse bind matrix count or file size disagrees with the skeleton.");
            var actual = AnimInvMatrixFile.Create(new ByteChunk(data));
            // The wire format stores only rows 1..3. AE reconstructs the last row as (0, 0, 0, 1).
            var errors = actual.MatrixList.Select((m, i) => MatrixValues(m).Take(12).Zip(MatrixValues(computed.MatrixList[i]),
                (a, b) => Math.Abs(a - b)).ToArray()).ToArray();
            if (errors.SelectMany(row => row).Any(x => !float.IsFinite(x)))
                throw new InvalidDataException("Non-finite inverse bind matrices.");
            inverse = new { path, sha256 = AssetData.Hash(data), actual.Version, maxAbsoluteError = errors.Max(row => row.Max()),
                tolerance = .001f, outsideTolerance = errors.Count(row => row.Max() > .001f) };
        }
        var bones = file.Bones.Skip(r.Offset).Take(r.Limit).Select(b =>
        {
            var q = skeleton.Rotation[b.Id];
            return new { b.Id, b.Name, b.ParentId, translation = Values(skeleton.Translation[b.Id]),
                rotation = new[] { q.X, q.Y, q.Z, q.W }, worldPosition = Values(skeleton.GetWorldTransform(b.Id).Translation) };
        }).ToArray();
        return new
        {
            r.PackId, path = Paths.Asset(r.Path), sourceSha256 = AssetData.Hash(bytes), file.Header.Version,
            skeleton.SkeletonName, skeleton.BoneCount, inverse, bones,
            nextOffset = r.Offset < skeleton.BoneCount - bones.Length ? r.Offset + bones.Length : (int?)null
        };
    }

    private object EditRig(Request r)
    {
        var data = SourceOfType(r, ".anim");
        var sourceSha256 = AssetData.Hash(data);
        if (!string.Equals(sourceSha256, r.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refresh ae_skeleton_inspect and review the bone ID.");
        var file = AnimationLayout.Parse(data).File;
        var rig = BindSkeleton(file);
        var offset = Vector(r.Translation, Vector3.Zero, "translation");
        if (file.Header.Version is not (7 or 8) || r.Rig?.BoneId is not int bone || bone < 0 || bone >= rig.BoneCount ||
            offset == Vector3.Zero || offset.Length() > 10000f)
            throw new ArgumentException("Use a v7/v8 skeleton, valid boneId and nonzero local translation up to 10000.");
        var path = Paths.Asset(r.TargetPath);
        var name = Path.GetFileNameWithoutExtension(path);
        if (Path.GetExtension(path) != ".anim" || name.Length is 0 or > 100 ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
            throw new ArgumentException("Use a new .anim name with ASCII letters, digits, dash or underscore.");
        var invPath = Path.ChangeExtension(path, InverseExtension);
        var position = rig.Translation[bone] + offset;
        file.Header.SkeletonName = name;
        foreach (var frame in file.AnimationParts[0].DynamicFrames)
            frame.Transforms[bone] = new RmvVector3(position.X, position.Y, position.Z);
        var animation = AnimationFile.ConvertToBytes(file);
        // Generate the inverse from the actual encoded positions, including any packing error.
        var stored = BindSkeleton(AnimationLayout.Parse(animation).File);
        if (!stored.BoneNames.SequenceEqual(rig.BoneNames) || stored.Translation[bone] == rig.Translation[bone] ||
            Vector3.Distance(stored.Translation[bone], position) > .001f)
            throw new InvalidDataException("Bone offset did not survive encoding within 0.001.");
        var inverse = stored.CreateInvMatrixFile().GetBytes();
        var target = Editable(r.TargetPackId);
        ReceiptFile[] receipt = [new(path, AssetData.Hash(animation)), new(invPath, AssetData.Hash(inverse))];
        var status = CheckReceipt(target, receipt);
        foreach (var item in status)
        {
            if (item.Status == "missing")
                CheckNewAsset(target, item.Path);
            else if (item.Status != "matching")
                throw new IOException($"Destination conflict: {item.Path}");
        }
        var plan = new
        {
            r.PackId, path = Paths.Asset(r.Path), sourceSha256, r.TargetPackId, targetPath = path, skeletonName = name,
            boneId = bone, boneName = rig.BoneNames[bone], before = Values(rig.Translation[bone]), after = Values(stored.Translation[bone]),
            affectedDescendants = rig.GetAllChildBones(bone).Count, status, receipt,
            writesImmediately = target.ContainerType == PackFileContainerType.SystemFolder
        };
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(plan, Protocol.Json));
        if (r.Confirm && !string.Equals(planSha256, r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Review the current skeleton plan before confirming.");
        if (r.Confirm)
        {
            try
            {
                foreach (var item in status.Where(s => s.Status == "missing"))
                {
                    if (Editable(r.TargetPackId) != target)
                        throw new InvalidOperationException("Target pack changed.");
                    CheckNewAsset(target, item.Path);
                    Write(new("rigEdit", r.TargetPackId, item.Path), item.Path == path ? animation : inverse);
                }
                if (CheckReceipt(target, receipt).Any(s => s.Status != "matching"))
                    throw new IOException("Skeleton pair verification failed.");
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                return new Reply(JsonSerializer.SerializeToElement(new { state = "interrupted", plan, planSha256, receipt,
                    error = ex.Message, recovery = "Verify receipt with ae_project_verify and replan. Existing matching assets will be skipped." },
                    Protocol.Json), Error: ex.Message);
            }
        }
        return new { plan, planSha256, receipt, applied = r.Confirm };
    }

    private object RigStructure(Request r)
    {
        var data = SourceOfType(r, ".anim");
        var digest = AssetData.Hash(data);
        RequireSource(r, digest);
        var file = AnimationLayout.Parse(data).File;
        var old = BindSkeleton(file);
        var rows = r.Options!.Value.Deserialize<BoneDefinition[]>(Protocol.Json)!;
        var path = Paths.Asset(r.TargetPath);
        var name = Path.GetFileNameWithoutExtension(path);
        if (file.Header.Version is not (7 or 8) || Path.GetExtension(path) != ".anim" || name.Length is 0 or > 100 ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-') || rows.Length is < 1 or > 256 ||
            rows.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
            throw new ArgumentException("Expected v7/v8, a new ASCII skeleton filename and 1-256 unique bones.");
        var frame = new AnimationFile.Frame();
        var part = file.AnimationParts[0];
        file.Header.SkeletonName = name;
        file.Bones = new AnimationFile.BoneInfo[rows.Length];
        part.TranslationMappings.Clear();
        part.RotationMappings.Clear();
        part.V8Packing = null;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.ParentId < -1 || row.ParentId >= i || string.IsNullOrWhiteSpace(row.Name) ||
                row.Name.Any(c => c < 32 || c > 126) || row.SourceId is int s && (uint)s >= old.BoneCount)
                throw new ArgumentException($"Invalid bone, source or parent at {i}.");
            file.Bones[i] = new() { Name = row.Name, Id = i, ParentId = row.ParentId };
            var p = Vector(row.Translation, row.SourceId is int t ? old.Translation[t] : Vector3.Zero, "translation");
            var q = row.SourceId is int b ? old.Rotation[b] : Quaternion.Identity;
            if (row.Rotation is float[] a)
            {
                if (a.Length != 4 || !a.All(float.IsFinite) || a.Sum(x => (double)x*x) is < 1e-12 or > 1e12)
                    throw new ArgumentException($"Invalid quaternion at {i}.");
                q = Quaternion.Normalize(new Quaternion(a[0], a[1], a[2], a[3]));
            }
            part.TranslationMappings.Add(new(i));
            part.RotationMappings.Add(new(i));
            frame.Transforms.Add(new(p.X,p.Y,p.Z));
            frame.Quaternion.Add(new(q.X,q.Y,q.Z,q.W));
        }
        for (int i = 0; i < part.DynamicFrames.Count; i++) part.DynamicFrames[i] = frame;
        var bytes = AnimationFile.ConvertToBytes(file);
        var decoded = AnimationLayout.Parse(bytes).File;
        var stored = BindSkeleton(decoded);
        if (!stored.BoneNames.SequenceEqual(rows.Select(x => x.Name)) ||
            !decoded.Bones.Select(b => b.ParentId).SequenceEqual(rows.Select(b => b.ParentId)))
            throw new InvalidDataException("Skeleton order or parent readback failed.");
        var inv = stored.CreateInvMatrixFile().GetBytes();
        var selected = new Dictionary<string, CopySource>(StringComparer.OrdinalIgnoreCase)
        {
            [path] = new(r.PackId!, r.Path!, AssetData.Hash(bytes), bytes),
            [Path.ChangeExtension(path, InverseExtension)] = new(r.PackId!, r.Path!, AssetData.Hash(inv), inv)
        };
        var details = new { r.Tool, sourceSha256 = digest, name, bones = rows.Length };
        return ApplySelection(r with { SourceSha256 = null }, Editable(r.TargetPackId), selected,
            selected.Keys.ToDictionary(k => k, _ => 1), details, 1, bytes.Length+inv.Length, steps: [details]);
    }
}
