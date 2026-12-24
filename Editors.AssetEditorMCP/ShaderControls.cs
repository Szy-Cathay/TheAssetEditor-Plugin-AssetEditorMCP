using System.Reflection;
using System.Text.Json;
using GameWorld.Core.Rendering.Materials.Capabilities;
using GameWorld.Core.Rendering.Materials.Capabilities.Utility;
using GameWorld.Core.Rendering.Materials.Shaders;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    // Only the public controls of the material panels. Never expose engine state or an arbitrary property path.
    private static Dictionary<string, (object Instance, PropertyInfo Property)> Panel(CapabilityMaterial material)
    {
        var fields = new Dictionary<string, (object, PropertyInfo)>();
        foreach (var cap in material.Capabilities.Where(c => c is MaterialBaseCapability or BloodCapability
            or TintCapability or EmissiveCapability or AdvancedMaterialCapability))
        {
            foreach (var prop in cap.GetType().GetProperties(BindingFlags.Public|BindingFlags.Instance)
                         .Where(p => p.GetMethod?.IsPublic == true && p.SetMethod?.IsPublic == true))
            {
                var name = cap.GetType().Name.Replace("Capability","") + "." + prop.Name;
                if (prop.GetValue(cap) is TextureInput slot)
                {
                    foreach (var key in new[] { nameof(slot.TexturePath), nameof(slot.UseTexture) })
                        fields.Add(name + "." + key, (slot, typeof(TextureInput).GetProperty(key)!));
                }
                else if (prop.GetValue(cap) is bool or float or Vector2 or Vector3 or Vector4 or Vector3[] or float[])
                    fields.Add(name, (cap, prop));
            }
        }
        return fields;
    }

    private static object ShaderValue(object value) => value switch
    {
        Vector2 v => new[] {v.X, v.Y}, Vector3 v => Values(v), Vector4 v => new[] {v.X,v.Y,v.Z,v.W},
        Vector3[] array => array.Select(Values).ToArray(), _ => value
    };

    private static object ParseControl(JsonElement input, object original)
    {
        float Number(JsonElement v) => v.TryGetSingle(out var n) && float.IsFinite(n) ? n : throw new ArgumentException("Expected finite numbers.");
        float[] ArrayOf(int size) => input.GetArrayLength() == size ? input.EnumerateArray().Select(Number).ToArray()
            : throw new ArgumentException($"Expected {size} values.");
        return original switch
        {
            bool => input.GetBoolean(),
            float => Number(input),
            string => input.GetString() ?? throw new ArgumentException("Missing DDS path."),
            Vector2 when input.GetArrayLength() == 2 => new Vector2(Number(input[0]), Number(input[1])),
            Vector3 => Vector(ArrayOf(3), Vector3.Zero, "RGB"),
            Vector4 when input.GetArrayLength() == 4 => new Vector4(Number(input[0]), Number(input[1]), Number(input[2]), Number(input[3])),
            float[] array => ArrayOf(array.Length),
            Vector3[] array when input.GetArrayLength() == array.Length =>
                input.EnumerateArray().Select(v => (Vector3)ParseControl(v, Vector3.Zero)).ToArray(),
            _ => throw new ArgumentException("Use the same shape and type as the current shader value.")
        };
    }

    private object Shader(Request r, Rmv2MeshNode node, KitbashHistory history)
    {
        static Dictionary<string, object> Read(CapabilityMaterial m) => Panel(m)
            .ToDictionary(p => p.Key, p => ShaderValue(p.Value.Property.GetValue(p.Value.Instance)!));
        var before = Read(node.Material);
        var edits = r.Options!.Value.Deserialize<Dictionary<string,JsonElement>>(Protocol.Json)!;
        var copy = node.Material.Clone();
        var panel = Panel(copy);
        foreach (var (key, value) in edits)
        {
            if (!panel.TryGetValue(key, out var entry)) throw new ArgumentException($"Unknown shader field {key}.");
            var (owner, prop) = entry;
            var next = ParseControl(value, prop.GetValue(owner)!);
            if (next is string path && path.Length > 0) { next = Paths.Asset(path); ValidateTexture((string)next); }
            if (next is float n && (n < 0 && (key.EndsWith("Strength") || key.EndsWith("ScaleMult")) ||
                (key.EndsWith("PreviewBlood") && n is < 0 or > 1))) throw new ArgumentException($"Invalid {key}.");
            if (next is float[] times && key.EndsWith("GradientTimes") &&
                (times.Any(t => t is < 0 or > 1) || !times.SequenceEqual(times.Order())))
                throw new ArgumentException("Use increasing gradient positions in [0,1].");
            prop.SetValue(owner, next);
        }
        foreach (var key in edits.Keys)
            if (panel[key].Instance is TextureInput { UseTexture: true } slot)
                ValidateTexture(Paths.Asset(slot.TexturePath));
        var after = Read(copy);
        var plan = new { r.TabId, nodeId = Id(node), shader = copy.Type.ToString(), source = node.Material.LoadedFrom?.Path, before, after };
        var planSha256 = DigestPlan(plan);
        string? undoId = null;
        if (r.Confirm)
        {
            ConfirmPlan(r, planSha256);
            if (edits.Count == 0 || DigestPlan(before) == DigestPlan(after)) throw new ArgumentException("No changes.");
            var edit = new MaterialEdit([node], [node.Material], [copy]);
            history.Apply(r, edit);
            undoId = edit.UndoId;
        }
        return new { plan, planSha256, applied = r.Confirm, undoId };
    }
}
