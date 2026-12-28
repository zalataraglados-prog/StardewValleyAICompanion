using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Fact]
    public async Task InstalledRouteGuardCoversAnIntermediateHop()
    {
        using var f = new OwnedRouteFixture(multiHop: true);
        await using var owner = await f.Files.Open();
        var op = await f.Prepare(owner);
        await owner.ExecuteOriginalRouteAsync(op, f.Runtime.Client, () => f.EmitNative());
        CheckInstalledGuard(owner, op);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstalledWateringGuardCoversVerifiedPrefix(bool partial)
    {
        using var f = new OwnedWateringFixture();
        await using var owner = await f.Shared.Files.Open();
        var op = await f.Prepare(owner);
        await owner.ExecuteOriginalWateringAsync(op, f.Shared.Runtime.Client,
            () => f.EmitNative(applied: partial ? 1 : 2, failedSuffix: partial));
        CheckInstalledGuard(owner, op);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstalledOvernightAndHarvestGuardsKeepIndependentHeadChecks(bool harvest)
    {
        using var f = new OvernightFixture();
        await using var owner = await f.Open();
        await f.Home(owner);
        var night = await f.PrepareNight(owner);
        await owner.ExecuteOriginalOvernightAsync(night, f.Shared.Runtime.Client, () => f.EmitNight(owner));
        if (!harvest)
        {
            CheckInstalledGuard(owner, night);
            return;
        }
        await f.RebindNight(owner, night);
        await f.Farm(owner);
        var op = await f.PrepareHarvest(owner);
        await owner.ExecuteOriginalHarvestAsync(op, f.Shared.Runtime.Client, () => f.EmitHarvest(owner));
        CheckInstalledGuard(owner, op);
    }

    [Fact]
    public async Task InstalledTerminalGuardKeepsProductionReferenceCheck()
    {
        var f = new TerminalOutcomeFixture(approach: true);
        using var host = f.Shared.Runtime;
        await using var owner = await f.Shared.Files.Open();
        var reference = DeclaredTerminalProductionReference(owner, f);
        var op = await AdmitReferencedTerminal(owner, f, reference);
        await owner.ExecuteOriginalTerminalAsync(op, host.Client, () => Task.FromResult(EmitTerminal(f)));
        CheckInstalledGuard(owner, op);
        File.AppendAllText(reference.ManifestPath, " ");
        await Assert.ThrowsAsync<InvalidDataException>(() => RebindTerminal(owner, op, f));
        Assert.Equal(0, host.Handler.Commits);
    }

    [Fact]
    public async Task InstalledControlGuardKeepsOriginalReceipt()
    {
        using var f = new OwnedRouteFixture(prepareSource: SetOwnedSafeDialogue);
        await using var owner = await f.Files.Open();
        var op = (await BuildManagedOperation(f.Runtime, f.Inputs, owner, f.Step))!;
        await owner.ExecuteOriginalControlAsync(op, f.Runtime.Client, () =>
        {
            var (after, receipt) = BuildOwnedControlResult(f, owner);
            Fixture.Save(f.AfterPath, after);
            Fixture.Save(f.ReceiptPath, receipt);
            f.Runtime.Store.Snapshots[after.StateHash] = after;
            return Task.FromResult(new JsonObject { ["execution_path"] = f.ReceiptPath, ["after_snapshot_path"] = f.AfterPath });
        });
        CheckInstalledGuard(owner, op);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstalledSharedSourceGuardChecksBoundReturn(bool product)
    {
        var f = new SharedYieldFixture(product);
        using var host = f.Native.Files.F.Runtime;
        await using var owner = await f.Native.Files.F.Files.Open();
        var op = await f.Admit(owner);
        await owner.ClaimSharedSourceExecutionAsync(op, host.Client);
        var validate = owner.GetType().GetMethod("ValidateSupportingTransition", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<CropTeacherManagedSeedOperation>>(owner);
        var claim = Assert.Single(Directory.GetFiles(op.RuntimeDirectory, "*-native-claim.json"));
        var original = File.ReadAllBytes(claim);
        File.AppendAllText(claim, " ");
        try { Assert.Throws<InvalidDataException>(() => validate(op)); }
        finally { File.WriteAllBytes(claim, original); }
        await f.Native.Build();
        host.Store.Snapshots[f.Native.After.StateHash] = f.Native.After;
        await owner.VerifySharedSourceExecutionAsync(op);
        CheckInstalledGuard(owner, op);
        // Neither half of an installed pair may fall back to an independent admission.
        foreach (var name in new[] { "SharedSourceStart", "SharedSourceReturn" })
        {
            var property = op.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            var bound = property.GetValue(op);
            property.SetValue(op, null);
            try { Assert.Throws<InvalidDataException>(() => validate(op)); }
            finally { property.SetValue(op, bound); }
        }
        validate(op);
    }

    private static string[] TraceGuardHashes(string label, Action check)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".trace.json");
        try
        {
            using (var session = ValidationTraceSession.TryStart(path, label, "test", "1", null, null, 0))
            {
                check();
                session!.Complete(0);
            }
            var rows = JsonNode.Parse(File.ReadAllText(path))!["operations"]!.Deserialize<ValidationTraceOperationRecord[]>()!;
            return rows.Where(row => row.OperationKind is "logical_artifact_hash" or "file_hash")
                .SelectMany(row => Enumerable.Repeat(row.OperationKind + ":" + Assert.Single(row.InputPaths),
                    checked((int)row.InvocationCount))).Order(StringComparer.Ordinal).ToArray();
        }
        finally { File.Delete(path); }
    }

    private static void CheckInstalledGuard(CropTeacherManagedSeedOwner owner, CropTeacherManagedSeedOperation op)
    {
        Assert.Same(op, owner.Pending);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var property = op.GetType().GetProperty("RuntimeArtifactGuard", flags)!;
        var guard = (Action)property.GetValue(op)!;
        var state = owner.GetType().GetMethod("ValidateState", flags)!.CreateDelegate<Action>(owner);
        var validate = owner.GetType().GetMethod("ValidateSupportingTransition", flags)!
            .CreateDelegate<Action<CropTeacherManagedSeedOperation>>(owner);
        var require = owner.GetType().GetMethod("RequireOperation", flags)!
            .CreateDelegate<Action<CropTeacherManagedSeedOperation>>(owner);
        var standalone = TraceGuardHashes("guard", guard);
        var independent = TraceGuardHashes("state", state);
        var transition = TraceGuardHashes("transition", () => validate(op));
        var required = TraceGuardHashes("owner", () => require(op));
        foreach (var kind in new[] { "logical_artifact_hash:", "file_hash:" })
        {
            int Count(string[] rows) => rows.Count(row => row.StartsWith(kind, StringComparison.Ordinal));
            Assert.True(Count(standalone) > 0 && Count(transition) == Count(standalone) &&
                Count(required) == Count(independent) + Count(standalone),
                $"{kind} guard={Count(standalone)}, state={Count(independent)}, transition={Count(transition)}, owner={Count(required)}");
        }
        Assert.Equal(standalone, transition);
        Assert.Equal(independent.Concat(standalone).Order(StringComparer.Ordinal), required);

        property.SetValue(op, (Action)(() => { }));
        Assert.Throws<InvalidDataException>(() => require(op));
        property.SetValue(op, null);
        Assert.Throws<InvalidDataException>(() => validate(op));
        property.SetValue(op, guard);
        require(op);

        var result = Assert.Single(Directory.GetFiles(op.RuntimeDirectory, "*-native-result.json"));
        var bytes = File.ReadAllBytes(result);
        var time = File.GetLastWriteTimeUtc(result);
        try
        {
            var changed = bytes.ToArray();
            changed[0] ^= 1;
            File.WriteAllBytes(result, changed);
            File.SetLastWriteTimeUtc(result, time);
            Assert.ThrowsAny<InvalidDataException>(() => require(op));
            File.Delete(result);
            Assert.Throws<FileNotFoundException>(() => validate(op));
        }
        finally { File.WriteAllBytes(result, bytes); }
        require(op);
    }
}
