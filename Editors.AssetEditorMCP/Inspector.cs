using System.Buffers.Binary;
using System.IO;
using System.Xml;
using Shared.ByteParsing;
using Shared.Core.PackFiles.Models;
using Shared.GameFormats.Animation;
using Shared.GameFormats.RigidModel;
using Shared.GameFormats.RigidModel.LodHeader;
using Shared.GameFormats.Vmd;
using Shared.GameFormats.WsModel;

namespace AssetEditorMCP;

internal static class Inspector
{
    internal static object Read(PackFile file)
    {
        var bytes = AssetData.Read(file);
        switch (file.Extension.ToLowerInvariant())
        {
            case ".rigid_model_v2":
                var model = ReadHeaders(bytes);
                return new { format = "rigid_model_v2", version = model.Header.Version.ToString(), model.Header.SkeletonName,
                    lods = model.LodHeaders.Select(h => new { h.MeshCount, h.LodCameraDistance, h.QualityLvl,
                        h.TotalLodVertexSize, h.TotalLodIndexSize }).ToArray() };
            case ".anim":
                var header = AnimationFile.GetAnimationHeader(new ByteChunk(bytes));
                return new { format = "anim", header.Version, header.SkeletonName, header.FrameRate,
                    header.AnimationTotalPlayTimeInSec, header.FlagCount };
            case ".wsmodel":
                var ws = ReadWsModel(file.Name, bytes);
                return new { format = "wsmodel", ws.GeometryPath, ws.MaterialList };
            case ".material" when file.Name.EndsWith(".xml.material", StringComparison.OrdinalIgnoreCase):
                var mat = new WsModelMaterialFile(Xml(bytes));
                return new { format = "xml.material", mat.Name, mat.ShaderPath, mat.Alpha, mat.Textures, mat.TextureLists,
                    mat.BlendNoiseTexture, mat.OverlayColourTexture, mat.Parameters };
            case ".variantmeshdefinition":
                var vmd = VariantMeshDefinitionLoader.Load(Xml(bytes));
                return new { format = "variantmeshdefinition", vmd.ModelReference, vmd.ImposterModel,
                    slots = vmd.ChildSlots.Select(s => new { s.Name, s.AttachmentPoint, s.Probability,
                        models = s.ChildMeshes.Select(m => m.ModelReference), references = s.ChildReferences.Select(c => c.Reference) }) };
            default:
                throw new InvalidDataException("No format inspector for this extension. Use ae_asset_info, ae_read_text or ae_read_bytes.");
        }
    }

    internal static WsModelFile ReadWsModel(string name, byte[] data) =>
        new(PackFile.CreateFromBytes(name, System.Text.Encoding.UTF8.GetBytes(Xml(data))));

    internal static RmvFile ReadHeaders(byte[] bytes)
    {
        if (bytes.Length < RmvFileHeader.HeaderSize || !bytes.AsSpan(0, 4).SequenceEqual("RMV2"u8))
            throw new InvalidDataException("Invalid rigid model header.");
        var version = (RmvVersionEnum)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        var stride = LodHeaderFactory.Create().GetHeaderSize(version);
        if (count > 256 || RmvFileHeader.HeaderSize + stride * count > bytes.Length)
            throw new InvalidDataException("Invalid LOD table.");
        return ModelFactory.Create().LoadOnlyHeaders(bytes);
    }

    internal static string Xml(byte[] bytes)
    {
        if (bytes.LongLength * 12 > GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)
            throw new InvalidDataException("XML would exceed the available memory.");
        var text = AssetData.Decode(bytes);
        using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit });
        while (reader.Read())
            if (reader.Depth > 96)
                throw new InvalidDataException("XML nesting is too deep.");
        return text;
    }
}
