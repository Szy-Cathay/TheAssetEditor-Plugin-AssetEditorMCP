using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.GameFormats.Vmd;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static string VmdPath(string? raw)
    {
        var path = Paths.Asset(raw);
        if (!path.EndsWith(".variantmeshdefinition", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .variantmeshdefinition path.");
        return path;
    }

    private object VariantTree(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 100)
            throw new ArgumentException("Use offset >= 0 and limit 1-100.");
        var path = VmdPath(r.Path);
        var bytes = AssetData.Read(FileInPack(r));
        var nodes = VariantDocument.Nodes(VariantDocument.Parse(bytes));
        var numbers = nodes.Select((node, index) => (node, index)).ToDictionary(p => p.node, p => p.index + 1);
        var items = nodes.Skip(r.Offset).Take(r.Limit).Select(n => new
        {
            nodeId = numbers[n], parentId = n.Parent == null ? 0 : numbers[n.Parent], type = n.Name.LocalName,
            name = (string?)n.Attribute("name"), attachPoint = (string?)n.Attribute("attach_point"),
            probability = (string?)n.Attribute("probability"), model = (string?)n.Attribute("model"),
            imposterModel = (string?)n.Attribute("imposter_model"), definition = (string?)n.Attribute("definition"),
            decalDiffuse = (string?)n.Attribute("decal_diffuse"), decalNormal = (string?)n.Attribute("decal_normal"),
            metadataCount = n.Elements("META_DATA").Count()
        }).ToArray();
        return new { r.PackId, path, sourceSha256 = AssetData.Hash(bytes), total = nodes.Length, items,
            nextOffset = r.Offset + items.Length < nodes.Length ? r.Offset + items.Length : (int?)null };
    }

    private void CheckNewVariantPath(IPackFileContainer target, string targetPath)
    {
        var folder = target.ContainerType == PackFileContainerType.SystemFolder;
        if (folder)
            Paths.CheckProject(target, targetPath, null);
        if (packs.IsPathTaken(target, targetPath) || packs.FindFile(targetPath) != null ||
            target.PackFileSettings.IgnoredFilesWhenSerializing.Any(p => string.Equals(p?.Replace('/', '\\').Trim(), targetPath, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"VMD path already loaded or ignored: {targetPath}. Choose a new path.");
        for (var dir = Path.GetDirectoryName(targetPath); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            if (target.ContainsFile(dir) || folder && File.Exists(Path.Combine(target.SystemFilePath!, dir)))
                throw new IOException("A parent path is already a file.");
    }

    private object EditVariant(Request r)
    {
        var path = VmdPath(r.Path);
        var targetPath = VmdPath(r.TargetPath);
        var target = Editable(r.TargetPackId);
        var folder = target.ContainerType == PackFileContainerType.SystemFolder;
        CheckNewVariantPath(target, targetPath);
        var source = AssetData.Read(FileInPack(r));
        var sourceSha256 = AssetData.Hash(source);
        if (!sourceSha256.Equals(r.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Missing or stale sourceSha256. Read ae_vmd_tree again.");
        var changes = r.Changes ?? throw new ArgumentException("Supply VMD changes.");
        var data = VariantDocument.Edit(source, changes);
        var sha256 = AssetData.Hash(data);
        var check = ModelCheck(target, targetPath, new() { [targetPath] = data });
        var planSha256 = AssetData.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            r.PackId, path, sourceSha256, r.TargetPackId, targetPath, sha256, check.Items
        }, Protocol.Json));
        if (r.Confirm)
        {
            if (!planSha256.Equals(r.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Missing or stale expectedSha256. Review the VMD plan again.");
            packs.AddFilesToPack(target, [new NewPackFileEntry(Path.GetDirectoryName(targetPath) ?? "",
                PackFile.CreateFromBytes(Path.GetFileName(targetPath), data))]);
            if (target.FindFile(targetPath) is not { } written || !AssetData.Read(written).AsSpan().SequenceEqual(data))
                throw new IOException("VMD readback failed. Inspect the destination.");
        }
        return new { r.PackId, path, sourceSha256, r.TargetPackId, targetPath, changes, sha256, bytes = data.Length,
            planSha256, dependencies = check.Summary(), written = r.Confirm, savedToFolder = folder && r.Confirm,
            needsPackSave = !folder && r.Confirm };
    }
}

// Use AE for format validation, but edit the original XML tree so masks, metadata and unknown attributes survive.
internal static class VariantDocument
{
    internal static XDocument Parse(byte[] bytes)
    {
        var xml = Inspector.Xml(bytes);
        var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        if (document.Root?.Name != "VARIANT_MESH")
            throw new InvalidDataException("Expected a VARIANT_MESH root.");
        _ = VariantMeshDefinitionLoader.Load(xml);
        return document;
    }

    internal static XElement[] Nodes(XDocument document)
    {
        var nodes = document.Descendants().Where(n => n.Name == "VARIANT_MESH" ||
            n.Name == "SLOT" || n.Name == "VARIANT_MESH_REFERENCE").ToArray();
        if (nodes.Length > 16384)
            throw new InvalidDataException("Too many VMD nodes.");
        foreach (var n in nodes.Skip(1))
            if (n.Parent?.Name != (n.Name == "SLOT" ? "VARIANT_MESH" : "SLOT"))
                throw new InvalidDataException("Invalid VMD node hierarchy.");
        return nodes;
    }

    internal static byte[] Edit(byte[] source, VariantEdit[] changes)
    {
        if (changes.Length is < 1 or > 128 || changes.Any(c => c == null))
            throw new ArgumentException("Supply 1-128 changes.");
        var document = Parse(source);
        var nodes = Nodes(document);
        if (changes.Any(c => c.NodeId < 1 || c.NodeId > nodes.Length))
            throw new ArgumentException("Unknown VMD nodeId. Refresh ae_vmd_tree.");
        var removed = changes.Where(c => c.Action == "remove").Select(c => nodes[c.NodeId - 1]).ToHashSet();
        if (removed.Contains(document.Root!) || changes.Any(c => nodes[c.NodeId - 1].Ancestors().Any(removed.Contains)) ||
            changes.GroupBy(c => c.NodeId).Any(g => g.Count(c => c.Action == "set") > 1 ||
                g.Count() > 1 && removed.Contains(nodes[g.Key - 1])))
            throw new ArgumentException("Cannot remove the root, edit a removed subtree or set the same node twice.");
        var before = document.ToString(SaveOptions.DisableFormatting);
        foreach (var c in changes)
            Apply(nodes[c.NodeId - 1], c);
        if (before == document.ToString(SaveOptions.DisableFormatting))
            throw new ArgumentException("VMD changes have no effect.");
        return Encode(document, source);
    }

    internal static byte[] Encode(XDocument document, byte[] source)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(source.AsSpan().StartsWith(Encoding.UTF8.Preamble)),
            OmitXmlDeclaration = document.Declaration == null, Indent = false,
            NewLineChars = AssetData.Decode(source).Contains("\r\n") ? "\r\n" : "\n"
        }))
            document.Save(writer);
        var data = stream.ToArray();
        _ = Nodes(Parse(data));
        return data;
    }

    private static void Apply(XElement node, VariantEdit c)
    {
        var slotData = c.Name != null || c.Probability != null || c.AttachPoint != null;
        var meshData = c.Model != null || c.ImposterModel != null || c.DecalDiffuse != null || c.DecalNormal != null;
        var reference = c.Definition != null;
        switch (c.Action)
        {
            case "remove" when !slotData && !meshData && !reference:
                node.Remove();
                return;
            case "set" when node.Name == "SLOT" && slotData && !meshData && !reference:
                SetSlot(node, c);
                return;
            case "set" when node.Name == "VARIANT_MESH" && meshData && !slotData && !reference:
                SetMesh(node, c);
                return;
            case "set" when node.Name == "VARIANT_MESH_REFERENCE" && reference && !slotData && !meshData:
                node.SetAttributeValue("definition", Candidate(c.Definition!));
                return;
            case "addSlot" when node.Name == "VARIANT_MESH" && c.Name != null && !(reference && meshData):
                var slot = new XElement("SLOT");
                SetSlot(slot, c);
                if (reference || meshData)
                    AddCandidate(slot, c);
                node.Add(slot);
                return;
            case "addMesh" when node.Name == "SLOT" && !slotData && !reference:
            case "addReference" when node.Name == "SLOT" && !slotData && !meshData && reference:
                AddCandidate(node, c);
                return;
            default:
                throw new ArgumentException($"Invalid action or fields for {node.Name} at node {c.NodeId}.");
        }
    }

    private static void AddCandidate(XElement parent, VariantEdit c)
    {
        if (c.Definition != null)
            parent.Add(new XElement("VARIANT_MESH_REFERENCE", new XAttribute("definition", Candidate(c.Definition))));
        else
        {
            if (c.Model == null)
                throw new ArgumentException("A new mesh needs model.");
            var mesh = new XElement("VARIANT_MESH");
            SetMesh(mesh, c);
            parent.Add(mesh);
        }
    }

    private static void SetSlot(XElement slot, VariantEdit c)
    {
        if (c.Name != null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(c.Name);
            slot.SetAttributeValue("name", c.Name);
        }
        if (c.AttachPoint != null)
            slot.SetAttributeValue("attach_point", c.AttachPoint.Length == 0 ? null : c.AttachPoint);
        if (c.Probability is { } probability)
        {
            if (!float.IsFinite(probability) || probability is < 0 or > 1)
                throw new ArgumentException("Use a probability from 0 to 1.");
            slot.SetAttributeValue("probability", probability.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void SetMesh(XElement mesh, VariantEdit c)
    {
        if (c.Model != null)
            mesh.SetAttributeValue("model", Candidate(c.Model));
        if (c.ImposterModel != null)
            mesh.SetAttributeValue("imposter_model", c.ImposterModel.Length == 0 ? null : Candidate(c.ImposterModel));
        if (c.DecalDiffuse != null)
            mesh.SetAttributeValue("decal_diffuse", c.DecalDiffuse.Length == 0 ? null : Paths.Asset(c.DecalDiffuse));
        if (c.DecalNormal != null)
            mesh.SetAttributeValue("decal_normal", c.DecalNormal.Length == 0 ? null : Paths.Asset(c.DecalNormal));
    }

    private static string Candidate(string value)
    {
        var path = Paths.Asset(value);
        if (Path.GetExtension(path) is not (".variantmeshdefinition" or ".wsmodel" or ".rigid_model_v2"))
            throw new ArgumentException("Expected a VMD, WSModel or RMV2 reference.");
        return path;
    }
}
