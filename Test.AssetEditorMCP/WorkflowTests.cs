using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Events;
using Shared.Core.PackFiles.Events;
using Shared.GameFormats.Wwise.Wem.V132;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string Workflow = "ae_workflow_run", Inventory = "ae_workflow_inspect", BuildMod = "ae_workflow_build";

    private static object ActionFor(Func<string, object, JsonElement> call, string tool, string packId,
        string path, string targetPath, object? options = null) =>
        new { tool, packId, path, targetPath, options, sourceSha256 = call("ae_asset_info", new { packId, path }).GetProperty("sha256") };

    private static JsonElement RunActions(Func<string, object, JsonElement> call, string targetPackId, object[] steps)
    {
        var preview = call(Workflow, new { targetPackId, steps });
        Assert.That(preview.GetProperty("canApply").GetBoolean(), Is.True);
        Assert.That(preview.GetProperty("steps").GetArrayLength(), Is.EqualTo(steps.Length));
        var receipt = preview.GetProperty("receipt");
        var pending = call(VerifyBatch, new { packId = targetPackId, receipt });
        Assert.That(pending.GetProperty("missing").GetInt32(), Is.EqualTo(steps.Length));
        var done = call(Workflow, new { targetPackId, steps, confirm = true, expectedSha256 = PlanHash(preview) });
        Assert.That(done.GetProperty("state").GetString(), Is.EqualTo("complete"));
        Assert.That(done.GetProperty("completed").GetArrayLength(), Is.EqualTo(steps.Length));
        Assert.That(call(VerifyBatch, new { packId = targetPackId, receipt }).GetProperty("complete").GetBoolean(), Is.True);
        return done;
    }

    private static JsonElement BuildActions(Func<string, object, JsonElement> call, string packId, string fileName, JsonElement done)
    {
        var report = call(Inventory, new { packId });
        Assert.That(report.GetProperty("ready").GetBoolean(), Is.True, report.ToString());
        Assert.That(report.GetProperty("manifestSha256").GetString(), Is.EqualTo(done.GetProperty("manifestSha256").GetString()));
        var receipt = report.GetProperty("receipt");
        var preview = call(BuildMod, new { packId, receipt, fileName });
        Assert.That(preview.GetProperty("applied").GetBoolean(), Is.False);
        var saved = call(BuildMod, new { packId, receipt, fileName, confirm = true, expectedSha256 = PlanHash(preview) });
        Assert.That(saved.GetProperty("verified").GetInt32(), Is.EqualTo(receipt.GetArrayLength()));
        var path = saved.GetProperty("saved").GetProperty("output").GetString()!;
        Assert.That(saved.GetProperty("sha256").GetString(), Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        TestContext.Out.WriteLine($"Workflow {fileName}: verified {saved.GetProperty("verified")} assets, {saved.GetProperty("integrityFiles").GetArrayLength()} AE entries, {saved.GetProperty("bytes")} bytes.");
        return saved;
    }

    private static void CheckGameWorkflow(Func<string, object, JsonElement> call, string packId, string targetPackId)
    {
        object[] steps =
        [
            ActionFor(call, VfxEdit, packId, "vfx/cine_large_fire_smoke.xml", "vfx/workflow.xml",
                new { id = "fire", property = "EffectedByWindFactor", value = .012f }),
            ActionFor(call, BmdMove, packId, "prefabs/bloodfall_01.bmd", "prefabs/workflow.bmd",
                new { kind = "vfx", index = 0, position = new[] { 1f, 9f, .5f } }),
            ActionFor(call, CscEdit, packId, "composite_scene/campaign_advice_settlement_marker.csc", "scenes/workflow.csc",
                new { focusPoint = new[] { -1f, 0, .125f } }),
            ActionFor(call, ConvertClip, packId, "audio/wwise/10009704.wem", "audio/workflow.wav", new { gainDb = -2, endFrame = 10000 })
        ];
        var done = RunActions(call, targetPackId, steps);
        Assert.That(done.GetProperty("writesImmediately").GetBoolean(), Is.True);
        var saved = BuildActions(call, targetPackId, "workflow-wh3.pack", done);
        Assert.That(saved.GetProperty("saved").GetProperty("folderBuild").GetBoolean(), Is.True);
        Assert.That(call(AudioRead, new { packId = targetPackId, path = "audio/workflow.wav" })
            .GetProperty("audio").GetProperty("frames").GetInt32(), Is.EqualTo(10000));
    }

    [Test]
    public void WorkflowStagesAllOperationsLinksScenesAndReopensACompletePack()
    {
        EnsureGameFixture();
        var source = NewPack();
        ImportFixture(source, "flow/a.csc", CscFixture());
        ImportFixture(source, "flow/scene.bmd", SceneFixture());
        ImportFixture(source, "flow/input.wav", Tone());
        ImportFixture(source, "flow/bank.bnk", TestBank(WemFile.CreateFromWavBytes(Tone()).WriteData()));
        ImportFixture(source, "flow/input.anim", SampleClip(8));
        ImportFixture(source, "flow/red.dds", RedDxt1());
        ImportFixture(source, "vfx/workflow-original.xml", Encoding.UTF8.GetBytes(EffectXml));
        client.Call("ae_write_text", new { packId = source, path = "flow/info.txt", text = "Mod 说明" });
        var target = NewPack();
        object Step(string tool, string path, string targetPath, object? options = null) =>
            ActionFor((n, a) => client.Call(n, a), tool, source, path, targetPath, options);
        object[] steps =
        [
            Step("link_csc", "flow/scene.bmd", "prefabs/linked.bmd", new { index = 0, scenePath = "scenes/linked.csc" }),
            Step(CscEdit, "flow/a.csc", "scenes/linked.csc", new { duration = 8f }),
            Step(BmdMove, "flow/scene.bmd", "prefabs/moved.bmd", new { kind = "vfx", index = 0, position = new[] { 1, 2, 3 } }),
            Step(VfxEdit, "vfx/workflow-original.xml", "vfx/linked.xml", new { id = "mist", property = "speed", value = 1.25f }),
            Step(ConvertClip, "flow/input.wav", "audio/linked.wem", new { gainDb = -3 }),
            Step(ExtractMedia, "flow/bank.bnk", "audio/copied.wem", new { id = 4000000001u }),
            Step(TrimTool, "flow/input.anim", "animations/short.anim", new { firstFrame = 2, lastFrame = 5 }),
            Step("ae_texture_convert", "flow/red.dds", "textures/linked.png"),
            Step("ae_copy_asset", "flow/info.txt", "docs/readme.txt")
        ];
        var done = RunActions((n, a) => client.Call(n, a), target, steps);
        var receipt = done.GetProperty("receipt");
        client.Reject(BuildMod, new { packId = target, receipt, fileName = "workflow.pack", confirm = true, expectedSha256 = "stale" });
        client.Reject(BuildMod, new { packId = target, receipt = receipt.EnumerateArray().Skip(1).ToArray(), fileName = "workflow.pack" });
        Assert.That(File.Exists(Path.Combine(exchange, "workflow.pack")), Is.False);
        BuildActions((n, a) => client.Call(n, a), target, "workflow.pack", done);
        var original = Path.Combine(exchange, "workflow.pack");
        var originalHash = File.ReadAllBytes(original);
        var added = "docs/extra.txt";
        client.Call("ae_write_text", new { packId = target, path = added, text = "另存" });
        client.Reject(BuildMod, new { packId = target, receipt, fileName = "again.pack" });
        var updated = client.Call(Inventory, new { packId = target });
        var copy = new { packId = target, fileName = "again.pack", manifestSha256 = updated.GetProperty("manifestSha256") };
        var copyPlan = client.Call(BuildMod, copy);
        Assert.That(copyPlan.GetProperty("plan").GetProperty("detachedCopy").GetBoolean(), Is.True);
        var result = client.Call(BuildMod, new { copy.packId, copy.fileName, copy.manifestSha256, confirm = true, expectedSha256 = PlanHash(copyPlan) });
        Assert.That(result.GetProperty("saved").GetProperty("pendingPackChanges").GetBoolean(), Is.True);
        Assert.That(File.ReadAllBytes(original), Is.EqualTo(originalHash));
        Assert.That(ui.Invoke(() => Reopen(Path.Combine(exchange, copy.fileName), @"docs\extra.txt")), Is.EqualTo(Encoding.UTF8.GetBytes("另存")));
        client.Reject(BuildMod, copy);
        var bmd = client.Call(BmdRead, new { packId = target, path = "prefabs/linked.bmd", kind = "csc" });
        Assert.That(bmd.GetProperty("items")[0].GetProperty("reference").GetString(), Is.EqualTo("scenes/linked.csc"));
        Assert.That(client.Call(CscRead, new { packId = target, path = "scenes/linked.csc" }).GetProperty("duration").GetSingle(), Is.EqualTo(8));
        var clip = client.Call(SampleTool, new { packId = target, path = "animations/short.anim", frame = 3 });
        Assert.That(clip.GetProperty("frameCount").GetInt32(), Is.EqualTo(4));
        Assert.That(ui.Invoke(() => Reopen(Path.Combine(exchange, "workflow.pack"), @"docs\readme.txt")), Is.EqualTo(Encoding.UTF8.GetBytes("Mod 说明")));
    }

    [Test]
    public void WorkflowRecoveryRequiresAnIdenticalManifestAndSkipsCompletedFiles()
    {
        var source = NewPack();
        ImportFixture(source, "recovery/source.csc", CscFixture());
        ImportFixture(source, "recovery/scene.bmd", SceneFixture());
        var targetPackId = NewPack();
        object[] steps = [
            ActionFor((n, a) => client.Call(n, a), CscEdit, source, "recovery/source.csc", "recovery/a.csc", new { duration = 12f }),
            ActionFor((n, a) => client.Call(n, a), "link_csc", source, "recovery/scene.bmd", "recovery/b.bmd",
                new { index = 0, scenePath = "recovery/a.csc" })
        ];
        var preview = client.Call(Workflow, new { targetPackId, steps });
        var listener = new object();
        var original = ui.Invoke(() => Packs.GetEditablePack());
        var hub = host.GetRequiredService<IGlobalEventHub>();
        var injected = false;
        ui.Invoke(() => hub.Register<PackFileContainerFilesAddedEvent>(listener, e =>
        {
            if (injected || e.AddedFiles.All(f => f.Name != "a.csc")) return;
            injected = true;
            Packs.SetEditablePack(null);
        }));
        try
        {
            var failed = client.Send("tools/call", new { name = Workflow,
                arguments = new { targetPackId, steps, confirm = true, expectedSha256 = PlanHash(preview) } });
            Assert.That(failed.GetProperty("isError").GetBoolean(), Is.True);
            Assert.That(failed.GetProperty("structuredContent").GetProperty("state").GetString(), Is.EqualTo("interrupted"));
        }
        finally { ui.Invoke(() => { hub.UnRegister(listener); Packs.SetEditablePack(original); }); }
        Assert.That(injected, Is.True);
        var receipt = preview.GetProperty("receipt");
        var partial = client.Call(VerifyBatch, new { packId = targetPackId, receipt });
        Assert.That(partial.GetProperty("matching").GetInt32(), Is.EqualTo(1));
        client.Reject(Workflow, new { targetPackId, steps, resumeSha256 = "old" });
        var resumeSha256 = preview.GetProperty("manifestSha256").GetString();
        var retry = client.Call(Workflow, new { targetPackId, steps, resumeSha256 });
        Assert.That(retry.GetProperty("summary").GetProperty("same").GetInt32(), Is.EqualTo(1));
        var completed = client.Call(Workflow, new { targetPackId, steps, resumeSha256, confirm = true, expectedSha256 = PlanHash(retry) });
        Assert.That(completed.GetProperty("completed").GetArrayLength(), Is.EqualTo(1));
        Assert.That(client.Call(VerifyBatch, new { packId = targetPackId, receipt }).GetProperty("complete").GetBoolean(), Is.True);
    }

    [Test]
    public void WorkflowRejectsUnexpectedInputsAndStaleApprovalsBeforeWriting()
    {
        var packId = NewPack();
        const string path = "flow/before.wav", targetPath = "flow/after.wav";
        ImportFixture(packId, path, Tone());
        var sourceSha256 = client.Call(AudioRead, new { packId, path }).GetProperty("sourceSha256").GetString();
        object Make(string tool, object options, string dest, string? hash = null) =>
            new { tool, options, packId, path, targetPath = dest, sourceSha256 = hash ?? sourceSha256 };
        var first = Make(ConvertClip, new { gainDb = -2 }, targetPath);
        foreach (var second in new[]
        {
            Make(ConvertClip, new { gainDb = -4 }, "FLOW/AFTER.WAV"),
            Make(ConvertClip, new { confirm = true }, "flow/next.wav"),
            Make(ConvertClip, new { GainDb = -2 }, "flow/next.wav"),
            Make(ConvertClip, new { endFrame = "4800" }, "flow/next.wav"),
            Make(ConvertClip, new { endFrame = 4 }, "flow/next.wav", "old"),
            Make(ConvertClip, new { gainDb = -1 }, "../other.wav"),
            Make("ae_export_asset", new { }, "flow/export.wav"),
            Make("link_csc", new { index = 0, scenePath = "other.csc" }, "flow/test.bmd")
        })
            client.Reject(Workflow, new { targetPackId = packId, steps = new[] { first, second } });
        var preview = client.Call(Workflow, new { targetPackId = packId, steps = new[] { first } });
        client.Reject(Workflow, new { targetPackId = packId, steps = new[] { Make(ConvertClip, new { gainDb = -3 }, targetPath) },
            confirm = true, expectedSha256 = PlanHash(preview) });
        client.Reject("ae_asset_info", new { packId, path = targetPath });
        client.Call("ae_write_text", new { packId, path = "flow/unresolved.variantmeshdefinition", text = "<VARIANT_MESH model=\"missing/m.rigid_model_v2\"/>" });
        var blocked = client.Call(Inventory, new { packId });
        Assert.That(blocked.GetProperty("ready").GetBoolean(), Is.False);
        client.Reject(BuildMod, new { packId, receipt = blocked.GetProperty("receipt"), fileName = "blocked.pack" });
    }
}
