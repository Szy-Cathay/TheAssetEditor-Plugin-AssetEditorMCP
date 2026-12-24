using System.Data;
using System.IO;
using System.Text.Json;
using GameWorld.Core.Components.Selection;
using GameWorld.Core.Rendering.Geometry;
using Shared.Core.ToolCreation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object? ExtendedReference(IEditorInterface? tab, Type type, JsonElement value)
    {
        if (type == typeof(IndexRemapping) && value.TryGetProperty("original",out var index))
        {
            int from=index.GetInt32(),to=value.GetProperty("replacement").GetInt32();
            if ((uint)from>255 || (uint)to>255) throw new ArgumentOutOfRangeException("replacement");
            return new IndexRemapping(from,to,true);
        }
        // A release note is an inert data argument for AE's skip-version dialog.
        // Never accept client-selected URLs, Markdown, binaries or an updater launch command.
        if (type.FullName=="Octokit.Release" && value.TryGetProperty("releaseVersion",out var version))
        {
            if (!Version.TryParse(version.GetString(),out var number)) throw new ArgumentException("Expected a numeric version.");
            var release=Activator.CreateInstance(type)!;
            foreach (var name in new[]{"Name","TagName"}) type.GetProperty(name)!.SetValue(release,number.ToString());
            type.GetProperty("PublishedAt")!.SetValue(release,DateTimeOffset.UnixEpoch);
            type.GetProperty("Body")!.SetValue(release,"Local version selection");
            return release;
        }
        if (tab==null) return null;
        if (type==typeof(BoneSelectionState) && value.TryGetProperty("motion",out var motion))
        {
            var file=ReadMotion(motion.GetProperty("packId").GetString(),motion.GetProperty("path").GetString());
            var frame=value.GetProperty("frame").GetInt32();
            if ((uint)frame>=file.Clip.DynamicFrames.Count) throw new ArgumentOutOfRangeException("frame");
            var selection=scopes.GetRequiredService<SelectionManager>(tab).GetState() as BoneSelectionState
                ?? throw new InvalidOperationException("Select bones first.");
            var snapshot=(BoneSelectionState)selection.Clone();
            snapshot.CurrentFrame=frame;
            snapshot.CurrentAnimation=file.Clip;
            snapshot.Skeleton=file.Skeleton;
            return snapshot;
        }
        if (Registration(tab)?.Id.Value!="Audio_Editor") return null;
        if (type==typeof(DataRow) && value.TryGetProperty("columns",out var fields))
        {
            var table=new DataTable();
            var values=new List<object>();
            foreach (var field in fields.EnumerateObject())
            {
                if (values.Count>=256 || field.Name.Length is <1 or >256) throw new ArgumentException("Invalid table columns.");
                table.Columns.Add(field.Name,typeof(string));
                values.Add(field.Value.GetString() ?? "");
            }
            if (values.Count==0) throw new ArgumentException("A nonempty row is required.");
            return table.Rows.Add(values.ToArray());
        }
        if (type.FullName=="Editors.Audio.AudioEditor.Presentation.Shared.Models.AudioFilesTreeNode" &&
            value.TryGetProperty("audioFile",out var wav))
        {
            var path=Paths.Exchange(exchange,wav.GetString(),false);
            if (!path.EndsWith(".wav",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Expected an exchange WAV.");
            var node=Activator.CreateInstance(type)!;
            type.GetProperty("FileName")!.SetValue(node,Path.GetFileName(path));
            type.GetProperty("FilePath")!.SetValue(node,path);
            var kind=type.GetProperty("Type")!;
            kind.SetValue(node,Enum.Parse(kind.PropertyType,"WavFile"));
            return node;
        }
        return null;
    }
}
