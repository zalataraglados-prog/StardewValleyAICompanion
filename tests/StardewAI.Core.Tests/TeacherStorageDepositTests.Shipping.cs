using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherStorageDepositTests
{
    [Theory]
    [InlineData("fits")]
    [InlineData("one_minute_short")]
    [InlineData("same_slot_last")]
    [InlineData("sale_already_frees_space")]
    [InlineData("partial_transfer")]
    [InlineData("wrong_destination")]
    [InlineData("source_changed")]
    [InlineData("deadline")]
    [InlineData("required")]
    [InlineData("different_stand")]
    [InlineData("explicit")]
    [InlineData("day_end")]
    [InlineData("not_first")]
    public void OnlyDepositWhenItAddsCapacityWithoutReplacingAnyShipment(string scenario)
    {
        var snapshot = ShippingSnapshot(scenario == "sale_already_frees_space");
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage" };
        var options = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            snapshot, [], ledger, prepareStorage: true);
        var deposit = Assert.Single(new EventCandidateRanker().Rank(new(), options)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available));
        deposit.Rank = scenario == "not_first" ? 2 : 1;
        void Set(string field, string value) => deposit.Parameters.Single(p => p.Name == field).Value = value;
        if (scenario == "partial_transfer") { deposit.Quantity = 39; Set("quantity", "39"); }
        if (scenario == "source_changed") Set("expected_source_stack", "41");
        if (scenario == "wrong_destination") Set("destination_node_id", "chest:Farm:8,5");
        if (scenario == "different_stand") Set("stand_tile_x", "3");
        if (scenario == "explicit")
            deposit.Parameters = deposit.Parameters.Where(p => p.Name != "grandpa_storage_support").ToArray();

        PolicyEventCandidatePrediction Ship(int slot, string id, int rank) => new()
        {
            CandidateId = "shipment:" + slot, OptionId = "economy.ship_items", Kind = "ship_inventory_item_to_bin",
            TimelineStatus = "ready_now", LocationId = "Farm", Rank = rank, Available = true,
            EstimatedTicks = 1050, QualifiedItemId = "(O)" + id, ItemId = id, Quantity = 1, SlotIndex = slot,
            ExpectedEffect = "shipping_bin_tile=11,6;route_stand_tile=10,6",
            Parameters = [new() { Name = "slot_index", Value = slot.ToString() },
                new() { Name = "route_stand_tile_x", Value = "10" }, new() { Name = "route_stand_tile_y", Value = "6" }]
        };
        var first = Ship(0, "399", scenario == "not_first" ? 1 : 2);
        var last = Ship(scenario == "same_slot_last" ? 2 : 1, "390", 3);
        if (scenario == "deadline") last.ClosesAt = 1500;
        var request = new DailyPlanCompileRequest
        {
            GoalId = "goal.economy.earn_money", ExecutionMode = "training_singleplayer",
            UseJointCalendar = true, StateHash = snapshot.StateHash, RankedEventCandidates = [deposit, first, last],
            PrimaryCandidateIds = [first.CandidateId, last.CandidateId],
            RequiredCandidateIds = scenario == "required" ? [last.CandidateId] : []
        };
        var compiler = new DailyPlanCompiler();
        // 27 minutes for a shared walk and two shipments, 9 for the entire stack of 40.
        var clock = scenario == "day_end" ? 2530 : 1400;
        var budget = scenario == "one_minute_short" ? 35 : 36;
        var plan = compiler.CompileJointRequest(request, snapshot, clock, budget, 100);
        Assert.Equal(request.PrimaryCandidateIds, plan.PrimaryCandidateIds);
        if (scenario != "fits")
        {
            var original = compiler.CompileWithPrimaryGoal(request.RankedEventCandidates, snapshot.StateHash, clock,
                request.RequiredCandidateIds, request.PrimaryCandidateIds, request.GoalId, availableMinutes: budget, energyBudget: 100);
            if (scenario == "explicit")
            {
                // No preparation override: both deliveries still precede the six-tile return walk.
                Assert.Equal(JsonSerializer.Serialize(original.Steps.Take(3)), JsonSerializer.Serialize(plan.Steps));
                Assert.Equal(2, plan.Steps.Count(s => s.Kind == "ship_inventory_item_to_bin"));
                var deferred = plan.CandidateAudit.Single(a => a.CandidateId == deposit.CandidateId);
                Assert.Contains("aggregate_time_budget_exceeded", deferred.Reasons);
                Assert.Equal(18, deferred.CandidateMinutes);
                Assert.Equal(9, deferred.RemainingMinutesAfter);
                var fits = compiler.CompileJointRequest(request, snapshot, clock, 45, 100);
                Assert.Equal(["move_to_tile", "ship_inventory_item_to_bin", "ship_inventory_item_to_bin",
                    "move_to_tile", "transfer_material"], fits.Steps.Select(s => s.Kind));
                Assert.Equal(9, fits.Steps[3].EstimatedMinutes);
                Assert.Equal(0, fits.CandidateAudit.Last().RemainingMinutesAfter);
                return;
            }
            Assert.Equal(JsonSerializer.Serialize(original.Steps), JsonSerializer.Serialize(plan.Steps));
            Assert.Equal(2, plan.Steps.Count(s => s.Kind == "ship_inventory_item_to_bin"));
            return;
        }
        var accepted = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Contains("in_place_deposit_before_shipping_replan", accepted.Reasons);
        Assert.Equal(27, accepted.RemainingMinutesAfter);
        Assert.All(plan.CandidateAudit.Where(a => a.Kind == first.Kind),
            a => Assert.Contains("rolling_horizon_fresh_replan_barrier", a.Reasons));
        var queue = new ActionQueueCompiler();
        var item = Assert.Single(queue.Compile(plan, snapshot, ledger).Items);
        Assert.Equal("executor.transfer_material", item.OptionId);
        Assert.Equal("pending", item.Status);
        Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "quantity" && p.Value == "40");
        ledger.MaterialReservations = [new() { NodeId = "player:1", SlotIndex = 2, QualifiedItemId = "(O)390" }];
        ledger.Revision++;
        Assert.Equal("blocked", queue.Compile(plan, snapshot, ledger).Status);
    }

    private static SnapshotEnvelope ShippingSnapshot(bool emptiesSlot)
    {
        var snapshot = Snapshot();
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        // Two stacks of stone. Moving slot 2 must not consume the shipment in slot 1.
        foreach (var slots in new[] { player["inventory"]!["value"]!,
            farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]! })
        {
            foreach (var slot in slots.AsArray().Where(s => s!["slot_index"]!.GetValue<int>() < 2))
            {
                var first = slot!["slot_index"]!.GetValue<int>() == 0;
                slot["qualified_item_id"] = first ? "(O)399" : "(O)390";
                slot["stack"] = first ? 9 : emptiesSlot ? 1 : 2;
                slot["maximum_stack_size"] = 999;
                slot["runtime_type"] = "StardewValley.Object";
                slot["quality"] = first ? 0 : 2;
            }
        }
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }
}
