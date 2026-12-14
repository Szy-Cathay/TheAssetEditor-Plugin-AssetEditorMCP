using System.IO;
using System.Xml.Linq;
using Shared.ByteParsing;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Utility;
using Shared.GameFormats.RigidModel;
using Shared.GameFormats.RigidModel.MaterialHeaders;
using Shared.GameFormats.RigidModel.Types;
using Shared.GameFormats.WsModel;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private ModelDependencyCheck ModelCheck(IPackFileContainer target, string path, Dictionary<string, byte[]>? outputs = null,
        bool useActiveDependencies = false)
    {
        var check = new ModelDependencyCheck(packs, target, settings.CurrentSettings.CurrentGame, Id, outputs, useActiveDependencies);
        check.Scan(path);
        return check;
    }

    private object CheckDependencies(Request r)
    {
        if (r.Offset < 0 || r.Limit is < 1 or > 100)
            throw new ArgumentException("Use offset >= 0 and limit 1-100.");
        var path = Paths.Asset(r.Path);
        var check = ModelCheck(Pack(r.PackId), path);
        var page = check.Items.Where(i => !r.IssuesOnly || i.Issue).OrderByDescending(i => i.Issue)
            .Skip(r.Offset).Take(r.Limit + 1).ToArray();
        return new
        {
            r.PackId, path, summary = check.Summary(), items = page.Take(r.Limit).ToArray(),
            nextOffset = page.Length > r.Limit ? r.Offset + r.Limit : (int?)null
        };
    }
}

