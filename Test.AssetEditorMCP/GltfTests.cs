using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shared.GameFormats.RigidModel;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string ExportGlbTool = "ae_gltf_export";
    private const string ImportGlbTool = "ae_gltf_import";
    private const string InspectGlbTool = "ae_gltf_inspect";
    private const string StaticGlbPath = "mcp_check/static-general.rigid_model_v2";

    private static JsonObject ReadGlb(byte[] input)
    {
        Assert.That(input.AsSpan(0, 4).ToArray(), Is.EqualTo("glTF"u8.ToArray()));
        Assert.That(BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(4)), Is.EqualTo(2));
        Assert.That(BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(8)), Is.EqualTo(input.Length));
        var size = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(12));
        return JsonNode.Parse(input.AsSpan(20, size))!.AsObject();
    }

    private static byte[] ChangeGlb(byte[] input, Action<JsonObject> edit)
    {
        var json = ReadGlb(input);
        edit(json);
        var chunk = JsonSerializer.SerializeToUtf8Bytes(json);
        int size = (chunk.Length + 3) & ~3;
        var binary = input.AsSpan(20 + BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(12)));
        var bytes = new byte[20 + size + binary.Length];
        input.AsSpan(0, 20).CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), size);
        bytes.AsSpan(20, size).Fill(32);
        chunk.CopyTo(bytes, 20);
        binary.CopyTo(bytes.AsSpan(20 + size));
        return bytes;
    }

    private (string Pack, string Path, string Name, byte[] Bytes) ExportGlbFixture()
    {
        var packId = NewPack();
        var path = $"{Guid.NewGuid():N}.rigid_model_v2";
        ImportVariantGeometry(packId, path);
        var fileName = $"轮廓-{Guid.NewGuid():N}.glb";
        var output = Path.Combine(exchange, fileName);
        Assert.That(client.Call("ae_get_capabilities").GetProperty("gltfPluginLoaded").GetBoolean(), Is.True);
        var previous = Directory.GetFiles(exchange);
        var plan = client.Call(ExportGlbTool, new { packId, path, fileName });
        Assert.That(plan.GetProperty("applied").GetBoolean(), Is.False);
        var expectedSha256 = PlanHash(plan);
        client.Reject(ExportGlbTool, new { packId, path, fileName = "../evil.glb" });
        client.Reject(ExportGlbTool, new { packId, path, fileName = "change.gltf" });
        client.Reject(ExportGlbTool, new { packId, path, fileName = "change.glb", confirm = true, expectedSha256 });
        client.Reject(ExportGlbTool, new { packId, path, fileName, confirm = true });
        Assert.That(Directory.GetFiles(exchange), Is.EquivalentTo(previous));
        var args = new { packId, path, fileName, confirm = true, expectedSha256 };
        var done = client.Call(ExportGlbTool, args);
        Assert.That(done.GetProperty("applied").GetBoolean(), Is.True);
        Assert.That(Directory.GetFiles(exchange).Except(previous), Is.EquivalentTo(new[] { output }));
        client.Reject(ExportGlbTool, args);
        var data = File.ReadAllBytes(output);
        var hash = Convert.ToHexString(SHA256.HashData(data));
        Assert.That(hash, Is.EqualTo(plan.GetProperty("plan").GetProperty("sha256").GetString()));
        var root = ReadGlb(data);
        Assert.That(root["buffers"]![0]!["uri"], Is.Null);
        Assert.That(root["images"], Is.Null);
        var inspect = client.Call(InspectGlbTool, new { fileName });
        Assert.That(inspect.GetProperty("sourceSha256").GetString(), Is.EqualTo(hash));
        Assert.That(inspect.GetProperty("scene").GetRawText(), Is.EqualTo(done.GetProperty("plan").GetProperty("scene").GetRawText()));
        TestContext.Out.WriteLine($"Static GLB: {output}");
        return (packId, path, fileName, data);
    }

    [Test]
    public void StaticGlbRoundTripUsesTheNativeBuilderAndRejectsStalePlans()
    {
        var (packId, path, fileName, bytes) = ExportGlbFixture();
        var targetPath = $"parts/{Guid.NewGuid():N}.rigid_model_v2";
        var targetPackId = packId;
        var plan = client.Call(ImportGlbTool, new { fileName, targetPackId, targetPath });
        Assert.That(plan.GetProperty("applied").GetBoolean(), Is.False);
        var expectedSha256 = PlanHash(plan);
        var args = new { fileName, targetPackId, targetPath, confirm = true, expectedSha256 };
        var modified = ChangeGlb(bytes, root => root["nodes"]![0]!["translation"] = new JsonArray(1, 2, 3));
        File.WriteAllBytes(Path.Combine(exchange, fileName), modified);
        Assert.That(client.Reject(ImportGlbTool, args), Does.Contain("stale"));
        File.WriteAllBytes(Path.Combine(exchange, fileName), bytes);
        client.Reject(ImportGlbTool, new { fileName, targetPackId, targetPath = path });
        client.Reject(ImportGlbTool, new { fileName, targetPackId, targetPath = "wrong.wsmodel" });
        client.Reject(ImportGlbTool, new { fileName, targetPackId, targetPath = "other.rigid_model_v2", confirm = true, expectedSha256 });
        client.Reject("ae_asset_info", new { packId, path = targetPath });
        var result = client.Call(ImportGlbTool, args);
        Assert.That(result.GetProperty("written").GetProperty("needsPackSave").GetBoolean(), Is.True);
        client.Reject(ImportGlbTool, args);
        var readback = client.Call("ae_inspect_asset", new { packId, path = targetPath });
        Assert.That(readback.GetProperty("lods").GetArrayLength(), Is.EqualTo(1));
        Assert.That(readback.GetProperty("lods")[0].GetProperty("meshCount").GetInt32(), Is.EqualTo(1));
        var original = ReadModelCopy(packId, path).ModelList[0][0].Mesh;
        var converted = ReadModelCopy(packId, targetPath).ModelList[0][0].Mesh;
        Assert.That(converted.IndexList.Length, Is.EqualTo(original.IndexList.Length));
        for (var i = 0; i < original.IndexList.Length; i++)
        {
            var expected = original.VertexList[original.IndexList[i]];
            var actual = converted.VertexList[converted.IndexList[i]];
            Assert.That(actual.Position, Is.EqualTo(expected.Position), $"Position {i}");
            Assert.That(actual.Uv, Is.EqualTo(expected.Uv), $"UV {i}");
        }
        TestContext.Out.WriteLine($"GLB roundtrip verified {converted.IndexList.Length / 3} triangles.");
    }

    [Test, Explicit("Set AE_MCP_BLENDER_EXE to test the installed Blender in a new background process.")]
    public void BlenderGlbExchange()
    {
        var (packId, path, name, _) = ExportGlbFixture();
        var blender = Environment.GetEnvironmentVariable("AE_MCP_BLENDER_EXE") ?? throw new InvalidOperationException("Specify AE_MCP_BLENDER_EXE.");
        const string fileName = "from-blender.glb";
        RunBlender(blender, name, fileName, false);
        var info = client.Call(InspectGlbTool, new { fileName });
        var targetPath = "test/from-blender.rigid_model_v2";
        var plan = client.Call(ImportGlbTool, new { fileName, targetPackId = packId, targetPath });
        client.Call(ImportGlbTool, new { fileName, targetPackId = packId, targetPath, confirm = true, expectedSha256 = PlanHash(plan) });
        var original = ReadModelCopy(packId, path).ModelList[0].Single().Mesh;
        var result = ReadModelCopy(packId, targetPath).ModelList[0].Single().Mesh;
        Assert.That(result.IndexList.Length, Is.EqualTo(original.IndexList.Length));
        Assert.That(info.GetProperty("scene").GetProperty("triangles").GetInt32(), Is.EqualTo(original.IndexList.Length / 3));
        static double AverageX(RmvMesh mesh) => mesh.IndexList.Average(i => (double)mesh.VertexList[i].Position.X);
        Assert.That(AverageX(result), Is.EqualTo(AverageX(original) - 0.125).Within(0.0003));
        TestContext.Out.WriteLine($"AE verified X delta {AverageX(result) - AverageX(original):F6}, {result.IndexList.Length / 3} triangles.");
    }

    private RmvFile ReadModelCopy(string packId, string path)
    {
        var fileName = $"{Guid.NewGuid():N}.rigid_model_v2";
        client.Call("ae_export_asset", new { packId, path, fileName });
        return ModelFactory.Create().Load(File.ReadAllBytes(Path.Combine(exchange, fileName)));
    }

    private void CheckInstalledGlb(Func<string, object, JsonElement> call, string packId, string path)
    {
        const string fileName = "general-static.glb";
        const string targetPath = StaticGlbPath;
        var source = call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString();
        var plan = call(ExportGlbTool, new { packId, path, fileName });
        Assert.That(File.Exists(Path.Combine(exchange, fileName)), Is.False);
        var sent = call(ExportGlbTool, new { packId, path, fileName, confirm = true, expectedSha256 = PlanHash(plan) });
        Assert.That(sent.GetProperty("plan").GetProperty("sourceSha256").GetString(), Is.EqualTo(source));
        Assert.That(sent.GetProperty("plan").GetProperty("geometryPath").GetString(), Does.EndWith(".rigid_model_v2"));
        Assert.That(sent.GetProperty("plan").GetProperty("sourceLods").GetInt32(), Is.EqualTo(4));
        var inspected = call(InspectGlbTool, new { fileName });
        var scene = inspected.GetProperty("scene");
        Assert.That(scene.GetProperty("instances").GetInt32(), Is.EqualTo(4));
        Assert.That(scene.GetProperty("missingUv").GetInt32(), Is.Zero);
        Assert.That(scene.GetProperty("missingNormals").GetInt32(), Is.Zero);
        var import = call(ImportGlbTool, new { fileName, targetPackId = packId, targetPath });
        var result = call(ImportGlbTool, new { fileName, targetPackId = packId, targetPath, confirm = true, expectedSha256 = PlanHash(import) });
        Assert.That(result.GetProperty("written").GetProperty("savedToFolder").GetBoolean(), Is.True);
        var saved = call("ae_inspect_asset", new { packId, path = targetPath });
        var lods = saved.GetProperty("lods");
        Assert.That(lods.GetArrayLength(), Is.EqualTo(1));
        Assert.That(lods[0].GetProperty("meshCount").GetInt32(), Is.EqualTo(4));
        Assert.That(lods[0].GetProperty("totalLodIndexSize").GetInt32(), Is.EqualTo(scene.GetProperty("triangles").GetInt32() * 6));
        var original = call("ae_inspect_asset", new { packId, path = sent.GetProperty("plan").GetProperty("geometryPath").GetString() });
        var before = original.GetProperty("lods")[0].GetProperty("totalLodIndexSize").GetInt32() / 6;
        Assert.That(call("ae_asset_info", new { packId, path }).GetProperty("sha256").GetString(), Is.EqualTo(source));
        TestContext.Out.WriteLine($"Static GLB: {before} source triangles, {scene}, {inspected.GetProperty("bytes")} bytes.");
    }

    [Test]
    public void GlbRejectsSidecarsInvalidGraphsSkinsAndTruncation()
    {
        var (packId, _, _, bytes) = ExportGlbFixture();
        var fileName = "invalid.glb";
        var targetPath = "rejected.rigid_model_v2";
        client.Reject(InspectGlbTool, new { fileName = "../invalid.glb" });
        foreach (var data in new[]
        {
            bytes[..^4],
            ChangeGlb(bytes, r => r["buffers"]![0]!["uri"] = "../outside.bin"),
            ChangeGlb(bytes, r => r["images"] = new JsonArray(new JsonObject { ["uri"] = "https://example.invalid/a.png" })),
            ChangeGlb(bytes, r => r["nodes"]![0]!["children"] = new JsonArray(0)),
            ChangeGlb(bytes, r => r["accessors"]![0]!["count"] = 100000000),
            ChangeGlb(bytes, r => r["animations"] = new JsonArray(new JsonObject())),
            ChangeGlb(bytes, r => r["skins"] = new JsonArray(new JsonObject())),
            ChangeGlb(bytes, r => r["meshes"]![0]!["primitives"]![0]!["mode"] = 1)
        })
        {
            File.WriteAllBytes(Path.Combine(exchange, fileName), data);
            client.Reject(InspectGlbTool, new { fileName });
            client.Reject(ImportGlbTool, new { fileName, targetPackId = packId, targetPath });
        }
        client.Reject("ae_asset_info", new { packId, path = targetPath });
    }
    private void RunBlender(string blender, string name, string fileName, bool rigged)
    {
        var isolated = Directory.CreateDirectory(Path.Combine(exchange, "blender-user")).FullName;
        var start = new ProcessStartInfo(blender)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = exchange
        };
        foreach (var directory in new[] { "RESOURCES", "CONFIG", "SCRIPTS", "DATAFILES", "EXTENSIONS" })
            start.Environment["BLENDER_USER_" + directory] = Path.Combine(isolated, directory);
        start.Environment["TEMP"] = start.Environment["TMP"] = isolated;
        foreach (var arg in new[] { "--background", "--factory-startup", "--disable-autoexec", "--offline-mode",
            "--python-exit-code", "1", "--python", Path.Combine(Root, "Test.AssetEditorMCP", "Clients", rigged ? "blender_rig.py" : "blender_exchange.py"),
            "--", Path.Combine(exchange, name), Path.Combine(exchange, fileName) })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Blender exchange timed out.");
        }
        var messages = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        TestContext.Out.WriteLine(messages);
        Assert.That(process.ExitCode, Is.Zero, messages);
        Assert.That(messages, Does.Contain(rigged ? "rigged GLB export" : "static GLB export"));
    }

    private void CheckRiggedExchange(string packId, string path, string targetPackId)
    {
        const string output = "general-rig.glb";
        var animationPaths = new[] { GeneralIdle };
        const string export = "ae_gltf_export_rigged", import = "ae_gltf_import_rigged";
        var plan = client.Call(export, new { packId, path, fileName = output, animationPaths });
        Assert.That(File.Exists(Path.Combine(exchange, output)), Is.False);
        client.Call(export, new { packId, path, fileName = output, animationPaths, confirm = true, expectedSha256 = PlanHash(plan) });
        var fileName = output;
        if (Environment.GetEnvironmentVariable("AE_MCP_BLENDER_EXE") is string blender)
        {
            fileName = "blender-rig.glb";
            RunBlender(blender, output, fileName, true);
        }
        var scene = client.Call(InspectGlbTool, new { fileName }).GetProperty("scene");
        TestContext.Out.WriteLine($"Rigged GLB: {scene}");
        foreach (var field in new[] { "images", "skins", "animations", "materials" })
            Assert.That(scene.GetProperty(field).GetInt32(), Is.Positive);
        var targetDirectory = "mcp-tests/rigged";
        var load = client.Call(import, new { fileName, targetPackId, targetDirectory });
        TestContext.Out.WriteLine($"Rigged import: {load.GetProperty("steps")}");
        var result = client.Call(import, new { fileName, targetPackId, targetDirectory, confirm = true, expectedSha256 = PlanHash(load) });
        Assert.That(result.GetProperty("completedCount").GetInt32(), Is.GreaterThan(1));
    }
}
