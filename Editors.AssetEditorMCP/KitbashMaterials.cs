using System.Buffers.Binary;
using System.IO;
using System.Text;
using GameWorld.Core.Rendering;
using GameWorld.Core.Rendering.Materials.Capabilities;
using GameWorld.Core.Rendering.Materials.Capabilities.Utility;
using GameWorld.Core.Rendering.Materials.Shaders;
using GameWorld.Core.SceneNodes;
using Microsoft.Xna.Framework;
using Shared.Core.Events;
using Shared.GameFormats.RigidModel.Types;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static IEnumerable<TextureInput> Slots(CapabilityMaterial material)
    {
        if (material.TryGetCapability<MetalRoughCapability>() is { } metal)
        {
            yield return metal.BaseColour;
            yield return metal.NormalMap;
            yield return metal.MaterialMap;
            yield return metal.Mask;
        }
        if (material.TryGetCapability<SpecGlossCapability>() is { } spec)
        {
            yield return spec.DiffuseMap;
            yield return spec.NormalMap;
            yield return spec.SpecularMap;
            yield return spec.GlossMap;
            yield return spec.Mask;
        }
        if (material.TryGetCapability<EmissiveCapability>() is { } glow)
            yield return glow.Emissive;
    }

    private object InspectMaterial(Request r)
    {
        var tab = Tab(r.TabId);
        var scene = Kitbash(tab) ?? throw new ArgumentException("Expected a Kitbash tab.");
        var nodeId = r.NodeIds?.Single();
        var mesh = scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>().SingleOrDefault(m => Id(m) == nodeId)
            ?? throw new ArgumentException("Unknown mesh nodeId. Refresh ae_kitbash_scene.");
        var material = mesh.Material;
        var glow = material.TryGetCapability<EmissiveCapability>();
        var reference = Ancestors(mesh).Contains(ReferenceGroup(tab));
        return new
        {
            r.TabId, nodeId, mesh.Name, reference, type = material.Type.ToString(), source = material.LoadedFrom?.Path,
            useAlpha = material.TryGetCapability<MaterialBaseCapability>()?.UseAlpha,
            buildingBlend = material.TryGetCapability<MetalRoughCapability>()?.BuildingBlend != null,
            emissiveStrength = glow?.EmissiveStrength, emissiveTint = glow == null ? null : Values(glow.EmissiveTint),
            textures = Slots(material).ToDictionary(s => s.Type.ToString(), s => new
            {
                path = s.TexturePath, enabled = s.UseTexture,
                resolved = !string.IsNullOrWhiteSpace(s.TexturePath) && packs.FindFile(s.TexturePath) != null
            })
        };
    }

    private MeshEdit ChangeMaterial(Rmv2MeshNode[] nodes, MaterialPatch patch)
    {
        if (patch.UseAlpha == null && patch.EmissiveStrength == null && patch.EmissiveTint == null && !(patch.Textures?.Count > 0))
            throw new ArgumentException("Specify textures, useAlpha, emissiveStrength or emissiveTint.");
        var tint = Vector(patch.EmissiveTint, Vector3.One, "emissiveTint");
        if (patch.EmissiveStrength is { } strength && (!float.IsFinite(strength) || strength < 0) ||
            Vector3.Clamp(tint, Vector3.Zero, Vector3.One) != tint)
            throw new ArgumentException("Expected nonnegative strength and RGB components between 0 and 1.");

        // Clone every material before touching the scene. Shared originals (including reference meshes) stay intact.
        var original = nodes.Select(m => m.Material).ToArray();
        var edited = original.Select(m => m.Clone()).ToArray();
        var textures = (patch.Textures ?? []).ToDictionary(p => p.Key, p => Paths.Asset(p.Value), StringComparer.OrdinalIgnoreCase);
        foreach (var material in edited)
        {
            if (material.TryGetCapability<MetalRoughCapability>()?.BuildingBlend != null)
                throw new ArgumentException("For building blends, edit the external .material using ae_data_edit and retain the original shader.");
            if (patch.UseAlpha is bool alpha)
                material.GetCapability<MaterialBaseCapability>().UseAlpha = alpha;
            if (patch.EmissiveStrength != null || patch.EmissiveTint != null)
            {
                var glow = material.TryGetCapability<EmissiveCapability>() ?? throw new ArgumentException("Expected an emissive material.");
                glow.EmissiveStrength = patch.EmissiveStrength ?? glow.EmissiveStrength;
                if (patch.EmissiveTint != null)
                    glow.EmissiveTint = tint;
            }
            foreach (var (name, path) in textures)
            {
                var slot = Slots(material).FirstOrDefault(s => s.Type.ToString().Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"Unknown texture slot '{name}' for {material.Type}. Check ae_kitbash_material.");
                slot.TexturePath = path;
                slot.UseTexture = true;
            }
        }
        foreach (var path in textures.Values.Distinct())
            ValidateTexture(path);
        return new MaterialEdit(nodes, original, edited);
    }

    private void ValidateTexture(string path)
    {
        if (!path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) || Encoding.UTF8.GetByteCount(path) > RmvTexture.MaxPathLength ||
            path.Contains('&'))
            throw new ArgumentException($"Expected a DDS pack path up to {RmvTexture.MaxPathLength} UTF-8 bytes without '&'.");
        var data = AssetData.Read(packs.FindFile(path) ?? throw new FileNotFoundException($"Missing DDS texture: {path}"));
        if (data.Length < 128 || !data.AsSpan(0, 4).SequenceEqual("DDS "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12)) is 0 or > 8192 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16)) is 0 or > 8192 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28)) > 14)
            throw new InvalidDataException("Expected a valid DDS up to 8192x8192.");
        using var decoded = ImageLoader.LoadImageFromBytes(data, out _);
        if (decoded.DataLen == 0 || decoded.Format != Pfim.ImageFormat.Rgba32)
            throw new InvalidDataException($"AE requires a DDS that decodes to RGBA32: {path}");
    }
}

internal sealed class MaterialEdit(Rmv2MeshNode[] nodes, CapabilityMaterial[] original, CapabilityMaterial[] edited)
    : MeshEdit("Change materials")
{
    public override void Redo() => Swap(original, edited);
    public override void Undo() => Swap(edited, original);

    private void Swap(CapabilityMaterial[] from, CapabilityMaterial[] to)
    {
        for (var i = 0; i < nodes.Length; i++)
            if (nodes[i].Parent == null || nodes[i].Material != from[i])
                throw new CommandHistoryMismatchException("Kitbash material changed.");
        for (var i = 0; i < nodes.Length; i++)
            nodes[i].Material = to[i];
    }
}
