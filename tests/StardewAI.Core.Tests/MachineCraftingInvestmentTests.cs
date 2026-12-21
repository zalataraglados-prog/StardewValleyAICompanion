using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class MachineCraftingMainlineTests
{
    private static SnapshotEnvelope Investment(int placed, int inventory, int required,
        params (int Stack, int Minutes, int Net)[] inputs)
    {
        var snapshot = Snapshot(2, true, placedMachineCount: placed);
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var recipe = player["machine_crafting"]!["value"]!["rows"]![0]!;
        var rows = recipe["potential_loadable_inputs"]!.AsArray();
        var template = rows[0]!;
        rows.Clear();
        foreach (var (stack, minutes, net) in inputs)
        {
            var input = template.DeepClone();
            input["slot_index"] = 2 + rows.Count;
            input["quality"] = rows.Count;
            input["stack"] = stack;
            input["unit_sale_price"] = 15;
            var output = input["accepting_contexts"]![0]!["predicted_output"]!;
            output["required_count"] = required;
            output["effective_minutes_until_ready"] = minutes;
            output["sale_price"] = 15 * required + net;
            rows.Add(input);
        }
        recipe["potential_loadable_input_count"] = rows.Count;
        if (inventory > 0)
            player["machine_placement"] = JsonSerializer.SerializeToNode(new { status = "available",
                value = new { rows = new[] { new { qualified_item_id = "(BC)12", stack = inventory } } } });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    private static MachineDemandProjection Demand(SnapshotEnvelope snapshot) =>
        MachineDemandProjectionEvaluator.Evaluate(snapshot,
            snapshot.State["player"].GetProperty("machine_crafting").GetProperty("value").GetProperty("rows")[0]);

    private static void AssertInvestment(SnapshotEnvelope snapshot, bool supported)
    {
        const string goal = "goal.economy.earn_money";
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["farm.establish_supported_machine_capacity"], commitmentLedger: new() { LedgerId = "ledger:machine-support" });
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), available, goal);
        if (!supported) { Assert.Empty(ranked); return; }
        var plan = new DailyPlanCompiler().Compile([Assert.Single(ranked)], snapshot.StateHash, goal);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot, BindCraftSupportIntent(plan, snapshot.StateHash));
        Assert.Equal("pending", queue.Status);
    }

    [Theory]
    [InlineData(0, 200)]
    [InlineData(1, 130)]
    [InlineData(2, 0)]
    public void MixedDurationsCompareReachableSchedules(int placed, int gain)
    {
        var snapshot = Investment(placed, 0, 1, (1, 1500, 200), (2, 800, 65), (1, 1900, 999));
        Assert.Equal(gain, Demand(snapshot).CapacityDeficitProcessingNetValue);
        AssertInvestment(snapshot, gain > 60);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void MissingOrAmbiguousLoadSizeCannotFundInvestment(int other)
    {
        var snapshot = Investment(0, 0, 5, (70, 120, 75));
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var contexts = player["machine_crafting"]!["value"]!["rows"]![0]!["potential_loadable_inputs"]![0]!["accepting_contexts"]!.AsArray();
        if (other == 0) contexts[0]!["predicted_output"]!.AsObject().Remove("required_count");
        else
        {
            contexts.Add(contexts[0]!.DeepClone());
            contexts[1]!["predicted_output"]!["required_count"] = other;
        }
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        Assert.Equal(0, Demand(snapshot).RequiredAdditionalMachineCount);
        AssertInvestment(snapshot, false);
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(5, 1)]
    [InlineData(11, 2)]
    public void FutureHarvestUsesBatchSizeButCannotUnderwriteCurrentProfit(int units, int batches)
    {
        var snapshot = Investment(0, 0, 5, (1, 120, 75));
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        farm["crops"]!["value"] = JsonSerializer.SerializeToNode(new[] { new {
            harvest_item_id = "262", harvest_item_qualified_id = "(O)262", harvest_min_stack = units,
            days_until_next_harvest_if_watered = 1, regrow_days = 2 } });
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var demand = Demand(snapshot);
        Assert.Equal(units, demand.NextArrivalUnits);
        Assert.Equal(batches, demand.ArrivalWaveCapacityDeficitUnits);
        AssertInvestment(snapshot, false);
    }

    [Theory]
    [InlineData(15, 0)]
    [InlineData(65, 0)]
    [InlineData(69, 0)]
    [InlineData(70, 1)]
    public void MachineFleetCountsCompleteLoads(int units, int extra)
    {
        var snapshot = Investment(1, 0, 5, (units, 120, 75));
        var demand = Demand(snapshot);
        Assert.Equal(extra, demand.RequiredAdditionalMachineCount);
        Assert.Equal(units / 5 * 75, demand.BacklogProcessingNetValue);
        AssertInvestment(snapshot, extra > 0);
    }

    [Fact]
    public void SeparateInputSlotsCannotPoolIncompleteLoads()
    {
        var snapshot = Investment(0, 0, 5, (4, 120, 75), (3, 120, 75));
        Assert.Equal(0, Demand(snapshot).RequiredAdditionalMachineCount);
        AssertInvestment(snapshot, false);
    }

    [Theory]
    [InlineData(1000, 0, 0, 40, 40, false)]
    [InlineData(700, 0, 0, 40, 40, true)]
    [InlineData(1000, 1, 0, 200, 20, false)]
    [InlineData(1000, 0, 1, 20, 200, false)]
    [InlineData(1000, 1, 0, 200, 80, true)]
    [InlineData(4000, 0, 0, 200, 200, false)]
    public void MachineSupportPricesOneAdditionalMachine(int minutes, int placed, int inventory,
        int first, int second, bool supported)
    {
        var snapshot = Investment(placed, inventory, 1, (1, minutes, first), (1, minutes, second));
        Assert.Equal(first + second, Demand(snapshot).BacklogProcessingNetValue);
        AssertInvestment(snapshot, supported);
    }
}
