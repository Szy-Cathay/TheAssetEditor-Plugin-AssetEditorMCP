using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Editors.Shared.Core.Common;
using Editors.Shared.Core.Common.BaseControl;
using Editors.Shared.Core.Common.ReferenceModel;
using GameWorld.Core.Components;
using Microsoft.Xna.Framework;
using Shared.Core.PackFiles.Models;
using Shared.Core.ToolCreation;
using Shared.GameFormats.Animation;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private readonly ConditionalWeakTable<EditorHostBase, TrackClock> clocks = new();

    private sealed record Cue(double Start, double InPoint, double? OutPoint, double Speed, bool Visible, bool Loop,
        float[] Translation, float[] RotationDegrees)
    {
        internal static Cue Default => new(0,0,null,1,true,false,[0,0,0],[0,0,0]);
        internal Cue With(TrackOptions o)
        {
            var cue = new Cue(o.Start ?? Start, o.InPoint ?? InPoint, o.OutPoint ?? OutPoint, o.Speed ?? Speed,
                o.Visible ?? Visible, o.Loop ?? Loop, o.Translation ?? Translation, o.RotationDegrees ?? RotationDegrees);
            _ = Vector(cue.Translation, Vector3.Zero, "translation");
            _ = Vector(cue.RotationDegrees, Vector3.Zero, "rotationDegrees");
            if (cue.Start < 0 || cue.InPoint < 0 || cue.OutPoint <= cue.InPoint || cue.Speed <= 0 ||
                !double.IsFinite(cue.Speed) || cue.Speed > 1000) throw new ArgumentException("Check start, clip range and speed.");
            return cue;
        }
    }

    private sealed class TrackClock : BaseComponent
    {
        internal readonly Dictionary<SceneObject, Cue> Tracks = [];
        internal bool Playing;
        internal double Seconds;
        internal string? Error;
        public override void Update(GameTime gameTime)
        {
            if (!Playing) return;
            try { Seek(Seconds + gameTime.ElapsedGameTime.TotalSeconds); }
            catch (Exception e) { Playing = false; Error = e.Message; }
        }

        internal void Seek(double time)
        {
            Seconds = time;
            foreach (var (asset, cue) in Tracks)
            {
                var player = asset.Player;
                player.Pause();
                if (player.FrameCount() == 0) continue;
                var duration = player.GetAnimationLengthUs()/1e6;
                var end = Math.Min(cue.OutPoint ?? duration, duration);
                var relative = (Seconds - cue.Start) * cue.Speed;
                var span = end - cue.InPoint;
                asset.ParentNode.IsVisible = cue.Visible && relative >= 0 && span > 0 && (cue.Loop || relative <= span);
                if (span <= 0) continue;
                var current = cue.InPoint + (cue.Loop ? Math.Max(0, relative) % span : Math.Clamp(relative,0,span));
                player.CurrentFrame = (int)Math.Clamp(Math.Floor(current * 1e6 / Math.Max(1,player.AnimationClip.MicrosecondsPerFrame)), 0, player.FrameCount()-1);
                player.Refresh();
            }
        }
    }

    private object SuperTracks(Request r)
    {
        var tab = Tab(r.TabId);
        if (Registration(tab)?.Id.Value != "SuperView_Editor" || tab is not EditorHostBase host || host.GameWorld == null)
            throw new ArgumentException("Select an open SuperView tab.");
        var o = r.Options!.Value.Deserialize<TrackOptions>(Protocol.Json)!;
        var rows = host.SceneObjects;
        var clock = clocks.GetValue(host, h => h.GameWorld!.AddComponent(new TrackClock()));
        var root = rows.Single(v => v.Data.Id == "SuperViewRoot");
        object Snapshot() => rows.Select((v,i) => new { index = i, trackId = Id(v.Data), root = v == root,
            label = v.Data.Description, mesh = v.Data.MeshName.Value, animation = v.Data.AnimationName.Value,
            meta = v.Data.MetaData?.Name, persistent = v.Data.PersistMetaData?.Name,
            cue = clock.Tracks.GetValueOrDefault(v.Data), frames = v.Data.Player.FrameCount() }).ToArray();
        object Result() => new { r.TabId, clock.Seconds, clock.Playing, clock.Error, tracks = Snapshot(),
            frames = rows.Select(v => new { trackId = Id(v.Data), frame = v.Data.Player.CurrentFrame, visible = v.Data.ParentNode.IsVisible }),
            timelineItems = host.Player.TimelineItems.Count };
        if (r.Query == "list") return Result();
        if (r.Query is not ("load" or "add" or "edit" or "remove" or "seek" or "play" or "pause"))
            throw new ArgumentException("Unknown SuperView action.");
        if (!opened.TryGetValue(tab,out var origin) || origin.SessionId != r.SessionId ||
            tab is ISaveableEditor { HasUnsavedChanges: true } || editors.GetAllEditors().IndexOf(tab) != editors.GetCurrentEditor())
            throw new InvalidOperationException("Use an active, unmodified SuperView tab opened by this session.");
        var row = r.Query == "load" ? root : rows.SingleOrDefault(x => Id(x.Data) == o.TrackId);
        if (r.Query is "remove" or "edit" && (row == null || !clock.Tracks.ContainsKey(row.Data)))
            throw new ArgumentException("Select a loaded track by trackId.");
        if (r.Query == "remove" && row == root) throw new ArgumentException("Replace the primary track using load.");
        var add = r.Query == "add";
        if (o.Seconds < 0 || r.Query == "seek" && o.Seconds == null || o.Index < 0 || o.Index >= rows.Count + (add ? 1 : 0))
            throw new ArgumentException("Invalid seconds or index.");
        var cue = (row != null && !add && clock.Tracks.TryGetValue(row.Data,out var old) ? old : Cue.Default).With(o);
        var hashes = new Dictionary<string,string>();
        PackFile? Source(string? path, params string[] ext)
        {
            if (path == null) return null;
            var name = Paths.Asset(path);
            if (!ext.Contains(Path.GetExtension(name))) throw new ArgumentException($"Wrong extension: {name}.");
            var f = FileInPack(new("info",r.PackId,name));
            hashes[name] = AssetData.Hash(AssetData.Read(f));
            return f;
        }
        var mesh = Source(o.MeshPath,".wsmodel",".rigid_model_v2",".variantmeshdefinition");
        var clip = Source(o.AnimationPath,".anim");
        var meta = Source(o.MetaPath,".meta");
        var persistent = Source(o.PersistentPath,".meta");
        if (r.Query is "load" or "add")
        {
            if (mesh == null || clip == null) throw new ArgumentException("Supply meshPath and animationPath.");
            _ = AnimationFile.Create(clip);
        }
        else if (mesh != null || clip != null) throw new ArgumentException("Use add or load to bind files.");
        if (r.Query != "load" && (meta != null || persistent != null)) throw new ArgumentException("Load META on the root track.");
        var plan = new { r.TabId, r.Query, r.PackId, options = o, hashes, before = Snapshot() };
        var planSha256 = DigestPlan(plan);
        if (!r.Confirm) return new { plan, planSha256, applied = false };
        ConfirmPlan(r, planSha256);
        clock.Playing = false;
        clock.Error = null;
        void Remove(SceneObjectViewModel v)
        {
            host.Player.UnregisterAsset(v.Data);
            clock.Tracks.Remove(v.Data);
            v.Data.Player.MarkedForRemoval = true;
            v.Data.ParentNode.Parent?.RemoveObject(v.Data.ParentNode);
            host.GameWorld.RemoveComponent(v.Data);
            rows.Remove(v);
            v.Dispose();
        }
        if (r.Query == "remove") Remove(row!);
        if (r.Query is "add" or "load" or "edit")
        {
            var builder = scopes.GetRequiredService<SceneObjectEditor>(tab);
            var label = o.Label ?? (add ? $"Track {rows.Count+1}" : row!.Data.Description);
            if (add)
            {
                row = scopes.GetRequiredService<SceneObjectViewModelBuilder>(tab).CreateAsset(Guid.NewGuid().ToString("N"),true,label,Color.Black,null);
                rows.Add(row);
            }
            var asset = row!.Data;
            try
            {
                if (mesh != null && clip != null)
                {
                    builder.SetMesh(asset,mesh);
                    if (asset.ModelNode == null) throw new InvalidDataException("AE could not load the model.");
                    builder.SetAnimation(asset,clip,o.AnimationPath!);
                    // SuperView has one root META timeline. A second model's mesh event can rebind its editors.
                    builder.SetMetaFile(root.Data,add ? root.Data.MetaData : meta,add ? root.Data.PersistMetaData : persistent);
                }
                asset.Description = label;
                row.HeaderName = label + ":";
                host.Player.RefreshAsset(asset);
                clock.Tracks[asset] = cue;
                var angles = Vector(cue.RotationDegrees,Vector3.Zero,"rotationDegrees") * (MathF.PI/180);
                asset.Offset = Matrix.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z)
                    * Matrix.CreateTranslation(Vector(cue.Translation,Vector3.Zero,"translation"));
                asset.ParentNode.ModelMatrix = asset.Offset;
                if (o.Index is int i)
                {
                    rows.Move(rows.IndexOf(row),i);
                    var players = host.Player.PlayerItems;
                    players.Move(players.IndexOf(players.Single(x => x.Asset == asset)),i);
                }
            }
            catch { if (add) Remove(row); throw; }
        }
        clock.Seek(o.Seconds ?? clock.Seconds);
        clock.Playing = r.Query == "play";
        return new { applied = true, planSha256, state = Result() };
    }
}
