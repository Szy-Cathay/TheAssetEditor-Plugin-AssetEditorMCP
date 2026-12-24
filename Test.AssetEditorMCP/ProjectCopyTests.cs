using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shared.Core.Events;
using Shared.Core.Games;
using Shared.Core.PackFiles;
using Shared.Core.PackFiles.Events;
using Shared.Core.PackFiles.Models;
using Shared.Core.PackFiles.Models.Containers;
using Shared.Core.PackFiles.Utility;
using Shared.Core.Services;

namespace Test.AssetEditorMCP;

public sealed partial class HostTests
{
    private const string CopyBatch = "ae_project_copy";
    private const string VerifyBatch = "ae_project_verify";

    private static JsonElement CheckInstalledBatch(Func<string, object, JsonElement> call, string packId, string note)
    {
        var project = call(CopyBatch, new { targetPackId = packId, files = new[] { new { packId, path = ModelPath } }, includeDependencies = true });
        var summary = project.GetProperty("summary");
        Assert.That(summary.GetProperty("gameDependenciesSkipped").GetInt32(), Is.Positive);
        Assert.That(summary.GetProperty("same").GetInt32(), Is.GreaterThan(1));
        Assert.That(summary.GetProperty("create").GetInt32(), Is.Zero);
        TestContext.Out.WriteLine($"Project dependency plan: {summary}");
        var files = new[]
        {
            new { packId, path = note, targetPath = "test/copy.txt" },
            new { packId, path = note, targetPath = "test/copy.txt" },
            new { packId, path = StaticGlbPath, targetPath = "test/general.rigid_model_v2" }
        };
        var plan = call(CopyBatch, new { targetPackId = packId, files });
        var result = call(CopyBatch, new { targetPackId = packId, files, confirm = true, expectedSha256 = PlanHash(plan) });
        Assert.That(result.GetProperty("state").GetString(), Is.EqualTo("complete"));
        Assert.That(result.GetProperty("completed").GetArrayLength(), Is.EqualTo(2));
        var receipt = project.GetProperty("receipt").EnumerateArray().Concat(plan.GetProperty("receipt").EnumerateArray()).ToArray();
        var verified = call(VerifyBatch, new { packId, receipt });
        Assert.That(verified.GetProperty("complete").GetBoolean(), Is.True);
        return JsonSerializer.SerializeToElement(receipt);
    }

    [Test]
    public void ProjectCopyMergesReferencesWithoutLosingNamesAndChecksArchivedBytes()
    {
        EnsureGameFixture();
        var packId = NewPack();
        const string path = "copy/source.txt", text = "共享内容 · 世界";
        client.Call("ae_write_text", new { packId, path, text });
        var targetPackId = NewPack();
        var files = new[] {
            new { packId, path, targetPath = "batch/main.txt" },
            new { packId, path, targetPath = "BATCH\\MAIN.TXT" },
            new { packId, path, targetPath = "batch/alias.txt" }
        };
        var plan = client.Call(CopyBatch, new { targetPackId, files });
        var summary = plan.GetProperty("summary");
        Assert.That(summary.GetProperty("create").GetInt32(), Is.EqualTo(2));
        Assert.That(summary.GetProperty("repeatedReferences").GetInt32(), Is.EqualTo(1));
        Assert.That(summary.GetProperty("distinctContents").GetInt32(), Is.EqualTo(1));
        Assert.That(plan.GetProperty("items")[1].GetProperty("duplicateOfIndex").GetInt32(), Is.Zero);
        var receipt = plan.GetProperty("receipt");
        JsonElement Verify(string id) => client.Call(VerifyBatch, new { packId = id, receipt });
        Assert.That(Verify(targetPackId).GetProperty("missing").GetInt32(), Is.EqualTo(2));
        var args = new { targetPackId, files, confirm = true, expectedSha256 = PlanHash(plan) };
        var written = client.Call(CopyBatch, args);
        Assert.That(written.GetProperty("state").GetString(), Is.EqualTo("complete"));
        Assert.That(written.GetProperty("completed").GetArrayLength(), Is.EqualTo(2));
        Assert.That(written.GetProperty("needsPackSave").GetBoolean(), Is.True);
        client.Reject(CopyBatch, args);
        var repeat = client.Call(CopyBatch, new { targetPackId, files });
        Assert.That(repeat.GetProperty("summary").GetProperty("same").GetInt32(), Is.EqualTo(2));
        Assert.That(repeat.GetProperty("manifestSha256").GetString(), Is.EqualTo(plan.GetProperty("manifestSha256").GetString()));
        var skipped = client.Call(CopyBatch, new { targetPackId, files, confirm = true, expectedSha256 = PlanHash(repeat) });
        Assert.That(skipped.GetProperty("completed").GetArrayLength(), Is.Zero);
        Assert.That(skipped.GetProperty("needsPackSave").GetBoolean(), Is.False);
        Assert.That(Verify(targetPackId).GetProperty("complete").GetBoolean(), Is.True);
        var output = client.Call("ae_save_pack", new { packId = targetPackId, fileName = "batch-save.pack", confirm = true }).GetProperty("output").GetString()!;
        File.Copy(output, Path.Combine(exchange, "batch-loaded.pack"));
        var reopened = client.Call("ae_load_pack", new { fileName = "batch-loaded.pack" }).GetProperty("packId").GetString()!;
        Assert.That(Verify(reopened).GetProperty("matching").GetInt32(), Is.EqualTo(2));
        Assert.That(client.Call("ae_read_text", new { packId = reopened, path = "batch/main.txt" }).GetProperty("text").GetString(), Is.EqualTo(text));
        client.Reject(VerifyBatch, new { packId = reopened, receipt = new[] { receipt[0], receipt[0] } });
        client.Reject(VerifyBatch, new { packId = reopened, receipt = new[] { new { path, sha256 = "short" } } });
    }

