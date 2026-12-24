using System.Collections;
using System.Reflection;
using System.Windows.Input;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Only non-modal commands reviewed against the matching host source. File actions use separate adapters.
    private static readonly Dictionary<string,string> PanelCommands = new()
    {
        ["BMD_Editor"] = "Undo Redo DeleteSelected GizmoTranslate GizmoRotate GizmoScale GizmoOff",
        ["Csc_Editor"] = "Undo Redo PlayPause Stop FocusSelected ResetView LookThroughCamera DetachSelected GizmoOff GizmoTranslate GizmoRotate GizmoScale ElementTimelineClick",
        ["Vfx_Editor"] = "Undo Redo AddProperty RemoveProperty AddModifier RemoveModifier CopyUltraBlock DuplicateEmitter NewEmitter RenameEmitter RemoveEmitter AddReference RemoveReference AddOverride RemoveOverride AllOverridesOn AllOverridesOff AddChannel RemoveChannel AddKey DeleteKey ClearModel",
        ["AnimationPack_Editor"] = "Undo Redo",
        ["Meta_Editor"] = "Undo Redo MoveUpAction MoveDownAction",
        ["SuperView_Editor"] = "Undo Redo UndoEditIn3D RedoEditIn3D FocusSelectedTag ClearAuraVfx ClearWeaponVfx MoveUpAction MoveDownAction",
        ["XML_CampaginBin_Edtior"] = "Undo Redo AddPersistentMetaData RemovePersistentMetaData AddPose RemovePose AddDock RemoveDock AddIdle RemoveIdle AddPorthole RemovePorthole AddSelection RemoveSelection AddTransition RemoveTransition AddAction RemoveAction AddUnknown RemoveUnknown AddLocomotion RemoveLocomotion",
        ["Twui_Editor"] = "ApplyHierarchyFilter ToggleSelected",
        ["Audio_Editor"] = "Undo Redo ClearText CollapseOrExpandTree ResetFilters ResetSearchQuery SetRecommendedVOSettings",
        ["AudioExplorer_Editor"] = "LoadAudioRepositoryForSelectedLanguages",
        ["MusicProject_Editor"] = "Undo Redo RemoveAudio",
        ["Kitbash_Editor"] = "FirstFrame PrivFrame NextFrame LastFrame PausePlay RefreshCameraValues ClearAffectedMeshCollection AddSelectionToAffectMeshCollection ClearSourceMeshes AddFromSelection RevertLodSettingsToDefaults",
        ["AnimationRetarget_Editor"] = "ResetSelectedBone ClearRelativeBone ClearMeshBonesFilter ClearParentModelBonesFilter",
        ["VisualSkeletonEditor"] = "Undo Redo",
        ["AnimationKeyFrame_Editor"] = "Undo Redo"
    };

    private static readonly Dictionary<string,string> PanelMethods = new()
    {
        ["VisualSkeletonEditor"] = "FocusSelectedBoneAction CreateBoneAction DuplicateBoneAction DeleteBoneAction BakeSkeletonAction",
        ["AnimationKeyFrame_Editor"] = "Pause EnterSelectMode EnterMoveMode EnterRotateMode SelectPreviousBones DuplicateFrame ResetDuration ApplyDuration ResetInterpolationSlider SelectFrameAInterpolation SelectFrameBInterpolation",
        ["SuperView_Editor"] = "RefreshAction"
    };

    private const string PlaybackMethods = "SetAnimationFirstFrame SetAnimationLastFrame SetAnimationNextFrame SetAnimationPrivFrame ToggleAnimationPausePlay";
    private const string Gizmos = "SelectGizmoMode MoveGizmoMode RotateGizmoMode ScaleGizmoMode ScaleGizmoUp ScaleGizmoDown";
    private static IEnumerable<string> Words(string? names) => names?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
    private static bool CommandAllowed(string editor, string name) =>
        Words(PanelCommands.GetValueOrDefault(editor)).Any(x => x+"Command" == name);

    private static IEnumerable<string> Methods(string editor, object obj)
    {
        var allowed = obj is IEditorInterface ? Words(PanelMethods.GetValueOrDefault(editor)) : Words(PlaybackMethods);
        return allowed.Where(n => obj.GetType().GetMethod(n, BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes) != null);
    }

    private static IEnumerable<string> SpecialActions(string editor) => editor switch
    {
        "Kitbash_Editor" => Words(Gizmos),
        "Csc_Editor" => ["Reparent","DeleteSubtree"],
        _ => []
    };

    private void RunSpecial(IEditorInterface tab, string editor, string name, object? argument)
    {
        if (editor == "Kitbash_Editor")
        {
            var commands = (IDictionary)RequiredPart(RequiredPart(tab,"MenuBar"),"_uiCommands");
            var type = commands.Keys.Cast<Type>().Single(t => t.Name == name + "Command");
            Adapter(commands[type]!, "TriggerInternal");
            return;
        }
        var vm = RequiredPart(tab, "SelectedElement");
        if (!(bool)RequiredPart(tab,"ManifestEditable")) throw new InvalidOperationException("Read-only scene structure.");
        if (name == "Reparent")
        {
            Adapter(tab,"ReparentElement",vm,argument);
            return;
        }
        var node = RequiredPart(vm,"Element");
        if ((bool)RequiredPart(node,"IsExternal") || (bool)RequiredPart(node,"IsNested"))
            throw new InvalidOperationException("Nested or referenced elements cannot be deleted here.");
        void Remove(object element)
        {
            foreach (var child in (IEnumerable)RequiredPart(element,"Children")) Remove(child);
            Adapter(RequiredPart(tab,"_sceneBuilder"),"RemoveElement",RequiredPart(element,"Id"));
        }
        Adapter(tab, "RunAsOneStep", (Action)(() =>
        {
            Remove(node);
            Adapter(RequiredPart(tab,"SceneData"), "RemoveElementSubtree", node);
            tab.GetType().GetMethod("RemoveVm", BindingFlags.Static|BindingFlags.NonPublic)!
                .Invoke(null,[RequiredPart(tab,"RootElements"),vm]);
            tab.GetType().GetProperty("SelectedElement")!.SetValue(tab,null);
        }));
    }

    private static void CheckPanelAction(IEditorInterface tab, string editor, string name)
    {
        if (editor == "AnimationKeyFrame_Editor" &&
            !(bool)RequiredPart(RequiredPart(tab,"HasAnimation"),"Value"))
            throw new InvalidOperationException("Load a keyframe animation first.");
        if (name == "ApplyDuration" && (!float.TryParse((string)RequiredPart(tab,"FramesDurationInSeconds"),out var seconds) ||
            !float.IsFinite(seconds) || seconds <= 0)) throw new ArgumentException("Use a positive duration.");
        if (editor == "VisualSkeletonEditor" && name.EndsWith("BoneAction"))
            _ = RequiredPart(tab,"SelectedBone");
        if (name == "DeleteSelectedCommand" && editor == "BMD_Editor" && !(bool)RequiredPart(tab,"CanDeleteSelection"))
            throw new InvalidOperationException("Choose an editable BMD element first.");
        if (name is "UndoCommand" or "RedoCommand" && tab.GetType().GetProperty(name == "UndoCommand" ? "CanUndo" : "CanRedo")?.GetValue(tab) is false)
            throw new InvalidOperationException("History unavailable.");
    }
}
