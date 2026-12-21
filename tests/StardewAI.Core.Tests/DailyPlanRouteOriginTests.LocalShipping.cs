using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanRouteOriginTests
{
    private static (SnapshotEnvelope World, DailyPlanCompileRequest Request) ShippingPair(
        int distance = 1, int stack = 8, string grid = "available")
    {
        var world = World(startX: 0, gridStatus: grid);
        var player = JsonSerializer.SerializeToNode(world.State["player"])!;
        player["inventory_capacity"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new { empty_slots = 2, has_empty_slot = true } });
        player["inventory"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new[] { new { slot_index = 4, qualified_item_id = "(O)16", stack } } });
        world.State["player"] = JsonSerializer.SerializeToElement(player);
        var ship = DailyPlanJointCalendarTests.Work("ship", 2, 30);
        ship.Kind = "ship_inventory_item_to_bin";
        ship.OptionId = "economy.ship_items";
        ship.Available = ship.CanShip = true;
        ship.SlotIndex = 4;
        ship.QualifiedItemId = "(O)16";
        ship.ItemId = "16";
        ship.Quantity = 1;
        ship.UnitPrice = 40;
        ship.AvailableStack = stack;
        ship.EnergyCost = 0;
        ship.TileX = 20;
        ship.TileY = 1;
        ship.ExpectedEffect = "shipping_bin_tile=21,1;route_stand_tile=20,1";
        ship.Parameters =
        [
            new() { Name = "slot_index", Value = "4" }, new() { Name = "available_stack", Value = stack.ToString() },
            new() { Name = "route_stand_tile_x", Value = "20" }, new() { Name = "route_stand_tile_y", Value = "1" },
            new() { Name = "grandpa_direction_id", Value = "earn_money" },
            new() { Name = "grandpa_binding_rule_id", Value = "grandpa.direct.earn_money" },
            new() { Name = "grandpa_source_state_hash", Value = "world" }
        ];
        var clear = DailyPlanJointCalendarTests.Work("clear", 1, 6);
        clear.Kind = "clear_obstacle_tile";
        clear.OptionId = "executor.clear_obstacle";
        clear.Available = true;
        clear.TileX = distance;
        clear.TileY = 2;
        clear.ExpectedEffect = $"move_to_adjacent={distance},1;max_tool_swings=2";
        clear.Parameters =
        [
            new() { Name = "route_distance_tiles", Value = distance.ToString() },
            new() { Name = "stand_tile_x", Value = distance.ToString() },
            new() { Name = "stand_tile_y", Value = "1" }
        ];
        return (world, new() { StateHash = "world", UseJointCalendar = true, GoalId = "goal.economy.earn_money",
            CompareLocalWorkBeforeShipping = true, RankedEventCandidates = [clear, ship], PrimaryCandidateIds = ["ship"] });
    }

    private static SmallModelPlanEnvelope SchedulePair(SnapshotEnvelope world, DailyPlanCompileRequest request) =>
        new DailyPlanCompiler().CompileJointRequest(request, world, 900, request.PlanDayClose ? 780 : 400, 50);

    [Theory]
    [InlineData(1, true)]
    [InlineData(21, false)]
    public void AutonomousShippingRetainsProvenReversalButDoesNotFillRemainingSlots(int distance, bool shorter)
    {
        var (world, request) = ShippingPair(distance);
        request.PlanDayClose = request.CompareOptionalLocalWork = true;
        var plan = SchedulePair(world, request);
        Assert.Equal("ship_inventory_item_to_bin", plan.Steps.Last().Kind);
        Assert.Equal(shorter, plan.Steps.Any(s => s.Kind == "clear_obstacle"));
        Assert.Contains(plan.CandidateAudit.Single(a => a.CandidateId == "clear").Reasons,
            r => r == (shorter ? "shorter_local_work_before_same_shipment" : "optional_local_recheck_after_work"));
    }

    [Fact]
    public void AutonomousShippingDoesNotLeaseThreeIndependentSwingsAfterDeposit()
    {
        var (world, request) = ShippingPair(15, stack: 1);
        var second = ShippingPair(4).Request.RankedEventCandidates[0];
        var third = ShippingPair(13).Request.RankedEventCandidates[0];
        second.CandidateId = "second";
        third.CandidateId = "third";
        request.RankedEventCandidates = [..request.RankedEventCandidates, second, third];
        request.PlanDayClose = true;
        var legacy = SchedulePair(world, request);
        Assert.Equal(3, legacy.Steps.Count(s => s.Kind == "clear_obstacle"));
        request.CompareOptionalLocalWork = true;
        var plan = SchedulePair(world, request);
        Assert.Equal(["move_to_tile", "ship_inventory_item_to_bin"], plan.Steps.Select(s => s.Kind));
        Assert.Equal(3, plan.CandidateAudit.Count(a => a.Reasons.Contains("optional_local_recheck_after_work")));
    }

    [Theory]
    [InlineData("swing")]
    [InlineData("stationary")]
    [InlineData("harvest")]
    [InlineData("pickup")]
    public void LocalFirstMustKeepShipmentAndSaveTime(string kind)
    {
        var (world, request) = ShippingPair(kind == "stationary" ? 0 : 1);
        if (kind is "harvest" or "pickup")
        {
            var work = Collect(1, kind == "harvest", 1, 2, 1);
            work.Available = true;
            request.RankedEventCandidates[0] = work;
        }
        var plan = SchedulePair(world, request);
        var accepted = plan.CandidateAudit.Where(a => a.Decision == "accepted").ToArray();
        Assert.Equal([request.RankedEventCandidates[0].CandidateId, "ship"], accepted.Select(a => a.CandidateId));
        Assert.Contains("shorter_local_work_before_same_shipment", accepted[0].Reasons);
        Assert.Equal("ship", Assert.Single(plan.PrimaryCandidateIds!));
        Assert.Equal("ship_inventory_item_to_bin", plan.Steps[^1].Kind);
        Assert.Equal(20, plan.Steps[^2].TargetTileX);
        if (kind == "stationary") Assert.Equal("clear_obstacle", plan.Steps[0].Kind);
        request.CompareLocalWorkBeforeShipping = false;
        var baseline = SchedulePair(world, request);
        Assert.Equal("ship_inventory_item_to_bin", baseline.Steps[1].Kind);
        Assert.True(plan.Steps.Sum(s => s.EstimatedMinutes) < baseline.Steps.Sum(s => s.EstimatedMinutes));
        if (kind == "stationary")
        {
            Assert.Equal("move_to_tile", baseline.Steps[2].Kind);
            Assert.Equal(0, baseline.Steps[2].TargetTileX);
            Assert.True(baseline.Steps[2].EstimatedMinutes > 0);
            Assert.Equal(6, baseline.Steps[3].EstimatedMinutes);
        }
    }

    [Theory]
    [InlineData("frees_slot")]
    [InlineData("unknown_inventory")]
    [InlineData("unknown_slots")]
    [InlineData("stale_stack")]
    [InlineData("required")]
    [InlineData("deadline")]
    [InlineData("collection")]
    [InlineData("outside_teacher")]
    [InlineData("missing_stand")]
    [InlineData("shared")]
    [InlineData("closer_bin")]
    [InlineData("missing_grid")]
    [InlineData("stale_binding")]
    [InlineData("unknown_permission")]
    [InlineData("only_one")]
    public void DoNotMoveOrdinaryOrUnprovenWorkAheadOfShipping(string scenario)
    {
        var (world, request) = ShippingPair(scenario == "closer_bin" ? 21 : 1, scenario == "frees_slot" ? 1 : 8,
            scenario == "missing_grid" ? "unavailable" : "available");
        var local = request.RankedEventCandidates[0];
        var ship = request.RankedEventCandidates[1];
        if (scenario is "unknown_inventory" or "unknown_slots")
        {
            var player = JsonSerializer.SerializeToNode(world.State["player"])!;
            player[scenario == "unknown_inventory" ? "inventory" : "inventory_capacity"]!["status"] = "unavailable";
            world.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        if (scenario == "stale_stack") ship.AvailableStack++;
        if (scenario == "unknown_permission") ship.AllowedNow = null;
        if (scenario == "required") request.RequiredCandidateIds = ["ship"];
        if (scenario == "deadline") ship.ClosesAt = 1000;
        if (scenario == "outside_teacher") request.CompareLocalWorkBeforeShipping = false;
        if (scenario == "only_one") request.MaxCandidates = 1;
        if (scenario == "missing_stand") local.Parameters = [local.Parameters[0]];
        if (scenario == "collection") ship.Parameters.Single(p => p.Name == "grandpa_direction_id").Value = "complete_full_shipment";
        if (scenario == "stale_binding") ship.Parameters.Single(p => p.Name == "grandpa_source_state_hash").Value = "old";
        if (scenario == "shared")
        {
            var other = ShippingPair().Request.RankedEventCandidates[1];
            other.CandidateId = "other";
            other.SlotIndex = 5;
            other.Parameters[0].Value = "5";
            request.RankedEventCandidates = [local, ship, other];
            request.PrimaryCandidateIds = ["ship", "other"];
        }
        var plan = SchedulePair(world, request);
        Assert.Equal("ship_inventory_item_to_bin", plan.Steps[1].Kind);
        if (scenario == "shared") Assert.Equal("ship_inventory_item_to_bin", plan.Steps[2].Kind);
    }

    [Theory]
    [InlineData("economy.sell_items")]
    [InlineData("economy.ship_items")]
    public void FirstHopIsNotADeferableLocalShipment(string option)
    {
        var (world, request) = ShippingPair();
        var exit = Request().RankedEventCandidates[1];
        exit.OptionId = option;
        request.RankedEventCandidates[1] = exit;
        request.PrimaryCandidateIds = [exit.CandidateId];
        var plan = SchedulePair(world, request);
        Assert.Equal("traverse_connector", Assert.Single(plan.Steps).Kind);
        Assert.Equal(exit.CandidateId, Assert.Single(plan.CandidateAudit, a => a.Decision == "accepted").CandidateId);
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("fish")]
    [InlineData("door")]
    public void DisplacedZeroDistanceCannotReachBackWithoutAnApproach(string kind)
    {
        var (world, request) = ShippingPair(0, grid: "unavailable");
        var work = request.RankedEventCandidates[0];
        if (kind == "fish")
        {
            work = DailyPlanCatchCapacityTests.Cast(1);
            work.Parameters.Single(p => p.Name == "route_distance_tiles").Value = "0";
            work.TileX = 0;
            work.TileY = 1;
            request.RankedEventCandidates[0] = work;
        }
        if (kind == "door")
        {
            work.Kind = "toggle_animal_door";
            work.Parameters = [.. work.Parameters, new() { Name = "building_type", Value = "Barn" }];
        }
        var plan = SchedulePair(world, request);
        Assert.Equal(2, plan.Steps.Length);
        var rejected = Assert.Single(plan.CandidateAudit, a => a.CandidateId == work.CandidateId);
        Assert.Contains(rejected.Reasons, reason => reason is "route_origin_recheck_required" or "interaction_recheck_after_move");
    }
}
