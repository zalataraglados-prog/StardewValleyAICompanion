using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Strategy;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.LiveTrainingLoop;
using static StardewAI.Backend.Tests.CropTeacherSeedPurchaseSettlementTests;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPlantingRuntimeTests
{
    [Fact]
    public async Task RepeatedBatchesKeepTheirOwnAuthorityWhileOriginalFramesExpire()
    {
        using var f = new RuntimeFixture();
        var first = await f.Prepare(consumed: 3);
        await f.Observe(first);
        var settled = await first.CompleteAsync(f.Transition);
        var scope = f.Files.ContinueAfterSettlement(settled.Ledger);
        var remaining = f.Files.Batch() with { Tiles = f.Files.Batch().Tiles.Skip(3).ToArray() };
        var step = new CropTeacherRunStep(CropTeacherRunStageKinds.ExecuteCropBatch, scope.TotalDay, scope.CommitmentId,
            "Farm", "FarmHouse", "(O)745", "", 0, remaining.Tiles.Length, remaining, "owned_supply",
            SeedReservationId: f.Files.OwnedSlotOne);
        var second = await f.Prepare(selectedScope: scope, selectedStep: step,
            runtimeDirectory: Path.Combine(f.Options.SnapshotDir, "crop-teacher-seed-planting-0001"));
        await f.Observe(second);
        var final = await second.CompleteAsync(f.Transition);
        Assert.Equal(2, f.Handler.Commits);
        Assert.Equal(2, f.Handler.Settlements);
        Assert.Equal(1, final.Ledger.MaterialReservations.Single(r => r.ReservationId == f.Files.OwnedSlotOne).Quantity);
        Assert.Equal(2, f.Store.Snapshots.Count);
        Assert.DoesNotContain(f.Files.Before.StateHash, f.Store.Snapshots.Keys);
        Assert.Equal(f.Files.After.StateHash, f.Store.LatestSnapshot()!.StateHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrefixUsesLiveLedgerButKeepsItsOriginalAuthority(bool replaceLedger)
    {
        using var f = new RuntimeFixture();
        var runtime = await f.Prepare();
        f.AfterWrite = path =>
        {
            if (!replaceLedger || Path.GetFileName(path) != "prefix-dispatch-01.json") return;
            var other = f.Files.Repository.CommitReservationPortfolio(f.Store.LatestSnapshot()!, new ReservationPortfolioCommitRequest
            {
                StateHash = f.Store.LatestSnapshot()!.StateHash, ExpectedLedgerRevision = f.Marker.Ledger.Revision,
                PortfolioId = "other.batch", SourceDecisionId = "other.decision", GoalId = "earn_money"
            });
            Assert.True(other.Accepted, string.Join(",", other.Errors));
        };
        var receipt = await f.Execute(runtime);
        Assert.Equal(replaceLedger ? 2 : 8, f.NativeRequests);
        Assert.Equal(!replaceLedger, receipt["success"]!.GetValue<bool>());
        Assert.Equal(2, f.Store.Snapshots.Count);
        using var expired = await f.Client.GetAsync(f.Options.BackendUrl +
            "/api/v1/strategy/commitments/latest?stateHash=" + f.Files.Before.StateHash);
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
        if (replaceLedger)
        {
            Assert.Contains("locked queue/authority/prefix", receipt["owned_seed_controller_stop"]!["reason"]!.GetValue<string>());
            Assert.Equal(0, f.Handler.Settlements);
            return;
        }
        var last = JsonNode.Parse(File.ReadAllText(Path.Combine(f.Output, "prefix-dispatch-07.json")))!;
        Assert.Equal(f.Files.Before.StateHash, last["authority_state_hash"]!.GetValue<string>());
        Assert.NotEqual(f.Files.Before.StateHash, last["native_state_hash"]!.GetValue<string>());
        Assert.True(f.Store.Snapshots.ContainsKey(last["native_state_hash"]!.GetValue<string>()));
    }

    [Fact]
    public async Task ManagedPlantingCacheReimportsAcceptedSourceBeforeReadingItsLedger()
    {
        using var f = new RuntimeFixture();
        f.Files.AdvanceSourceWithMarkerOnly();
        f.Options.UseRuntimeTestHarnessExecutor = true;
        using var inputs = new OwnerInputs(f.Files.SourcePath, f.Files.LedgerPath, f.Files.RequestPath);
        using var files = new OwnerFiles(f.Options, f.Client, f.Files.SourcePath, f.Files.LedgerPath, inputs);
        await using var owner = await files.Open();
        var step = CropTeacherRunPlanner.Evaluate(inputs.Plan, inputs.Request, f.Files.Before,
            preparedCommitmentIds: new HashSet<string>(StringComparer.Ordinal) { f.Files.Id }, resourceLedger: f.Files.Ledger);
        Assert.Equal(CropTeacherRunStageKinds.ExecuteCropBatch, step.Stage);
        f.Store.Snapshots.Clear();
        using var missing = await f.Client.GetAsync(f.Options.BackendUrl +
            "/api/v1/strategy/commitments/latest?stateHash=" + f.Files.Before.StateHash);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var sourceBytes = File.ReadAllBytes(f.Files.SourcePath);
        var task = InvokeLive<Task>("BuildCropTeacherOwnedControlQueueAsync", f.Client, f.Options, 1, step,
            inputs.Plan, inputs.Request, owner);
        await task;
        var built = task.GetType().GetProperty("Result")!.GetValue(task)!;
        var build = built.GetType().GetProperty("Build")!.GetValue(built)!;
        var operation = (CropTeacherManagedSeedOperation)built.GetType().GetProperty("Operation")!.GetValue(built)!;
        var queue = ((JsonObject)build.GetType().GetProperty("Queue")!.GetValue(build)!).Deserialize<ActionQueueEnvelope>(JsonOptions)!;
        Assert.Same(owner.Pending, operation);
        Assert.IsType<CropTeacherSeedPlantingRuntime>(build.GetType().GetProperty("SeedPlantingSupport")!.GetValue(build));
        Assert.Equal("pending", queue.Status); Assert.Equal(f.Files.Before.StateHash, queue.StateHash);
        Assert.All(queue.Items, row => Assert.Equal("executor.plant_seed", row.OptionId));
        Assert.Equal("full", build.GetType().GetProperty("SnapshotProfile")!.GetValue(build));
        Assert.True(f.Store.Snapshots.ContainsKey(f.Files.Before.StateHash));
        Assert.Equal(sourceBytes, File.ReadAllBytes(f.Files.SourcePath));
        Assert.Equal(1, f.Handler.Commits); Assert.Equal(0, f.Handler.Settlements); Assert.Equal(0, f.NativeRequests);
    }
}
