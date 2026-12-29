using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherStorageDepositTests
{
    [Fact]
    public void FullBagUsesWholeStackAndRejectsAnOldPlanWhenAnotherTaskClaimsTheNode()
    {
        var snapshot = Snapshot();
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage" };
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var available = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, [], ledger, prepareStorage: true);
        var transfer = Assert.Single(new EventCandidateRanker().Rank(new(), available)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available));
        Assert.Contains(transfer.Parameters, p => p.Name == "quantity" && p.Value == "40");
        Assert.Contains(transfer.Parameters, p => p.Name == "destination_node_id" && p.Value == "chest:Farm:4,5");
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = snapshot.StateHash, GoalId = "grandpa.maximum_21",
            RankedEventCandidates = [transfer, transfer]
        }, snapshot, 900, 300, 100);
        Assert.Contains("rolling_horizon_fresh_replan_barrier", plan.CandidateAudit[1].Reasons);
        var compiler = new ActionQueueCompiler();
        var item = Assert.Single(compiler.Compile(plan, snapshot, ledger).Items);
        Assert.Equal("pending", item.Status);
        Assert.Equal("executor.transfer_material", item.OptionId);
        Assert.DoesNotContain(item.NormalizedCommand.Parameters, p => p.Name == "grandpa_storage_support");

        ledger.MaterialReservations = [new() { NodeId = "player:1", SlotIndex = 2, QualifiedItemId = "(O)390" }];
        ledger.Revision++;
        var refreshed = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, [], ledger, prepareStorage: true);
        Assert.DoesNotContain(refreshed.Options.SelectMany(o => o.EventCandidates),
            c => c.Kind == "transfer_inventory_item" && c.Available);
        Assert.Equal("blocked", compiler.Compile(plan, snapshot, ledger).Status);
    }

    [Fact]
    public void LockedNearChestDoesNotHideAnAvailableAlternative()
    {
        var available = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            Snapshot("near_locked"), [], new StrategyCommitmentLedger { LedgerId = "storage" }, prepareStorage: true);
        var row = Assert.Single(available.Options.SelectMany(o => o.EventCandidates)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available));
        Assert.Contains(row.Parameters, p => p.Name == "destination_node_id" && p.Value == "chest:Farm:8,5");
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("space")]
    [InlineData("protected")]
    [InlineData("locked")]
    [InlineData("unknown")]
    [InlineData("food")]
    [InlineData("wrong_tag")]
    [InlineData("changed")]
    public void DoesNotAssumeFreeSpaceOrAuthority(string condition)
    {
        var available = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            Snapshot(condition), [], new StrategyCommitmentLedger { LedgerId = "storage" },
            prepareStorage: condition != "disabled");
        Assert.DoesNotContain(available.Options.SelectMany(o => o.EventCandidates),
            c => c.Kind == "transfer_inventory_item" && c.Available);
    }

    private static SnapshotEnvelope Snapshot(string condition = "") =>
        MaterialTransferTestFixture.DepositSnapshot(condition);
}