    [Test]
    public void ProjectCopyPreflightRejectsConflictsAndStaleSourcesBeforeAnyWrite()
    {
        var targetPackId = NewPack();
        void Add(string path, string text) => client.Call("ae_write_text", new { packId = targetPackId, path, text });
        Add("one.txt", "one");
        Add("two.txt", "two");
        object Pick(string path, string targetPath) => new { packId = targetPackId, path, targetPath };
        var fresh = Pick("one.txt", "new.txt");
        var files = new[] { fresh, Pick("one.txt", "two.txt") };
        var blocked = client.Call(CopyBatch, new { targetPackId, files });
        Assert.That(blocked.GetProperty("canApply").GetBoolean(), Is.False);
        Assert.That(blocked.GetProperty("summary").GetProperty("conflicts").GetInt32(), Is.EqualTo(1));
        client.Reject(CopyBatch, new { targetPackId, files, confirm = true, expectedSha256 = PlanHash(blocked) });
        client.Reject(CopyBatch, new { targetPackId, files = new[] { fresh, Pick("two.txt", "new.txt") } });
        client.Reject(CopyBatch, new { targetPackId, files = new[] { fresh, Pick("two.txt", "new.txt/file") } });
        client.Reject(CopyBatch, new { targetPackId, files = new[] { Pick("two.txt", "../new.txt") } });
        client.Reject(CopyBatch, new { targetPackId, files = Array.Empty<object>() });
        var duplicates = client.Call(CopyBatch, new { targetPackId, files = Enumerable.Repeat(fresh, 65).ToArray() });
        Assert.That(duplicates.GetProperty("summary").GetProperty("selected").GetInt32(), Is.EqualTo(65));
        Assert.That(duplicates.GetProperty("summary").GetProperty("destinations").GetInt32(), Is.EqualTo(1));
        client.Reject(CopyBatch, new { targetPackId, files = new[] { fresh }, includeExternal = true });
        var pending = client.Call(CopyBatch, new { targetPackId, files = new[] { fresh } });
        var expectedSha256 = client.Call("ae_asset_info", new { packId = targetPackId, path = "one.txt" }).GetProperty("sha256").GetString();
        client.Call("ae_write_text", new { packId = targetPackId, path = "one.txt", text = "replacement", expectedSha256 });
        client.Reject(CopyBatch, new { targetPackId, files = new[] { fresh }, confirm = true, expectedSha256 = PlanHash(pending) });
        client.Reject(CopyBatch, new { targetPackId, files = new[] { fresh }, resumeSha256 = pending.GetProperty("manifestSha256").GetString() });
        client.Reject("ae_asset_info", new { packId = targetPackId, path = "new.txt" });
        var verify = client.Call(VerifyBatch, new { packId = targetPackId, receipt = blocked.GetProperty("receipt") });
        Assert.That(verify.GetProperty("changed").GetInt32(), Is.EqualTo(1));
        Assert.That(verify.GetProperty("missing").GetInt32(), Is.EqualTo(1));
    }

