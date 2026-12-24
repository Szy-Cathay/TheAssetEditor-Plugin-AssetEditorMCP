using System.Collections;
using System.Text.Json;
using GameWorld.Core.Animation;
using GameWorld.Core.Components;
using GameWorld.Core.SceneNodes;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private Reply ScenePreview(Request r)
    {
        var tab = Tab(r.TabId);
        var scene = scopes.GetRequiredService<SceneManager>(tab);
        var visible = scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>()
            .Where(m => Ancestors(m).All(n => n.IsVisible)).ToArray();
        if (visible.Length == 0) throw new InvalidOperationException("This editor has no visible RMV meshes.");
        return RenderPreview(r, scopes.GetRequiredService<IServiceProvider>(tab), PreviewSettings(r), visible);
    }

    private object ScenePlayback(Request r)
    {
        var tab = Tab(r.TabId);
        var id = Registration(tab)?.Id.Value;
        var o = r.Options!.Value.Deserialize<PlaybackOptions>(Protocol.Json)!;
        if (r.Query is not ("play" or "pause" or "seek" or "stop" or "status") ||
            r.Query == "seek" && o.Seconds == null || o.Seconds is < 0 or > 86400 ||
            o.Speed is <= 0 or > 20 || id != "Vfx_Editor" && o.Speed != null)
            throw new ArgumentException("Use a supported action, seconds in [0,86400] and VFX speed in (0,20].");
        static object Get(object item, string key) => item.GetType().GetProperty(key)?.GetValue(item)
            ?? throw new InvalidOperationException($"No active {key} on this tab.");
        static void Set(object item, string key, object value) => item.GetType().GetProperty(key)!.SetValue(item, value);
        bool editing = r.Query != "status";
        double? seek = r.Query == "stop" ? 0 : o.Seconds;
        if (id == "SuperView_Editor")
        {
            var player = Get(tab, "Player");
            var tracks = ((IEnumerable)Get(player, "PlayerItems")).Cast<object>()
                .Select(t => (AnimationPlayer)Get(Get(t, "Asset"), "Player")).ToList();
            if (editing && tracks.Count == 0) throw new InvalidOperationException("Load an animation first.");
            if (editing)
            {
                if (tab is Editors.Shared.Core.Common.BaseControl.EditorHostBase host && clocks.TryGetValue(host, out var clock))
                    clock.Playing = false;
                if (seek is double t) player.GetType().GetMethod("SetAnimationTime")!.Invoke(player, [t]);
                if (o.Loop is bool loop) Set(Get(player, "LoopAnimation"), "Value", loop);
                foreach (var track in tracks)
                {
                    if (r.Query == "play") track.Play(); else track.Pause();
                    track.Refresh();
                }
            }
            return new { r.TabId, tracks = tracks.Select(p => new { p.IsPlaying, p.LoopAnimation, frame = p.CurrentFrame,
                frames = p.FrameCount(), seconds = p.GetTimeUs() / 1e6 }), timelineItems = ((IEnumerable)Get(player, "TimelineItems")).Cast<object>().Count() };
        }
        if (id is not ("Csc_Editor" or "Vfx_Editor")) throw new ArgumentException("Use VFX, CSC or SuperView.");
        var control = id == "Csc_Editor" ? Get(tab, "Playback") : tab;
        var field = id == "Csc_Editor" ? "CurrentTime" : "PreviewTime";
        if (editing)
        {
            if (id == "Csc_Editor" && seek > Convert.ToDouble(Get(control, "Duration"))) throw new ArgumentException("Beyond scene duration.");
            if (o.Speed != null) Set(tab, "Speed", o.Speed.Value);
            if (o.Loop != null) Set(control, "Loop", o.Loop.Value);
            Set(control, "IsPlaying", r.Query == "play");
            if (seek != null) Set(tab, field, seek.Value);
        }
        return new { r.TabId, editor = id, seconds = Get(tab, field), playing = Get(control, "IsPlaying"), looping = Get(control, "Loop"),
            speed = id == "Vfx_Editor" ? Get(tab, "Speed") : null };
    }
}
