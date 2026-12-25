using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class MachineInvestmentTests
{
    private StrategyCommitmentLedger ReadCycle(SnapshotEnvelope frame) =>
        new FileStrategyCommitmentRepository(root.FullName).Get(frame);

    private MachineSupportIntent Observe(SnapshotEnvelope frame) =>
        Assert.Single(ReadCycle(frame).MachineSupportIntents);

    private void VerifyCollection(SnapshotEnvelope frame)
    {
        var ledger = ReadCycle(frame);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(frame,
            ["farm.collect_machine_outputs"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), available, Goal);
        var plan = new DailyPlanCompiler().Compile(ranked, frame.StateHash, Goal);
        var queue = new ActionQueueCompiler().Compile(plan, frame, ledger);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.collect_machine_output", item.OptionId);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, frame.StateHash, frame).Ready);
        Assert.Equal(ledger.Revision, ReadCycle(frame).Revision);
    }

    private void StartBatches(int batches)
    {
        BindKeg(Placed(1500, -1, false));
        for (var i = 0; i < batches; i++)
        {
            var clock = 1500 + i * 200;
            var beans = 30 - i * 5;
            var start = CoffeeCycle(clock, beans, null, i);
            var ledger = ReadCycle(start);
            Assert.Equal(75 * i, Assert.Single(ledger.MachineSupportIntents).ProcessedInputValue);
            CheckReload(start, ledger, "farm.load_supported_machine_input", true);
            Observe(CoffeeCycle(clock, beans - 5, 120, i));
            if (i + 1 < batches) VerifyCollection(CoffeeCycle(clock + 200, beans - 5, 0, i));
        }
    }

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(2, 3, true)]
    [InlineData(1, 2, true)]
    [InlineData(2, 2, false)]
    [InlineData(1, 1, false)]
    [InlineData(0, 0, false)]
    [InlineData(0, 2, false)]
    public void CreditUsesTheInventoryBeforeCollectionNotBeforeLoading(int before, int after, bool confirmed)
    {
        StartBatches(2);
        Observe(CoffeeCycle(1710, 20, 110, before));
        VerifyCollection(CoffeeCycle(1900, 20, 0, before));
        var collected = CoffeeCycle(1900, 20, null, after);
        var result = ReadCycle(collected);
        Assert.Equal(confirmed ? 150 : 75, Assert.Single(result.MachineSupportIntents).ProcessedInputValue);
        Assert.Equal(result.Revision, ReadCycle(collected).Revision);
        CheckReload(collected, result, "farm.establish_supported_machine_capacity", confirmed);
    }

    [Theory]
    [InlineData("unobserved")]
    [InlineData("wrong-output")]
    [InlineData("quality")]
    [InlineData("quantity")]
    [InlineData("different-tile")]
    [InlineData("duplicate-machine")]
    [InlineData("unreadable")]
    [InlineData("unreadable-machine")]
    [InlineData("unreadable-position")]
    [InlineData("wrong-input")]
    [InlineData("premature")]
    [InlineData("wrong-after-quality")]
    [InlineData("other-location")]
    public void CollectionMustMatchTheBoundProductAndVisibleInventory(string mismatch)
    {
        StartBatches(1);
        var ready = CoffeeCycle(mismatch == "premature" ? 1650 : 1700, 25, 0, 0);
        var farm = JsonSerializer.SerializeToNode(ready.State["farm"])!;
        var machines = farm["machines"]!["value"]!.AsArray();
        var held = machines[0]!["held_item"]!;
        if (mismatch == "wrong-output") held["qualified_item_id"] = "(O)346";
        if (mismatch == "quality") held["quality"] = 1;
        if (mismatch == "quantity") held["stack"] = 2;
        if (mismatch == "different-tile") machines[0]!["tile_x"] = 65;
        if (mismatch == "duplicate-machine") machines.Add(machines[0]!.DeepClone());
        if (mismatch == "unreadable-machine") farm["machines"]!["status"] = "blocked";
        if (mismatch == "wrong-input")
            machines[0]!["last_input_item"] = JsonSerializer.SerializeToNode(new { qualified_item_id = "(O)262", quality = 0 });
        ready.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var player = JsonSerializer.SerializeToNode(ready.State["player"])!;
        if (mismatch == "unreadable") player["inventory"]!["status"] = "blocked";
        if (mismatch == "unreadable-position") player["tile_x"]!["status"] = "blocked";
        if (mismatch == "other-location") player["location_id"]!["value"] = "Town";
        ready.State["player"] = JsonSerializer.SerializeToElement(player);
        ready.StateHash = SnapshotHash.ComputeStateHash(ready.State);
        if (mismatch != "unobserved") Observe(ready);
        var idle = CoffeeCycle(1700, 25, null, 1);
        if (mismatch == "wrong-after-quality")
        {
            var after = JsonSerializer.SerializeToNode(idle.State["player"])!;
            after["inventory"]!["value"]![1]!["quality"] = 2;
            idle.State["player"] = JsonSerializer.SerializeToElement(after);
            idle.StateHash = SnapshotHash.ComputeStateHash(idle.State);
        }
        var result = ReadCycle(idle);
        Assert.Equal(0, Assert.Single(result.MachineSupportIntents).ProcessedInputValue);
        CheckReload(idle, result, "farm.load_supported_machine_input", false);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void RepeatedReadyUsesLastVisibleStackBeforeCollection(int count, bool credited)
    {
        StartBatches(1);
        VerifyCollection(CoffeeCycle(1700, 25, 0, 0));
        VerifyCollection(CoffeeCycle(1710, 25, 0, 1));
        var after = CoffeeCycle(1710, 25, null, count);
        var result = Observe(after);
        Assert.Equal(credited ? 75 : 0, result.ProcessedInputValue);
        Assert.Equal(result.Revision, Observe(after).Revision);
    }

    private static SnapshotEnvelope Morning(int time, bool ready, int inventory)
    {
        var s = CoffeeCycle(time, 0, ready ? 0 : null, inventory);
        var calendar = JsonSerializer.SerializeToNode(s.State["time"])!;
        calendar["total_days"]!["value"] = 1;
        s.State["time"] = JsonSerializer.SerializeToElement(calendar);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }

    [Theory]
    [InlineData(600, 600, 6, true)]
    [InlineData(600, 610, 6, true)]
    [InlineData(600, 610, 5, false)]
    [InlineData(610, 610, 6, false)]
    [InlineData(0, 600, 6, false)]
    public void DeadlineStopsNewLoadsNotSettlementOfProvenOutput(int ready, int collection, int inventory, bool confirmed)
    {
        StartBatches(6);
        if (ready > 0) VerifyCollection(Morning(ready, true, 5));
        var idle = Morning(collection, false, inventory);
        var intent = Observe(idle);
        Assert.Equal(confirmed ? 450 : 375, intent.ProcessedInputValue);
        Assert.Equal(confirmed ? StrategyCommitmentStatuses.Completed : StrategyCommitmentStatuses.Cancelled, intent.Status);
        Assert.Equal(1600L, intent.InvestmentEndMinute);
        Assert.Equal(intent.Revision, Observe(idle).Revision);
        CheckReload(idle, ReadCycle(idle), "farm.load_supported_machine_input", false);
    }
}