    [Test]
    public void ProjectCopyExpandsDependenciesAndProtectsFolderProjects()
    {
        EnsureGameFixture();
        const string material = "copy-deps/main.xml.material";
        var other = NewPack();
        ImportFixture(other, "copy-deps/external.dds", RedDxt1());
        var packId = NewPack();
        ImportFixture(packId, "copy-deps/local.dds", RedDxt1());
        client.Call("ae_write_text", new { packId, path = material, text = "<material><textures><texture><slot>t_xml_diffuse_base</slot>" +
            "<source>copy-deps/local.dds;copy-deps/external.dds</source></texture></textures></material>" });
        var dir = Directory.CreateDirectory(Path.Combine(exchange, "copy-project")).FullName;
        ui.Invoke(() =>
        {
            var project = new SystemFolderContainer(dir, Game.Warhammer3, host.GetRequiredService<IFileSystemAccess>());
            Packs.AddContainer(project);
            Packs.SetEditablePack(project);
        });
        var targetPackId = client.Call("ae_status").GetProperty("editablePackId").GetString()!;
        var files = new[] { new { packId, path = material } };
        var reserved = new[] { new { packId, path = material, targetPath = ".git/config" } };
        var blocked = client.Call(CopyBatch, new { targetPackId, files = reserved });
        Assert.That(blocked.GetProperty("state").GetString(), Is.EqualTo("blocked"));
        client.Reject(CopyBatch, new { targetPackId, files = reserved, confirm = true, expectedSha256 = PlanHash(blocked) });
        client.Reject(CopyBatch, new { targetPackId, includeDependencies = true,
            files = new[] { new { packId, path = material, targetPath = "renamed.xml.material" } } });
        Assert.That(client.Reject(CopyBatch, new { targetPackId, files, includeDependencies = true }), Does.Contain("includeExternal"));
        var before = client.Call(CopyBatch, new { targetPackId, files, includeDependencies = true, includeExternal = true });
        Assert.That(before.GetProperty("summary").GetProperty("create").GetInt32(), Is.EqualTo(3));
        Assert.That(before.GetProperty("summary").GetProperty("otherPackDependencies").GetInt32(), Is.EqualTo(1));
        Assert.That(File.Exists(Path.Combine(dir, material)), Is.False);
        var result = client.Call(CopyBatch, new { targetPackId, files, includeDependencies = true, includeExternal = true,
            confirm = true, expectedSha256 = PlanHash(before) });
        Assert.That(result.GetProperty("writesImmediately").GetBoolean(), Is.True);
        Assert.That(result.GetProperty("state").GetString(), Is.EqualTo("complete"));
        Assert.That(File.ReadAllBytes(Path.Combine(dir, "copy-deps/external.dds")), Is.EqualTo(RedDxt1()));
        var receipt = before.GetProperty("receipt");
        Assert.That(client.Call(VerifyBatch, new { packId = targetPackId, receipt }).GetProperty("complete").GetBoolean(), Is.True);
        var deps = client.Call("ae_check_model_dependencies", new { packId = targetPackId, path = material });
        Assert.That(deps.GetProperty("summary").GetProperty("ready").GetBoolean(), Is.True);
        File.WriteAllText(Path.Combine(dir, material), "Changed outside the editor");
        client.Reject(VerifyBatch, new { packId = targetPackId, receipt });
        client.Reject(CopyBatch, new { targetPackId, files });
    }

    [Test]
    public void ProjectCopyRecoversFromAConcurrentDestinationWithoutDeletingCompletedFiles()
    {
        var packId = NewPack();
        var files = new[] { "a", "b", "c" }.Select(s => new { packId, path = $"src/{s}.txt", targetPath = $"new/{s}.txt" }).ToArray();
        foreach (var f in files) client.Call("ae_write_text", new { f.packId, f.path, text = "same" });
        var targetPackId = NewPack();
        var first = client.Call(CopyBatch, new { targetPackId, files });
        var hub = host.GetRequiredService<IGlobalEventHub>();
        var listener = new object();
        var injected = false;
        ui.Invoke(() => hub.Register<PackFileContainerFilesAddedEvent>(listener, e =>
        {
            if (injected || e.AddedFiles.All(f => f.Name != "a.txt")) return;
            injected = true;
            Packs.AddFilesToPack(e.Container, [new NewPackFileEntry("new", PackFile.CreateFromBytes("b.txt", "same"u8.ToArray()))]);
        }));
        JsonElement failed;
        try
        {
            var response = client.Send("tools/call", new { name = CopyBatch,
                arguments = new { targetPackId, files, confirm = true, expectedSha256 = PlanHash(first) } });
            Assert.That(response.GetProperty("isError").GetBoolean(), Is.True);
            failed = response.GetProperty("structuredContent");
            Assert.That(failed.GetProperty("recovery").GetString(), Does.Contain("ae_project_verify"));
            var message = JsonSerializer.Deserialize<JsonElement>(response.GetProperty("content")[0].GetProperty("text").GetString()!);
            Assert.That(message.GetProperty("state").GetString(), Is.EqualTo("interrupted"));
        }
        finally { ui.Invoke(() => hub.UnRegister(listener)); }
        Assert.That(injected, Is.True);
        Assert.That(failed.GetProperty("state").GetString(), Is.EqualTo("interrupted"));
        Assert.That(failed.GetProperty("failedPath").GetString(), Is.EqualTo(@"new\b.txt"));
        Assert.That(failed.GetProperty("completed").GetArrayLength(), Is.EqualTo(1));
        var receipt = first.GetProperty("receipt");
        var partial = client.Call(VerifyBatch, new { packId = targetPackId, receipt });
        Assert.That(partial.GetProperty("missing").GetInt32(), Is.EqualTo(1));
        var resumeSha256 = first.GetProperty("manifestSha256").GetString();
        var next = client.Call(CopyBatch, new { targetPackId, files, resumeSha256 });
        Assert.That(next.GetProperty("summary").GetProperty("same").GetInt32(), Is.EqualTo(2));
        var done = client.Call(CopyBatch, new { targetPackId, files, resumeSha256, confirm = true, expectedSha256 = PlanHash(next) });
        Assert.That(done.GetProperty("completed").GetArrayLength(), Is.EqualTo(1));
        Assert.That(client.Call(VerifyBatch, new { packId = targetPackId, receipt }).GetProperty("complete").GetBoolean(), Is.True);
    }
}
