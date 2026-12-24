using System.Text.Json;
using GameWorld.Core.Components.Grid;
using GameWorld.Core.Components.Rendering;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private object RenderControl(Request r)
    {
        var tab = ActiveTab(r,r.Options != null);
        if (!HasCamera(Registration(tab)?.Id.Value)) throw new ArgumentException("Expected a 3D tab.");
        var renderer = scopes.GetRequiredService<RenderEngineComponent>(tab);
        var grid = scopes.GetRequiredService<GridComponent>(tab);
        var light = scopes.GetRequiredService<SceneRenderParametersStore>(tab);
        RenderOptions Read() => new(renderer.BackfaceCulling,renderer.LargeSceneCulling,grid.ShowGrid,
            Values(grid.GridColur),light.LightIntensityMult,Values(light.LightColour),light.EnvLightRotationDegrees_Y,
            light.DirLightRotationDegrees_X,light.DirLightRotationDegrees_Y,Values(light.FactionColour0),
            Values(light.FactionColour1),Values(light.FactionColour2));
        var before = Read();
        if (r.Options is JsonElement options)
        {
            var o = options.Deserialize<RenderOptions>(Protocol.Json)!;
            static Vector3 Colour(float[]? rgb, Vector3 fallback)
            {
                if (rgb?.Any(v => v < 0 || v > 1) == true) throw new ArgumentException("Use RGB in [0,1].");
                return Vector(rgb,fallback,"colour");
            }
            var gc = Colour(o.GridColour,grid.GridColur);
            var lc = Colour(o.LightColour,light.LightColour);
            var c0 = Colour(o.Faction0,light.FactionColour0);
            var c1 = Colour(o.Faction1,light.FactionColour1);
            var c2 = Colour(o.Faction2,light.FactionColour2);
            if (o.LightIntensity < 0) throw new ArgumentException("Use nonnegative intensity.");
            renderer.BackfaceCulling = o.BackfaceCulling ?? renderer.BackfaceCulling;
            renderer.LargeSceneCulling = o.LargeSceneCulling ?? renderer.LargeSceneCulling;
            grid.ShowGrid = o.ShowGrid ?? grid.ShowGrid;
            grid.GridColur = gc;
            light.LightColour = lc;
            light.LightIntensityMult = o.LightIntensity ?? light.LightIntensityMult;
            light.EnvLightRotationDegrees_Y = o.EnvironmentY ?? light.EnvLightRotationDegrees_Y;
            light.DirLightRotationDegrees_X = o.DirectX ?? light.DirLightRotationDegrees_X;
            light.DirLightRotationDegrees_Y = o.DirectY ?? light.DirLightRotationDegrees_Y;
            light.FactionColour0 = c0;
            light.FactionColour1 = c1;
            light.FactionColour2 = c2;
        }
        return new { r.TabId, before, settings = Read() };
    }
}
