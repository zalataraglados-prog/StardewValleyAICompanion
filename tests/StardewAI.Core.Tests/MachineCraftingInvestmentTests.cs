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
            input["sell_to_store_price"] = 15;
            var output = input["accepting_contexts"]![0]!["predicted_output"]!;
            output["required_count"] = required;
            output["effective_minutes_until_ready"] = minutes;
            output["sale_price"] = 15 * required + net;
            output["sell_to_store_price"] = 15 * required + net;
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

    private static SnapshotEnvelope StoreQuote(int? material, int? ingredient, int? product, bool kiln = false)
    {
        var snapshot = kiln ? Investment(0, 0, 10, (230, 30, 20)) : Investment(0, 0, 5, (5, 120, 75));
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var recipe = player["machine_crafting"]!["value"]!["rows"]![0]!;
        var materials = recipe["ingredient_rows"]!.AsArray();
        if (kiln)
        {
            materials[0]!["required_count"] = 20;
            var wood = materials[0]!["reverse_slot_consumption_plan"]![0]!;
            wood["amount"] = 20;
            wood["unit_sale_price"] = 10;
            wood["total_sale_value"] = 200;
            materials.Add(JsonNode.Parse("""
                {"requirement_id_or_category":"334","required_count":2,"satisfied":true,"reverse_slot_consumption_plan":[
                {"slot_index":1,"qualified_item_id":"(O)334","amount":2,"unit_sale_price":120,"total_sale_value":240,"sell_to_store_price":60}]}
                """));
        }
        materials[0]!["reverse_slot_consumption_plan"]![0]!["sell_to_store_price"] = material;
        var input = recipe["potential_loadable_inputs"]![0]!;
        var output = input["accepting_contexts"]![0]!["predicted_output"]!;
        if (kiln)
        {
            input["unit_sale_price"] = 10;
            output["sale_price"] = 120;
        }
        input["sell_to_store_price"] = ingredient;
        output["sell_to_store_price"] = product;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    [Theory]
    [InlineData(2, 15, 150, true)]
    [InlineData(3, 15, 150, false)]
    [InlineData(2, 20, 150, false)]
    [InlineData(2, 15, 135, false)]
    [InlineData(null, 15, 150, false)]
    [InlineData(2, null, 150, false)]
    [InlineData(2, 15, null, false)]
    public void MoneySupportNeedsThreeNativeSaleQuotes(int? cost, int? input, int? output, bool supported)
    {
        var snapshot = StoreQuote(cost, input, output);
        Assert.Equal(75, Demand(snapshot).BacklogProcessingNetValue);
        AssertInvestment(snapshot, supported);
    }

    [Fact]
    public void CraftSupportRechecksStoreIncrementEvenIfLegacyPriceIsUnchanged()
    {
        const string goal = "goal.economy.earn_money";
        var original = StoreQuote(2, 15, 150);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(original,
            ["farm.establish_supported_machine_capacity"], commitmentLedger: new() { LedgerId = "ledger:machine-support" });
        var ranked = Assert.Single(new EventCandidateRanker().Rank(new BaselineTrainingReport(), available, goal));
        Assert.Equal("15", Parameter(ranked.Parameters, "goal_support_net_benefit"));
        var fresh = StoreQuote(2, 15, 135);
        var plan = new DailyPlanCompiler().Compile([ranked], fresh.StateHash, goal);
        var queue = new ActionQueueCompiler().Compile(plan, fresh, BindCraftSupportIntent(plan, fresh.StateHash));
        Assert.Contains("craft_machine_item_goal_support_projection_drifted", queue.Items.SelectMany(i => i.BlockingReasons));
    }

    [Theory]
    [InlineData("native_consumption_plan", true)]
    [InlineData("reverse_slot_consumption_plan", false)]
    public void StoreMaterialsUseTheActualSplitAndRejectShortPlans(string key, bool workbench)
    {
        var row = JsonNode.Parse("""
            {"required_count":3,"items":[{"amount":1,"sell_to_store_price":5},{"amount":2,"sell_to_store_price":8}]}
            """)!;
        row[key] = row["items"]!.DeepClone();
        MachineCraftMaterialOpportunityCost Reprice() => MachineCraftMaterialOpportunityCostProjection.Evaluate(
            JsonSerializer.SerializeToElement(new[] { row }), workbench, useStorePrices: true);
        Assert.Equal(21, Reprice().TotalSaleValue);
        row[key]![1]!["amount"] = 1;
        Assert.Equal("incomplete_consumption_plan_quantity", Reprice().Status);
    }

    [Fact]
    public void CharcoalQuoteDoesNotFinanceKiln()
    {
        var snapshot = StoreQuote(2, 2, 15, kiln: true);
        Assert.Equal(460, Demand(snapshot).BacklogProcessingNetValue);
        var ingredients = snapshot.State["player"].GetProperty("machine_crafting").GetProperty("value")
            .GetProperty("rows")[0].GetProperty("ingredient_rows");
        var cost = MachineCraftMaterialOpportunityCostProjection.Evaluate(ingredients, false, useStorePrices: true);
        Assert.Equal(160, cost.TotalSaleValue);
        Assert.Equal(-275, Demand(snapshot).StoreValue.BacklogNetValue - cost.TotalSaleValue);
        Assert.Equal(0, Demand(snapshot).StoreValue.CapacityDeficitNetValue);
        AssertInvestment(snapshot, false);
    }

    private static MachineDemandProjection Demand(SnapshotEnvelope snapshot) =>
        MachineDemandProjectionEvaluator.Evaluate(snapshot,
            snapshot.State["player"].GetProperty("machine_crafting").GetProperty("value").GetProperty("rows")[0]);

    [Theory]
    [InlineData(1, 2, false, 29, 375, "production_capacity_requirement")]
    [InlineData(5, 2, false, 25, 375, "production_capacity_requirement")]
    [InlineData(30, 2, false, 0, 0, "no_proven_current_requirement")]
    [InlineData(30, 0, false, 0, 0, "collection_path_requirement")]
    [InlineData(30, 2, true, 0, 0, "priority_task_requirement")]
    public void NetLoadableStockDoesNotEraseIndependentDemand(int held, int crafted, bool task,
        int free, int gross, string demandClass)
    {
        var s = Snapshot(crafted, true, potentialInputs: 30, includeQuest: task, processMinutes: 120);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var recipe = player["machine_crafting"]!["value"]!["rows"]![0]!;
        recipe["potential_loadable_input_count"] = 1;
        var input = recipe["potential_loadable_inputs"]![0]!;
        input["sell_to_store_price"] = 15;
        input["accepting_contexts"]![0]!["predicted_output"]!["required_count"] = 5;
        input["accepting_contexts"]![0]!["predicted_output"]!["sell_to_store_price"] = 150;
        var source = new { slot_index = 2, qualified_item_id = "(O)262", stack = 30, quality = 0 };
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!.AsArray()
            .Add(JsonSerializer.SerializeToNode(source));
        player["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(source));
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var ledger = MaterialLedger(1, StrategyCommitmentStatuses.Active, "player:123", 2, "(O)262", held);
        var demand = MachineDemandProjectionEvaluator.Evaluate(s, JsonSerializer.SerializeToElement(recipe), ledger);
        Assert.Equal(free, demand.BacklogInputUnits);
        if (free == 0) Assert.Equal("complete_current_inputs_reserved", demand.HorizonStatus);
        Assert.Equal(gross, demand.StoreValue.CapacityDeficitNetValue);
        Assert.Equal(demandClass, demand.DemandClass);
    }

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

    private static SnapshotEnvelope UntilHarvest(SnapshotEnvelope s, int clock, int days, int busy = 0,
        int arrivalUnits = 4, string harvest = "262")
    {
        var time = JsonSerializer.SerializeToNode(s.State["time"])!;
        time["time"]!["value"] = clock;
        s.State["time"] = JsonSerializer.SerializeToElement(time);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        farm["crops"]!["value"] = JsonSerializer.SerializeToNode(new[] { new {
            harvest_item_id = harvest, harvest_item_qualified_id = "(O)" + harvest, harvest_min_stack = arrivalUnits,
            days_until_next_harvest_if_watered = days, regrow_days = 2 } });
        if (busy > 0)
            farm["machines"]!["value"]![0]!["minutes_until_ready"] = busy;
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 225)]
    [InlineData(true, true, 0)]
    public void ManualCapacityUsesOnlyAnUnambiguousClock(bool original, bool alias, int gain)
    {
        var s = UntilHarvest(Investment(0, 0, 5, (30, 120, 75)), 600, 1);
        var time = JsonSerializer.SerializeToNode(s.State["time"])!;
        if (alias)
        {
            time["time_of_day"] = time["time"]!.DeepClone();
            time["time_of_day"]!["value"] = 2030;
        }
        if (!original) time["time"]!["status"] = "blocked";
        s.State["time"] = JsonSerializer.SerializeToElement(time);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var demand = Demand(s);
        Assert.Equal(450, demand.BacklogProcessingNetValue);
        Assert.Equal(gain, demand.StoreValue.CapacityDeficitNetValue);
        if (gain == 0) Assert.Equal("incomplete_machine_clock", demand.StoreValue.Status);
    }

    [Theory]
    [InlineData(2030, 1, 120, 730, 3)]
    [InlineData(2030, 1, 730, 730, 1)]
    [InlineData(2030, 1, 731, 730, 0)]
    [InlineData(2030, 2, 120, 2330, 13)]
    [InlineData(2030, 2, 730, 2330, 3)]
    [InlineData(600, 1, 120, 1600, 10)]
    [InlineData(2550, 1, 10, 410, 1)]
    [InlineData(2600, 1, 10, 400, 0)]
    public void MachineClockRunsOvernightButManualStartsWaitForMorning(
        int clock, int days, int duration, int window, int loads)
    {
        var demand = Demand(UntilHarvest(Investment(0, 0, 5, (100, duration, 75)), clock, days));
        Assert.Equal(window, demand.MinutesUntilNextArrival);
        Assert.Equal(20 * 75, demand.BacklogProcessingNetValue);
        Assert.Equal(loads * 75, demand.StoreValue.CapacityDeficitNetValue);
        Assert.Equal(loads * 75, demand.CapacityDeficitProcessingNetValue);
    }

    [Theory]
    [InlineData(0, 0, 0, 3)]
    [InlineData(0, 1, 0, 1)]
    [InlineData(1, 0, 0, 1)]
    [InlineData(1, 0, 120, 2)]
    [InlineData(1, 0, 330, 3)]
    [InlineData(1, 0, 400, 3)]
    public void PriorCapacityUsesTheSameReloadBoundary(int placed, int owned, int busy, int added)
    {
        var demand = Demand(UntilHarvest(Investment(placed, owned, 5, (20, 120, 75)), 2030, 1, busy));
        Assert.Equal(added * 75, demand.StoreValue.CapacityDeficitNetValue);
    }

    [Theory]
    [InlineData(0, 0, 275)]
    [InlineData(1, 0, 200)]
    [InlineData(1, 350, 275)]
    public void MixedCyclesCanFinishButNotReloadAtNight(int placed, int busy, int gain)
    {
        // Start the short load before the long one, even though the latter pays more.
        var demand = Demand(UntilHarvest(Investment(placed, 0, 1, (2, 360, 200), (1, 80, 75)), 2030, 1, busy));
        Assert.Equal(gain, demand.StoreValue.CapacityDeficitNetValue);
    }

    [Theory]
    [InlineData(0, 0, 0, 1, 550)]
    [InlineData(1, 0, 0, 0, 0)]
    [InlineData(0, 1, 0, 0, 0)]
    [InlineData(1, 0, 1, 1, 75)]
    public void MixedBacklogPacksActualDurations(int placed, int owned, int busy, int needed, int gain)
    {
        var s = Investment(placed, owned, 1, (2, 700, 200), (2, 100, 75));
        var demand = Demand(UntilHarvest(s, 600, 1, busy, arrivalUnits: 1));
        Assert.Equal(needed, demand.RequiredAdditionalMachineCount);
        Assert.Equal(gain, demand.StoreValue.CapacityDeficitNetValue);
        Assert.Equal(needed > 0 && busy == 0, demand.BuildWindowOpen);
    }

    [Theory]
    [InlineData(2320, false)]
    [InlineData(2330, true)]
    public void MixedLatestStartAllowsShortBatchBeforeLastLongLoad(int clock, bool open)
    {
        var demand = Demand(UntilHarvest(Investment(0, 0, 1, (1, 360, 200), (1, 80, 75)), clock, 1));
        Assert.Equal(1, demand.RequiredAdditionalMachineCount);
        Assert.Equal(490, demand.LatestBuildLeadMinutes);
        Assert.Equal(open, demand.BuildWindowOpen);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void FutureMixedHarvestUsesItsOwnRecipesButCannotFundToday(int placed, int additional)
    {
        var s = Snapshot(2, true, potentialInputs: 0, placedMachineCount: placed);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var recipes = new[] { (id: "262", duration: 700), (id: "304", duration: 100) };
        farm["crops"]!["value"] = JsonSerializer.SerializeToNode(recipes.Select(row => new {
            harvest_item_id = row.id, harvest_item_qualified_id = "(O)" + row.id, harvest_min_stack = 2,
            days_until_next_harvest_if_watered = 1, regrow_days = 1 }));
        var machine = player["machine_crafting"]!["value"]!["rows"]![0]!["output_machine_data"]!;
        machine["output_rules"] = JsonSerializer.SerializeToNode(recipes.Select(row => new {
            minutes_until_ready = row.duration, output_item = new { item_id = "346" },
            triggers = new[] { new { trigger = "ItemPlacedInMachine", required_item_id = "(O)" + row.id,
                required_count = 1 } } }));
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var demand = Demand(s);
        Assert.Equal(0, demand.BacklogInputUnits);
        Assert.Equal(placed * 4, demand.CapacityBetweenArrivalWaves);
        Assert.Equal(additional, demand.RequiredAdditionalMachineCount);
        Assert.Equal(0, demand.StoreValue.CapacityDeficitNetValue);
        AssertInvestment(s, false);
    }

    [Theory]
    [InlineData(0, 2, 725)]
    [InlineData(1, 1, 175)]
    [InlineData(2, 0, 0)]
    public void TwoDayMixedLoadsSeparateFleetNeedFromOneMachineReturn(int placed, int required, int gain)
    {
        var s = Investment(placed, 0, 1, (30, 120, 75), (1, 1750, 175), (1, 2250, 275));
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var inputs = player["machine_crafting"]!["value"]!["rows"]![0]!["potential_loadable_inputs"]!;
        foreach (var (index, id, count, cost, price) in new[] {
            (0, "433", 5, 15, 150), (1, "262", 1, 25, 200), (2, "304", 1, 25, 300) })
        {
            var input = inputs[index]!;
            input["item_id"] = id;
            input["qualified_item_id"] = "(O)" + id;
            input["sell_to_store_price"] = cost;
            input["unit_sale_price"] = cost;
            var output = input["accepting_contexts"]![0]!["predicted_output"]!;
            output["required_count"] = count;
            output["sell_to_store_price"] = price;
            output["sale_price"] = price;
        }
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        var demand = Demand(UntilHarvest(s, 600, 2, harvest: "433"));
        Assert.Equal(0, demand.ArrivalWaveCapacityDeficitUnits);
        Assert.Equal(required, demand.RequiredAdditionalMachineCount);
        Assert.Equal(gain, demand.StoreValue.CapacityDeficitNetValue);
    }

    [Fact]
    public void FastLoadCannotSubsidizeTimeForSlowLoad()
    {
        var demand = Demand(Investment(1, 0, 1, (1, 1100, 200), (1, 600, 75)));
        Assert.Equal(1, demand.CapacityBeforeNextArrival);
        Assert.Equal(1, demand.RequiredAdditionalMachineCount);
        Assert.Equal(75, demand.StoreValue.CapacityDeficitNetValue);
    }

    [Fact]
    public void MixedOversizeInputsDoNotInventCapacity()
    {
        var demand = Demand(Investment(0, 0, 1, (30, 100, 200), (3, 120, 75)));
        Assert.Equal("incomplete_mixed_cycle_schedule", demand.HorizonStatus);
        Assert.False(demand.ProductionCapacityRequired);
        Assert.Equal(0, demand.StoreValue.CapacityDeficitNetValue);
    }

    [Fact]
    public void LongOnlyInputIsNotEvidenceOfAnAdequateFleet()
    {
        var s = UntilHarvest(Investment(0, 0, 5, (5, 1750, 175)), 600, 1, arrivalUnits: 1);
        var demand = Demand(s);
        Assert.Equal(0, demand.CapacityBeforeNextArrival);
        Assert.Equal("deferred_unfinishable_cycles_before_arrival", demand.TimingStatus);
        Assert.Equal(0, demand.StoreValue.CapacityDeficitNetValue);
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
    [InlineData(50, 0)]
    [InlineData(54, 0)]
    [InlineData(55, 1)]
    [InlineData(65, 1)]
    [InlineData(69, 1)]
    [InlineData(70, 1)]
    public void MachineFleetCountsCompleteLoads(int units, int extra)
    {
        var snapshot = Investment(1, 0, 5, (units, 120, 75));
        var demand = Demand(snapshot);
        Assert.Equal(10, demand.CapacityBeforeNextArrival);
        Assert.Equal(extra, demand.RequiredAdditionalMachineCount);
        Assert.Equal(units / 5 * 75, demand.BacklogProcessingNetValue);
        AssertInvestment(snapshot, extra > 0);
    }

    [Theory]
    [InlineData(600, 710, 5, 5, 890, false)]
    [InlineData(600, 720, 4, 6, 1010, false)]
    [InlineData(1440, 200, 4, 6, 1010, false)]
    [InlineData(1450, 190, 4, 6, 1010, true)]
    public void BusyFleetAndLatestStartUseTheSameManualCapacity(
        int clock, int busy, int capacity, int deficit, int lead, bool open)
    {
        var demand = Demand(UntilHarvest(Investment(1, 0, 5, (50, 120, 75)), clock, 1, busy));
        Assert.Equal(capacity, demand.CapacityBeforeNextArrival);
        Assert.Equal(deficit, demand.CapacityDeficitUnits);
        Assert.Equal(deficit * 75, demand.StoreValue.CapacityDeficitNetValue);
        Assert.Equal(lead, demand.LatestBuildLeadMinutes);
        Assert.Equal(open, demand.BuildWindowOpen);
    }

    [Theory]
    [InlineData(0, 5, 1, 0, 0)]
    [InlineData(0, 5, 0, 1, 0)]
    [InlineData(0, 125, 1, 0, 1)]
    [InlineData(0, 125, 1, 1, 0)]
    [InlineData(0, 125, 0, 0, 2)]
    [InlineData(2320, 125, 1, 0, 1)]
    public void RecurringWaveUsesMorningStartsAndResidualBusyTime(
        int busy, int units, int placed, int owned, int required)
    {
        var demand = Demand(UntilHarvest(Investment(placed, owned, 5, (1, 120, 75)), 600, 1, busy, units));
        var capacity = placed == 0 ? 0 : busy == 0 ? 20 : 14;
        Assert.Equal(capacity, demand.CapacityBetweenArrivalWaves);
        Assert.Equal(Math.Max(0, units / 5 - capacity), demand.ArrivalWaveCapacityDeficitUnits);
        Assert.Equal(required, demand.RequiredAdditionalMachineCount);
        Assert.Equal(0, demand.StoreValue.CapacityDeficitNetValue);
        Assert.False(demand.BuildWindowOpen);
    }

    [Theory]
    [InlineData(2450, false)]
    [InlineData(2500, true)]
    public void MorningOnlyDemandHasAnAwakePreparationWindow(int clock, bool open)
    {
        var demand = Demand(UntilHarvest(Investment(0, 0, 5, (1, 120, 75)), clock, 1, arrivalUnits: 5));
        Assert.Equal(1, demand.RequiredAdditionalMachineCount);
        Assert.Equal(0, demand.LatestBuildLeadMinutes);
        Assert.Equal(open, demand.BuildWindowOpen);
        Assert.Equal(0, demand.StoreValue.CapacityDeficitNetValue);
    }

    [Theory]
    [InlineData(600, 1, 0, 1, 0)]
    [InlineData(1450, 1, 0, 1, 0)]
    [InlineData(1450, 2, 0, 0, 1)]
    public void InventoryMachinesCoverCurrentLoadsOnlyOnce(int clock, int days, int placed, int owned, int extra)
    {
        var demand = Demand(UntilHarvest(Investment(placed, owned, 5, (30, 120, 75)), clock, days));
        Assert.Equal(extra, demand.RequiredAdditionalMachineCount);
        Assert.False(demand.BuildWindowOpen);
    }

    [Theory]
    [InlineData(1440, false)]
    [InlineData(1450, true)]
    public void MultidayDeadlineWaitsForTheLastUsefulFirstDayStart(int clock, bool open)
    {
        // Six starts today, another ten tomorrow. A 17th batch cannot fit.
        var demand = Demand(UntilHarvest(Investment(0, 0, 5, (80, 120, 75)), clock, 2));
        Assert.Equal(1, demand.RequiredAdditionalMachineCount);
        Assert.Equal(2610, demand.LatestBuildLeadMinutes);
        Assert.Equal(open, demand.BuildWindowOpen);
        Assert.Equal(16 * 75, demand.StoreValue.CapacityDeficitNetValue);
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
