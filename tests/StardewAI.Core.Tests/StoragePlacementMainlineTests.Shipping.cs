using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class StoragePlacementMainlineTests
{
    [Theory]
    [InlineData("fits")]
    [InlineData("one_minute_short")]
    [InlineData("detour")]
    [InlineData("lower_rank")]
    [InlineData("ambiguous_rank")]
    [InlineData("changed_stand")]
    [InlineData("has_space")]
    [InlineData("required")]
    [InlineData("deadline")]
    [InlineData("same_slot")]
    [InlineData("explicit")]
    [InlineData("stack_remains")]
    [InlineData("different_goal")]
    public void OnlyPrepareInPlaceWhenTheWholeShipmentStillFits(string scenario)
    {
        var snapshot = TeacherPlacementSnapshot("Farm");
        snapshot.State["farm"] = StorageCraftingMainlineTests.Snapshot().State["farm"];
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var space = scenario == "has_space";
        player["inventory_capacity"]!["value"] = JsonSerializer.SerializeToNode(new
        {
            max_items = 12, occupied_item_stacks = space ? 11 : 12,
            empty_slots = space ? 1 : 0, has_empty_slot = space
        });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var ledger = Ledger(3);
        var options = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            snapshot, [], ledger, prepareStorage: true);
        var placement = Assert.Single(new EventCandidateRanker().Rank(new(), options)
            .Where(c => c.Kind == "place_storage_item"));
        placement.Rank = scenario == "lower_rank" ? 3 : 1;
        if (scenario == "explicit")
            placement.Parameters = placement.Parameters.Where(p => p.Name != "grandpa_storage_support").ToArray();
        if (scenario == "stack_remains")
            placement.Parameters.Single(p => p.Name == "inventory_stack_before").Value = "2";
        if (scenario == "changed_stand")
            placement.ExpectedEffect = "move_to_adjacent=3,1";

        // The chest goes at (2,1) from (1,1). A bin stand due east would require a detour.
        var y = scenario == "detour" ? 1 : 4;
        PolicyEventCandidatePrediction Shipment(int slot, int rank) => new()
        {
            CandidateId = "ship:" + slot, OptionId = "economy.ship_items", Kind = "ship_inventory_item_to_bin",
            TimelineStatus = "ready_now", LocationId = "Farm", Rank = rank, Available = true,
            EstimatedTicks = 1050, QualifiedItemId = "(O)16", ItemId = "16", Quantity = 1, SlotIndex = slot,
            ExpectedEffect = $"shipping_bin_tile=6,{y};route_stand_tile=5,{y}",
            Parameters = [new() { Name = "slot_index", Value = slot.ToString() },
                new() { Name = "route_stand_tile_x", Value = "5" }, new() { Name = "route_stand_tile_y", Value = y.ToString() }]
        };
        var first = Shipment(scenario == "same_slot" ? 4 : 2, scenario is "lower_rank" or "ambiguous_rank" ? 1 : 2);
        var second = Shipment(3, scenario == "lower_rank" ? 2 : 3);
        if (scenario == "deadline") second.ClosesAt = 1500;
        var request = new DailyPlanCompileRequest
        {
            GoalId = scenario == "different_goal" ? "daily.closed_loop" : "goal.economy.earn_money",
            ExecutionMode = "training_singleplayer", UseJointCalendar = true, StateHash = snapshot.StateHash,
            RankedEventCandidates = [placement, first, second],
            PrimaryCandidateIds = [first.CandidateId, second.CandidateId],
            RequiredCandidateIds = scenario == "required" ? [first.CandidateId] : []
        };
        var compiler = new DailyPlanCompiler();
        var baseline = compiler.CompileJointRequest(request, snapshot, 1410, 300, 100);
        var cost = baseline.CandidateAudit.Single(a => a.CandidateId == placement.CandidateId).CandidateMinutes;
        var minutes = 27 + cost - (scenario == "one_minute_short" ? 1 : 0);
        var plan = compiler.CompileJointRequest(request, snapshot, 1410, minutes, 100);
        Assert.Equal(request.PrimaryCandidateIds.OrderBy(id => id, StringComparer.Ordinal), plan.PrimaryCandidateIds);
        if (scenario != "fits")
        {
            var original = compiler.CompileWithPrimaryGoal(request.RankedEventCandidates, snapshot.StateHash, 1410,
                request.RequiredCandidateIds, request.PrimaryCandidateIds, request.GoalId, availableMinutes: minutes, energyBudget: 100);
            if (scenario == "explicit")
            {
                // The scalar plan lacks the grid: only the return leg differs after the shared walk.
                Assert.Equal(JsonSerializer.Serialize(original.Steps.Take(3)), JsonSerializer.Serialize(plan.Steps.Take(3)));
                Assert.Equal(["move_to_tile", "ship_inventory_item_to_bin", "ship_inventory_item_to_bin",
                    "move_to_tile", "place_storage_item"], plan.Steps.Select(s => s.Kind));
                Assert.Equal(original.Steps[3].EstimatedMinutes + GameClockBudgetPolicy.TicksToGameMinutes(7 * 60),
                    plan.Steps[3].EstimatedMinutes);
                Assert.Equal(0, plan.CandidateAudit.Last().RemainingMinutesAfter);
                var shortPlan = compiler.CompileJointRequest(request, snapshot, 1410, minutes - 1, 100);
                Assert.Equal(JsonSerializer.Serialize(plan.Steps.Take(3).Select(s => s.StepId)),
                    JsonSerializer.Serialize(shortPlan.Steps.Select(s => s.StepId)));
                Assert.Contains("aggregate_time_budget_exceeded", shortPlan.CandidateAudit.Last().Reasons);
                return;
            }
            Assert.Equal(JsonSerializer.Serialize(original.Steps), JsonSerializer.Serialize(plan.Steps));
            Assert.Equal(2, plan.Steps.Count(s => s.Kind == "ship_inventory_item_to_bin"));
            return;
        }
        var accepted = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Equal("place_storage_item", accepted.Kind);
        Assert.Contains("in_place_storage_before_shipping_replan", accepted.Reasons);
        Assert.Equal(27, accepted.RemainingMinutesAfter);
        Assert.All(plan.CandidateAudit.Where(a => a.Kind == first.Kind),
            a => Assert.Contains("rolling_horizon_fresh_replan_barrier", a.Reasons));
        var queue = new ActionQueueCompiler().Compile(plan, snapshot, ledger);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.place_storage", Assert.Single(queue.Items).OptionId);
    }
}