// One scan is rooted in one pack. During Save As the in-memory output files overlay that pack.
internal sealed class ModelDependencyCheck(IPackFileService packs, IPackFileContainer target, Game game,
    Func<object, string> id, Dictionary<string, byte[]>? outputs, bool useActiveDependencies)
{
    internal sealed record Item(string Kind, string Path, string Status, string? From = null,
        int? Lod = null, int? Part = null, string? Slot = null, string? PackId = null, string? PackName = null,
        string? Detail = null)
    {
        public bool Issue => Status is not ("local" or "game");
    }

    internal List<Item> Items { get; } = [];
    private readonly List<IPackFileContainer> containers = packs.GetActiveGamePackFileContainers();
    private readonly HashSet<string> ignored = target.PackFileSettings.IgnoredFilesWhenSerializing
        .Where(s => !string.IsNullOrWhiteSpace(s)).Select(PathNormalization.NormalizeFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<TextureType>> materials = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> visiting = new(StringComparer.OrdinalIgnoreCase);
    private long bytesRead;
    internal long BytesRead => bytesRead;

    internal object Summary() => new
    {
        ready = Items.All(i => !i.Issue), references = Items.Count, issues = Items.Count(i => i.Issue),
        counts = Items.GroupBy(i => i.Status).ToDictionary(g => g.Key, g => g.Count()),
        firstIssues = Items.Where(i => i.Issue).Take(5).ToArray()
    };

    public void Scan(string path)
    {
        if (path.EndsWith(".xml.material", StringComparison.OrdinalIgnoreCase))
        {
            Material(path, null, null, null);
            return;
        }
        if (Path.GetExtension(path) is not (".rigid_model_v2" or ".wsmodel" or ".variantmeshdefinition"))
            throw new ArgumentException("Check a .variantmeshdefinition, .wsmodel, .rigid_model_v2 or .xml.material path.");
        Candidate(path, null, null);
    }

    private void Candidate(string raw, string? from, string? slot)
    {
        string path;
        try { path = Paths.Asset(raw.Replace("//", "/")); }
        catch (ArgumentException)
        {
            Invalid("candidate", raw, "Invalid model path.", from, slot: slot);
            return;
        }
        var kind = Path.GetExtension(path) switch
        {
            ".variantmeshdefinition" => "variant",
            ".wsmodel" => "model",
            ".rigid_model_v2" => "geometry",
            _ => null
        };
        if (kind == null || visiting.Contains(path) || visiting.Count >= 32)
        {
            Invalid("candidate", path, kind == null ? "Unsupported model type." :
                visiting.Contains(path) ? "Cyclic VMD reference." : "VMD nesting exceeds 32.", from, slot: slot);
            return;
        }
        if (kind == "geometry" && expanded.Add(path))
        {
            Geometry(path, from, null, slot);
            return;
        }
        var root = Resolve(kind, path, from, slot: slot);
        if (root == null || !expanded.Add(path))
            return;
        if (kind == "variant")
        {
            visiting.Add(path);
            try { Variant(root, path); }
            finally { visiting.Remove(path); }
            return;
        }
        WsModelFile ws;
        try { ws = Inspector.ReadWsModel(root.Name, Read(root)); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Invalid("model", path, e.Message);
            return;
        }
        if (ws.MaterialList.Count > 4096)
            throw new InvalidDataException("Too many WSModel bindings.");
        Geometry(ws.GeometryPath, path, ws);
    }

    private void Variant(PackFile file, string path)
    {
        XElement[] nodes;
        try { nodes = VariantDocument.Nodes(VariantDocument.Parse(Read(file))); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Invalid("variant", path, e.Message);
            return;
        }
        // Inspect every alternative, including candidates AE's default composition does not display.
        foreach (var n in nodes)
        {
            var slot = Short((string?)n.Parent?.Attribute("name") ?? "");
            if (n.Name == "VARIANT_MESH_REFERENCE")
                Candidate((string?)n.Attribute("definition") ?? "", path, slot);
            if (n.Name != "VARIANT_MESH")
                continue;
            foreach (var key in new[] { "model", "imposter_model" })
                if ((string?)n.Attribute(key) is { Length: > 0 } value)
                    Candidate(value, path, key == "model" ? slot : $"{slot}/imposter_model");
            foreach (var key in new[] { "decal_diffuse", "decal_normal" })
                if ((string?)n.Attribute(key) is { Length: > 0 } texture)
                    Resolve("texture", Path.HasExtension(texture) ? texture : texture + ".dds", path, slot: $"{slot}/{key}");
        }
    }

    private void Geometry(string raw, string? from, WsModelFile? ws, string? slot = null)
    {
        var file = Resolve("geometry", raw, from, slot: slot);
        var path = PathNormalization.NormalizeFileName(raw);
        RmvFile? headers = null;
        byte[]? data = null;
        if (file != null)
        {
            try
            {
                data = Read(file);
                headers = Inspector.ReadHeaders(data);
                if (headers.LodHeaders.Length == 0 || headers.LodHeaders.Any(h => h.MeshCount == 0) ||
                    headers.LodHeaders.Sum(h => (long)h.MeshCount) > 4096)
                    throw new InvalidDataException("Expected nonempty LODs and up to 4096 parts.");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Invalid("geometry", path, e.Message, from);
                headers = null;
            }
        }

        var bindings = new Dictionary<(int, int), HashSet<TextureType>>();
        if (ws != null)
        {
            foreach (var entry in ws.MaterialList)
            {
                var (lod, part) = (entry.LodIndex, entry.PartIndex);
                var slots = Material(entry.MaterialPath, from, lod, part);
                if (lod < 0 || part < 0 || headers != null &&
                    (lod >= headers.LodHeaders.Length || part >= headers.LodHeaders[lod].MeshCount))
                    Invalid("binding", entry.MaterialPath, "LOD or part outside geometry.", from, lod, part);
                else if (!bindings.TryAdd((lod, part), slots))
                    Invalid("binding", entry.MaterialPath, "Duplicate binding.", from, lod, part);
            }
        }
        if (headers == null || data == null)
            return;
        for (var lod = 0; lod < headers.LodHeaders.Length; lod++)
        {
            var level = headers.LodHeaders[lod];
            long start = level.FirstMeshOffset;
            for (var part = 0; part < level.MeshCount; part++)
            {
                if (!bindings.TryGetValue((lod, part), out var overrides) && ws != null)
                    Invalid("binding", path, "Missing material binding.", from, lod, part);
                List<RmvTexture> embedded;
                try { embedded = ReadEmbedded(data, headers.Header.Version, ref start); }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Invalid("geometry", path, e.Message, from, lod, part);
                    break;
                }
                foreach (var texture in embedded)
                    if (!string.IsNullOrWhiteSpace(texture.Path) && overrides?.Contains(texture.TexureType) != true)
                        Resolve("texture", texture.Path, path, lod, part, texture.TexureType.ToString());
            }
        }
    }

    // Follow ModelFactory's section layout without allocating any vertex or index arrays.
    private static List<RmvTexture> ReadEmbedded(byte[] data, RmvVersionEnum version, ref long start)
    {
        var size = ByteHelper.GetSize<RmvCommonHeader>();
        if (start < RmvFileHeader.HeaderSize || start + size > data.Length)
            throw new InvalidDataException("Invalid RMV2 part offset.");
        var h = ByteHelper.ByteArrayToStructure<RmvCommonHeader>(data, (int)start);
        var indicesFirst = h.IndexOffset > 0 && h.IndexOffset < h.VertexOffset &&
            h.IndexOffset + (long)h.IndexCount * sizeof(ushort) == h.VertexOffset;
        var end = indicesFirst ? h.IndexOffset : h.VertexOffset;
        if (end < size || h.VertexOffset > h.MeshSectionSize || start + h.MeshSectionSize > data.Length ||
            h.IndexOffset + (long)h.IndexCount * sizeof(ushort) > h.MeshSectionSize)
            throw new InvalidDataException("Invalid RMV2 material or index bounds.");
        var material = MaterialFactory.Create().LoadMaterial(data, (int)start + size, version, h.ModelTypeFlag, end - size);
        start += h.MeshSectionSize;
        return material.GetAllTextures();
    }

    private HashSet<TextureType> Material(string raw, string? from, int? lod, int? part)
    {
        var file = Resolve("material", raw, from, lod, part);
        if (file == null)
            return [];
        var path = Paths.Asset(raw);
        if (materials.TryGetValue(path, out var known))
            return known;
        var slots = materials[path] = [];
        XElement root;
        try
        {
            var xml = Inspector.Xml(Read(file));
            root = XElement.Parse(xml);
            if (root.Name != "material")
                throw new InvalidDataException("Expected a material XML root.");
            var material = new WsModelMaterialFile(xml);
            slots.UnionWith(material.Textures.Keys);
            slots.UnionWith(material.TextureLists.Keys);
            // AE uses MetalRough for these games' WSModels. Legacy RMV channels are superseded,
            // but the explicit material XML references below must still resolve.
            if (game is Game.Warhammer3 or Game.ThreeKingdoms)
            {
                if (slots.Contains(TextureType.MaterialMap))
                    slots.UnionWith([TextureType.Specular, TextureType.Gloss]);
                if (slots.Contains(TextureType.BaseColour))
                    slots.Add(TextureType.Diffuse);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Invalid("material", path, e.Message, from, lod, part);
            return slots;
        }
        // Traverse the XML too: AE's typed dictionary omits some slots and flattens texture arrays.
        foreach (var texture in root.Elements("textures").Elements("texture"))
        {
            var name = texture.Element("slot")?.Value ?? "";
            var source = texture.Element("source")?.Value ?? string.Concat(texture.Nodes().OfType<XText>().Select(t => t.Value));
            foreach (var reference in source.Split(';', StringSplitOptions.TrimEntries))
                Resolve("texture", reference, path, slot: Short(name));
        }
        return slots;
    }

    private PackFile? Resolve(string kind, string raw, string? from = null, int? lod = null, int? part = null, string? slot = null)
    {
        if (Items.Count >= 16384)
            throw new InvalidDataException("Too many dependency entries.");
        string path;
        try { path = Paths.Asset(raw); }
        catch (ArgumentException)
        {
            Invalid(kind, raw, "Invalid pack path.", from, lod, part, slot);
            return null;
        }
        var planned = outputs?.GetValueOrDefault(path);
        var local = planned != null ? PackFile.CreateFromBytes(Path.GetFileName(path), planned) : target.FindFile(path);
        var active = planned != null ? target : containers.LastOrDefault(p => p.ContainsFile(path));
        // Preview follows the assets actually picked by AE. Save checks must still inspect the
        // destination's own bytes and flag the override instead of silently accepting it.
        if (useActiveDependencies && from != null && active != target)
            local = null;
        var owner = local != null ? target : from == null ? null : active;
        var file = local ?? owner?.FindFile(path);
        var status = file == null ? "missing" :
            owner == target && ignored.Contains(path) ? "ignored" :
            owner == target && active != null && active != target ? "shadowed" :
            owner!.IsCaPackFile ? "game" : owner == target ? "local" : "external";
        string? detail = status == "shadowed" ? $"Overridden in AE by {active!.Name}" : null;
        if (file != null && planned == null)
        {
            try
            {
                if (owner!.ContainerType == PackFileContainerType.SystemFolder)
                    Paths.CheckProject(owner, path, file);
                var bytes = AssetData.Size(file);
                if (bytes <= 0)
                    throw new InvalidDataException("Empty file.");
                if (kind == "texture" && path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && bytes < 128)
                    throw new InvalidDataException("Truncated DDS header.");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Invalid(kind, path, e.Message, from, lod, part, slot);
                return null;
            }
        }
        Items.Add(new(kind, path, status, from, lod, part, slot, owner == null ? null : id(owner), owner?.Name, detail));
        return file;
    }

    private byte[] Read(PackFile file)
    {
        bytesRead += AssetData.Size(file);
        if (bytesRead > 128 * 1024 * 1024)
            throw new InvalidDataException("Model and material metadata exceed the scan budget.");
        return AssetData.Read(file);
    }

    private static string Short(string text) => text.Length > 256 ? text[..256] : text;

    private void Invalid(string kind, string path, string detail, string? from = null, int? lod = null,
        int? part = null, string? slot = null)
    {
        if (Items.Count >= 16384)
            throw new InvalidDataException("Too many dependency entries.");
        Items.Add(new(kind, Short(path), "invalid", from, lod, part, slot, Detail: Short(detail)));
    }
}
