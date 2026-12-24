using System.IO;
using System.Text.Json;
using Editors.Shared.Core.Common;
using Editors.Shared.Core.Common.BaseControl;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static bool HasSlots(string? id) => id is "AnimationKeyFrame_Editor" or "MountTool_Editor"
        or "AnimationRetarget_Editor" or "VisualSkeletonEditor" or "Vfx_Editor";

    private object BindGuide(Request r, Shared.Core.ToolCreation.IEditorInterface tab)
    {
        var preview = RequiredPart(tab,"_preview");
        object[] State() => [new { slot = 0, input = true, label = "Guide", mesh = tab.GetType().GetProperty("ModelName")!.GetValue(tab) }];
        if (r.Query == "list") return new { r.TabId, slots = State() };
        var o = r.Options!.Value.Deserialize<BindOptions>(Protocol.Json)!;
        if (r.Query != "load" || o.Slot != 0 || o.AnimationPath != null ||
            Path.GetExtension(Paths.Asset(o.MeshPath)) != ".rigid_model_v2" ||
            preview.GetType().GetProperty("Model")!.GetValue(preview) != null)
            throw new ArgumentException("Load one rigid model into an empty VFX guide slot.");
        var mesh = FileInPack(new("info",r.PackId,Paths.Asset(o.MeshPath)));
        var plan = new { r.TabId, r.PackId, o.MeshPath, meshHash = AssetData.Hash(AssetData.Read(mesh)), before = State() };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        Adapter(preview,"LoadModel",mesh);
        _ = RequiredPart(preview,"Model");
        tab.GetType().GetProperty("ModelName")!.SetValue(tab,mesh.Name);
        Adapter(tab,"ShowPreviewLines");
        return new { r.TabId, applied = true, planSha256 = hash, slots = State() };
    }

    private object BindScene(Request r)
    {
        var tab = ActiveTab(r,true);
        var id = Registration(tab)?.Id.Value;
        if (id == "Vfx_Editor") return BindGuide(r,tab);
        if (!HasSlots(id) || tab is not EditorHostBase host || host.GameWorld == null)
            throw new ArgumentException("Select a loaded Keyframe, Mount, Retarget or Skeleton tab.");
        var o = r.Options!.Value.Deserialize<BindOptions>(Protocol.Json)!;
        var skeleton = id == "VisualSkeletonEditor";
        var rows = host.SceneObjects;
        // The generated retarget preview is an output, never a user input.
        bool Input(int i) => id != "AnimationRetarget_Editor" || i < 2;
        object State() => rows.Select((v,i) => new { slot = i, input = Input(i), label = v.Data.Description,
            mesh = v.Data.MeshName.Value, animation = v.Data.AnimationName.Value,
            skeleton = v.Data.Skeleton?.SkeletonName, frames = v.Data.AnimationClip?.DynamicFrames.Count ?? 0 }).ToArray();
        if (r.Query == "list") return new { r.TabId, slots = State() };
        if (r.Query != "load" || (uint)o.Slot >= rows.Count || !Input(o.Slot) ||
            tab is ISaveableEditor { HasUnsavedChanges: true } || o.AnimationPath == null && o.MeshPath == null ||
            skeleton && o.AnimationPath != null)
            throw new ArgumentException("Use load on an unmodified input slot. Skeleton only accepts a reference mesh.");
        var asset = rows[o.Slot].Data;
        if (asset.AnimationClip != null || o.MeshPath != null && asset.ModelNode != null)
            throw new InvalidOperationException("Use a fresh input slot to avoid replacing an existing model or motion.");
        var path = o.MeshPath == null ? null : Paths.Asset(o.MeshPath);
        if (path != null && Path.GetExtension(path) is not (".wsmodel" or ".rigid_model_v2" or ".variantmeshdefinition"))
            throw new ArgumentException("Use a supported mesh path.");
        var mesh = path == null ? null : FileInPack(new("info",r.PackId,path));
        var clip = o.AnimationPath == null ? null : FileInPack(new("info",r.PackId,Paths.Asset(o.AnimationPath)));
        var motion = clip == null ? null : ReadMotion(r.PackId,o.AnimationPath);
        var plan = new { r.TabId, r.PackId, options = o, meshHash = mesh == null ? null : AssetData.Hash(AssetData.Read(mesh)),
            motion = motion?.Source, before = State() };
        var hash = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256 = hash, applied = false };
        ConfirmPlan(r,hash);
        var builder = scopes.GetRequiredService<SceneObjectEditor>(tab);
        if (mesh != null)
        {
            builder.SetMesh(asset,mesh,!skeleton);
            if (asset.ModelNode == null) throw new InvalidDataException("Model was not loaded.");
        }
        if (clip != null)
        {
            if (asset.Skeleton == null || !asset.Skeleton.BoneNames.SequenceEqual(motion!.Skeleton.BoneNames))
                throw new InvalidDataException("Select a matching model skeleton. Inspect slots before retrying.");
            builder.SetAnimation(asset,clip,o.AnimationPath!);
            if (asset.AnimationClip == null) throw new InvalidDataException("No motion loaded.");
        }
        host.Player.RefreshAsset(asset);
        return new { r.TabId, applied = true, planSha256 = hash, slots = State() };
    }
}
