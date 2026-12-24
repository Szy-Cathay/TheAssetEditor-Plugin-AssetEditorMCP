using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Shared.ByteParsing;
using Shared.GameFormats.Wwise;
using Shared.GameFormats.Wwise.Hirc;
using Shared.GameFormats.Wwise.Hirc.V136;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static HircItem? DecodeObject(string path, BnkFile.Index index, byte[] record)
    {
        uint version = index.BankGeneratorVersion switch { 136 => 135, var v => v };
        if (version is not (112 or 135 or 2147483784)) return null;
        var item = HircItem.ReadData(path,new ByteChunk(record),version,index.LanguageId,true,0,record.Length);
        return item is UnknownHircItem || item.HasError ? null : item;
    }

    private static uint[]? HircLinks(HircItem? item)
    {
        static IEnumerable<uint> Nodes(ICAkDialogueEvent.IAkDecisionTree tree)
        {
            var pending = new Stack<ICAkDialogueEvent.IAkDecisionNode>();
            pending.Push(tree.GetDecisionTree());
            while (pending.TryPop(out var current))
            {
                var n = current.GetChildrenCount();
                if (n == 0) yield return current.GetAudioNodeId();
                for (int i = n-1; i>=0; --i) pending.Push(current.GetChildAtIndex(i));
            }
        }

        static IEnumerable<uint> Playlist(List<CAkMusicRanSeqCntr_V136.AkMusicRanSeqPlaylistItem_V136> list)
        {
            foreach (var entry in list)
            {
                if (entry.SegmentId != 0) yield return entry.SegmentId;
                foreach (var child in Playlist(entry.PlayList)) yield return child;
            }
        }
        IEnumerable<uint>? links = item switch
        {
            ICAkActorMixer mix => mix.GetChildren(),
            ICAkSwitchCntr sw => sw.SwitchList.SelectMany(x=>x.NodeIdList),
            ICAkRanSeqCntr random => random.GetChildren(),
            ICAkLayerCntr layer => layer.GetChildren(),
            ICAkMusicTrack track => track.GetChildren(),
            ICAkDialogueEvent dialogue => Nodes(dialogue.AkDecisionTree),
            CAkMusicSegment_V136 segment => segment.MusicNodeParams.Children.ChildIds,
            CAkMusicSwitchCntr_V136 music => Nodes(music.AkDecisionTree),
            CAkMusicRanSeqCntr_V136 sequence => Playlist(sequence.PlayList),
            ICAkEvent e => e.GetActionIds(), ICAkAction a => [a.GetChildId()], ICAkSound s => [s.GetSourceId()],
            _ => null
        };
        return links?.Where(i => i != 0).Distinct().ToArray();
    }

    // Only traverse data fields on AE's decoded HIRC types. Preserve headers, record sizes and all other entries.
    private sealed record BankField(string Key, object? Value, Action<object?>? Set);
    private static bool Primitive(object? value) => value != null && (value.GetType().IsPrimitive || value.GetType().IsEnum);
    private static IEnumerable<BankField> BankFields(object? target)
    {
        if (target is IList list)
        {
            for (int i=0; i<list.Count; i++)
            {
                int index=i;
                yield return new(i.ToString(),list[i],list.IsReadOnly ? null : v => list[index]=v);
            }
        }
        else if (target != null && !Primitive(target) && target is not string)
        {
            foreach (var p in target.GetType().GetProperties(BindingFlags.Public|BindingFlags.Instance)
                         .Where(p => p.GetMethod != null && p.DeclaringType != typeof(HircItem) && p.GetIndexParameters().Length==0))
            {
                var locked = p.SetMethod?.IsPublic != true || p.Name.EndsWith("Size") || p.Name.StartsWith("Num") ||
                    p.Name is "TreeDepth" or "ChildrenIdx" or "ChildrenCount";
                yield return new(p.Name,p.GetValue(target),locked ? null : v => p.SetValue(target,v));
            }
        }
    }

    private object BankObject(Request r)
    {
        CheckPage(r);
        var o = r.Options!.Value.Deserialize<BankObjectOptions>(Protocol.Json)!;
        var data = SourceOfType(r,".bnk");
        var index = BankIndex(r.Path!,data);
        var entry = index.HircEntries.Single(e=>e.Header.Id==o.Id);
        var start = checked((int)entry.Offset);
        var original = data.AsSpan(start,entry.Length).ToArray();
        HircItem Decode(byte[] record) => DecodeObject(r.Path!,index,record)
            ?? throw new InvalidDataException($"AE cannot decode {entry.Header.HircType} from BNK version {index.BankGeneratorVersion}.");
        var item = Decode(original);
        var pointer = o.Pointer ?? "";
        BankField Resolve(HircItem hirc)
        {
            BankField cursor = new("",hirc,null);
            if (pointer.Length > 0 && !pointer.StartsWith('/')) throw new ArgumentException("Use a JSON pointer.");
            foreach (var name in pointer.Split('/').Skip(1))
                cursor = BankFields(cursor.Value).Single(f=>Escape(f.Key)==name);
            return cursor;
        }
        var selected = Resolve(item);
        var sourceSha256 = AssetData.Hash(data);
        if (!o.Value.HasValue)
        {
            if (r.Confirm) throw new ArgumentException("Provide the new value.");
            var fields = BankFields(selected.Value).ToArray();
            return new { o.Id, kind=item.HircType.ToString(), index.BankGeneratorVersion, sourceSha256, pointer,
                value=Primitive(selected.Value)?selected.Value:null, total=fields.Length, targets=HircLinks(item),
                items=fields.Skip(r.Offset).Take(r.Limit).Select(f=>new { pointer=pointer+"/"+Escape(f.Key),
                    type=f.Value?.GetType().Name, value=Primitive(f.Value)?f.Value:null,
                    editable=Primitive(f.Value) && f.Set!=null, count=(f.Value as IList)?.Count }) };
        }
        RequireSource(r,sourceSha256);
        if (!Primitive(selected.Value) || selected.Set == null || !item.WriteData().AsSpan().SequenceEqual(original))
            throw new InvalidDataException("Select a writable scalar in a byte-stable HIRC record.");
        var type = selected.Value!.GetType();
        var next = o.Value.Value.Deserialize(type,Protocol.Json);
        if (next == null || (type.IsEnum && !Enum.IsDefined(type,next))) throw new ArgumentException("Invalid field value.");
        selected.Set(next);
        var changed = item.WriteData();
        if (changed.Length != original.Length || !Equals(Resolve(Decode(changed)).Value,next))
            throw new InvalidDataException("The record failed fixed-size readback.");
        var output = (byte[])data.Clone();
        changed.CopyTo(output,start);
        _ = BankIndex(r.TargetPath!,output);
        return NewAssetPlan(r, ".bnk", data, output, new { o.Id, pointer, before=selected.Value, after=next });
    }
}
