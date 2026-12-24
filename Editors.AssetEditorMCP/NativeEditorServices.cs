using System.Collections;
using System.Data;
using System.IO;
using System.Text.Json;
using Editors.Shared.Core.Common.BaseControl;
using GameWorld.Core.Animation;
using Microsoft.Extensions.DependencyInjection;
using Shared.ByteParsing;
using Shared.Core.Events;
using Shared.Core.PackFiles.Models;
using Shared.Core.ToolCreation;
using Shared.GameFormats.AnimationPack;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private IEnumerable<NativeEntry> EditorServiceEntries(IEditorInterface? tab)
    {
        if (tab == null)
        {
            yield return new("editor/window","CreateWindow","editor",true,
                [new("file",typeof(PackFile)),new("editorId",typeof(string),true)],values =>
                {
                    var editor = values[1] is string id ? Editor(id).Id : (EditorId?)null;
                    var window = editors.CreateWindow((PackFile)values[0]!,editor)
                        ?? throw new InvalidOperationException("No matching window editor.");
                    return window.ShowDialog();
                });
            if (BuiltinAssembly("campaign-animation-set-editor") != null)
            {
                yield return new("campaign/fragments","GetGenericAnimationSets","campaign",false,
                    [new("source",typeof(PackFile)),new("query",typeof(string),true,""),new("offset",typeof(int),true,0)],
                    values =>
                    {
                        var offset = (int)values[2]!;
                        if (offset < 0) throw new ArgumentOutOfRangeException("offset");
                        var source = (PackFile)values[0]!;
                        var items = BattleFragments(source).Where(f => f.FullPath.Contains((string)values[1]!,StringComparison.OrdinalIgnoreCase))
                            .OrderBy(f => f.FullPath,StringComparer.Ordinal).Select(f => new { f.FullPath,f.SkeletonName }).ToArray();
                        return new { total = items.Length, items = items.Skip(offset).Take(100), sourceSha256 = AssetData.Hash(AssetData.Read(source)) };
                    });
                NativeArg[] common = [new("source",typeof(PackFile)),new("sourceSha256",typeof(string)),
                    new("targetPackId",typeof(string)),new("targetPath",typeof(string))];
                yield return new("campaign/freeze","FreezeRootBoneCommand","campaign",false,common,
                    args => CampaignOutput(args,false));
                yield return new("campaign/generate","GenerateFromBattleSetCommand","campaign",false,
                    [..common,new("fragment",typeof(string)),new("freezeRider",typeof(bool),true,false),
                        new("forceGround",typeof(bool),true,false)],args => CampaignOutput(args,true));
            }
            yield break;
        }
        yield return new("editor/reorder","Drop","editor",false,
            [new("target",typeof(IEditorInterface)),new("after",typeof(bool),true,false)],
            values => editors.Drop(tab,(IEditorInterface)values[0]!, (bool)values[1]!),tab);
        if (tab is IHasOpenFiles openedFiles && tab is IFileEditor or IMultiFileEditor)
            yield return new("editor/reload","ReloadFile","editor",tab is not ISaveableEditor,[new("file",typeof(PackFile))],values =>
            {
                var file = (PackFile)values[0]!;
                if (!openedFiles.OpenFiles.Contains(file) || tab is ISaveableEditor { HasUnsavedChanges: true })
                    throw new InvalidOperationException("Only a clean file already open in the selected editor can be reloaded.");
                if (tab is IMultiFileEditor multiple) multiple.ReloadFile(file,file);
                else ((IFileEditor)tab).LoadFile(file);
                return TabInfo(tab);
            },tab);
        if (tab is IAcceptsImportedFile imports)
            yield return new("editor/canImport","CanImport","editor",false,[new("file",typeof(PackFile))],
                values => imports.CanImport((PackFile)values[0]!),tab);

        // Audio Editor registers this family by interface only. Let its own factory choose
        // the command based on MutationType and AudioProjectTreeNodeType.
        if (Registration(tab)?.Id.Value != "Audio_Editor") yield break;
        var assembly = tab.GetType().Assembly;
        const string prefix = "Editors.Audio.AudioEditor.Commands.AudioProjectMutation.";
        var contract = assembly.GetType(prefix+"IAudioProjectMutationUICommand",true)!;
        var factoryType = assembly.GetType(prefix+"IAudioProjectMutationUICommandFactory",true)!;
        var provider = scopes.GetRequiredService<IServiceProvider>(tab);
        var factory = provider.GetRequiredService(factoryType);
        foreach (var operation in provider.GetServices(contract).OfType<IAeCommand>())
        {
            var action = contract.GetProperty("Action")!.GetValue(operation);
            var node = contract.GetProperty("NodeType")!.GetValue(operation);
            yield return new($"audio/{node}/{action}",operation.GetType().Name,"audioMutation",true,
                [new("row",typeof(DataRow))],values =>
                {
                    var cmd = (IAeCommand)factoryType.GetMethod("Create")!.Invoke(factory,[action,node])!;
                    contract.GetMethod("Configure")!.Invoke(cmd,values);
                    cmd.Execute();
                    return null;
                });
        }
    }

    private object? NativeEditorReference(IEditorInterface tab,Type type,JsonElement value)
    {
        if (value.TryGetProperty("slot",out var slot) && tab is EditorHostBase host)
        {
            var index = slot.GetInt32();
            if ((uint)index >= host.SceneObjects.Count) throw new ArgumentException("Unknown editor slot.");
            var model = host.SceneObjects[index].Data;
            if (type == typeof(GameWorld.Core.Commands.Bone.Clipboard.BoneTransformClipboardData) &&
                model.AnimationClip is {} source && model.Skeleton is {} skeleton)
            {
                int start=value.GetProperty("startFrame").GetInt32(), end=value.GetProperty("endFrame").GetInt32();
                if (start<0 || end<=start || end>source.DynamicFrames.Count) throw new ArgumentOutOfRangeException("endFrame");
                return GameWorld.Core.Commands.Bone.Clipboard.AnimationClipboardCreator.CreateFrameClipboard(skeleton,source,start,end);
            }
            if (type == typeof(AnimationClip)) return model.AnimationClip;
            if (type == typeof(GameSkeleton)) return model.Skeleton;
            if (type == typeof(AnimationClip.KeyFrame) && model.AnimationClip is { } clip && value.TryGetProperty("frame",out var frame)
                && (uint)frame.GetInt32() < clip.DynamicFrames.Count) return clip.DynamicFrames[frame.GetInt32()];
        }
        if (type == typeof(DataRow) && Registration(tab)?.Id.Value == "Audio_Editor" &&
            value.TryGetProperty("audioRow",out var row))
        {
            var stateType = tab.GetType().Assembly.GetType("Editors.Audio.AudioEditor.Core.IAudioEditorStateService",true)!;
            var state = scopes.GetRequiredService<IServiceProvider>(tab).GetRequiredService(stateType);
            if (row.ValueKind == JsonValueKind.String && row.GetString() == "editor")
                return stateType.GetProperty("EditorRow")!.GetValue(state);
            var selected = (IList?)stateType.GetProperty("SelectedViewerRows")!.GetValue(state);
            if (selected != null && row.TryGetInt32(out var i) && (uint)i < selected.Count) return selected[i];
        }
        return null;
    }

    private IEnumerable<IAnimationBinGenericFormat> BattleFragments(PackFile source)
    {
        if (!source.Name.EndsWith(".animpack",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose an .animpack.");
        return AnimationPackSerializer.Load(source,packs).GetGenericAnimationSets();
    }

    private object CampaignOutput(object?[] args,bool battle)
    {
        var source = (PackFile)args[0]!;
        var data = AssetData.Read(source);
        if (!string.Equals(AssetData.Hash(data),(string)args[1]!,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Stale source. Inspect the asset again.");
        var packId = (string)args[2]!;
        var pack = Editable(packId);
        var path = Paths.Asset((string)args[3]!);
        var serviceType = BuiltinAssembly("campaign-animation-set-editor")!
            .GetType("Editors.CampaignAnimationSetEditor.Services.CampaignAnimationSetGeneratorService",true)!;
        var service = scopes.MainScope.GetRequiredService(serviceType);
        var writes = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        if (!battle)
        {
            if (!source.Name.EndsWith(".anim",StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".anim"))
                throw new ArgumentException("Choose an .anim source and a new .anim output.");
            var frames = AnimationLayout.Parse(data).FrameCount;
            var bytes = (byte[]?)serviceType.GetMethod("FreezeAnimationFile")!.Invoke(service,[source])
                ?? throw new InvalidOperationException("AE rejected this animation.");
            if (AnimationLayout.Parse(bytes).FrameCount != frames) throw new IOException("Animation frame count changed.");
            writes.Add(path,bytes);
        }
        else
        {
            if (!path.EndsWith(".bin")) throw new ArgumentException("Choose a new .bin output.");
            var fragment = BattleFragments(source).Single(x => string.Equals(x.FullPath,(string)args[4]!,StringComparison.OrdinalIgnoreCase));
            var result = serviceType.GetMethod("Generate")!.Invoke(service,
                [fragment,Path.GetFileNameWithoutExtension(path),args[5],args[6]])!;
            var bin = (CampaignAnimationBin)RequiredPart(result,"Bin");
            var bytes = CampaignAnimationBinLoader.Write(bin,Path.GetFileNameWithoutExtension(path));
            _ = CampaignAnimationBinLoader.Load(new ByteChunk(bytes));
            var used = CampaignAnimationBinLoader.ReadStringTable(bytes)
                .Where(name => name.EndsWith(".anim",StringComparison.OrdinalIgnoreCase))
                .Select(name => name.Replace('/','\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in (IEnumerable)RequiredPart(result,"PendingAnimationWrites"))
            {
                var name = Paths.Asset((string)RequiredPart(item,"Path"));
                if (!used.Contains(name)) continue;
                var motion = (byte[])RequiredPart(item,"Bytes");
                _ = AnimationLayout.Parse(motion);
                if (!writes.TryAdd(name,motion) && !writes[name].AsSpan().SequenceEqual(motion))
                    throw new IOException("Different generated clips have the same path.");
            }
            writes.Add(path,bytes);
        }
        foreach (var name in writes.Keys) CheckNewAsset(pack,name,true);
        return new { files = writes.Select(pair => Write(new("write",packId,pair.Key),pair.Value)).ToArray() };
    }
}
