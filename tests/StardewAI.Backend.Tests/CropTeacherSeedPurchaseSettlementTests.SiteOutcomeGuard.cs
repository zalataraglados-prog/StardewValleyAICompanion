using System.Reflection;
using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstalledSiteOutcomeChecksOneFullGuardPerSynchronousBoundary(bool clearance)
    {
        var till = clearance ? null : new SiteTillNativeFixture(productTransport: true);
        var clear = clearance ? new SiteClearanceNativeFixture() : null;
        var files = clear?.Files ?? till!.Files;
        using var runtime = files.F.Runtime;
        await using var owner = await files.F.Files.Open();
        var receipt = clear?.ReceiptPath ?? till!.ReceiptPath;
        var after = clear?.AfterPath ?? till!.AfterPath;
        async Task<JsonObject> Native()
        {
            if (clear is not null) await clear.Build(); else await till!.Build();
            await ContentAddressedJsonArtifactStore.WriteAsync(after, File.ReadAllText(after),
                ContentAddressedJsonArtifactStore.ContentAddressedGzipMode);
            return new JsonObject { ["execution_path"] = receipt, ["after_snapshot_path"] = after };
        }

        CropTeacherManagedSeedOperation op;
        if (clear is not null)
        {
            op = await owner.CompileAndAdmitOriginalClearanceAsync(() => Task.FromResult(clear.OwnerCompilation));
            await owner.ExecuteOriginalClearanceAsync(op, runtime.Client, Native);
        }
        else
        {
            var compilation = TillOwnerCompilation(files) with { ReceiptPath = receipt, AfterSnapshotPath = after };
            op = await owner.CompileAndAdmitOriginalTillingAsync(() => Task.FromResult(compilation));
            await owner.ExecuteOriginalTillingAsync(op, runtime.Client, Native);
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var guardProperty = op.GetType().GetProperty("RuntimeArtifactGuard", flags)!;
        var guard = (Action)guardProperty.GetValue(op)!;
        var validate = owner.GetType().GetMethod("ValidateSupportingTransition", flags)!
            .CreateDelegate<Action<CropTeacherManagedSeedOperation>>(owner);
        var require = owner.GetType().GetMethod("RequireOperation", flags)!
            .CreateDelegate<Action<CropTeacherManagedSeedOperation>>(owner);
        int HashCount(string label, Action check)
        {
            var tracePath = Path.Combine(Path.GetDirectoryName(after)!, label + ".trace.json");
            using (var session = ValidationTraceSession.TryStart(tracePath, label, "test", "1", null, null, 0))
            {
                check();
                session!.Complete(0);
            }
            return JsonNode.Parse(File.ReadAllText(tracePath))!["operations"]!.AsArray()
                .Where(row => (string?)row!["operation_kind"] == "logical_artifact_hash")
                .Sum(row => (int)row!["invocation_count"]!);
        }

        var standalone = HashCount("standalone", guard);
        Assert.True(standalone > 0);
        Assert.Equal(standalone, HashCount("transition", () => validate(op)));
        Assert.Equal(standalone, HashCount("owner", () => require(op)));

        // A non-null, unrelated callback is not proof of full outcome validation.
        guardProperty.SetValue(op, (Action)(() => { }));
        Assert.Throws<InvalidDataException>(() => require(op));
        guardProperty.SetValue(op, null);
        Assert.Throws<InvalidDataException>(() => validate(op));
        guardProperty.SetValue(op, guard);
        require(op);

        // No validation survives a call, even with an enclosing warm read session.
        using var warm = InvocationReadSession.Start(new[] { after });
        _ = ContentAddressedJsonArtifactReader.ReadAllText(after);
        var manifest = File.ReadAllBytes(after);
        var blob = Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(after)!, "_snapshot-blobs"),
            "*.json.gz", SearchOption.AllDirectories).First();
        var role = clearance ? "clearance" : "till";
        var result = Path.Combine(op.RuntimeDirectory, role + "-native-result.json");
        foreach (var path in new[] { files.Observation, receipt, (clear?.JournalPath ?? till!.JournalPath) + ".gz",
            Path.Combine(op.RuntimeDirectory, role + "-native-claim.json"), result, blob })
        {
            var bytes = File.ReadAllBytes(path);
            var modified = bytes.ToArray();
            modified[0] ^= 0xff;
            var time = File.GetLastWriteTimeUtc(path);
            File.WriteAllBytes(path, modified);
            File.SetLastWriteTimeUtc(path, time);
            Assert.ThrowsAny<InvalidDataException>(guard);
            Assert.ThrowsAny<InvalidDataException>(() => validate(op));
            Assert.ThrowsAny<InvalidDataException>(() => require(op));
            Assert.Equal(manifest, File.ReadAllBytes(after));
            File.WriteAllBytes(path, bytes);
            validate(op);
        }
        var original = File.ReadAllBytes(result);
        File.Delete(result);
        try { Assert.Throws<FileNotFoundException>(() => validate(op)); }
        finally { File.WriteAllBytes(result, original); }
        require(op);
        Assert.Equal(0, runtime.Handler.Commits);
    }
}
