using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanRouteOriginTests
{
    private static SnapshotEnvelope World(bool connector = true, string gridStatus = "available", int startX = 21) => new()
    {
        StateHash = "world",
        State = new()
        {
            ["player"] = JsonSerializer.SerializeToElement(new
            {
                location_id = new { status = "available", value = "Farm" },
                tile_x = new { status = "available", value = startX },
                tile_y = new { status = "available", value = 1 }
            }),
            ["locations"] = JsonSerializer.SerializeToElement(new
            {
                collision_grid = new { status = gridStatus, value = new { location_id = "Farm",
                    width = 24, height = 4, notable_tiles = Array.Empty<object>() } },
                route_connectors = new { status = "available", value = new { location_id = "Farm",
                    connectors = connector ? new[] { new { kind = "warp", tile_x = 23, tile_y = 1,
                        stand_tile_x = 22, stand_tile_y = 1, target_location = "Town",
                        target_x = 64, target_y = 15, resolved = true } } : [] } }
            })
        }
    };

    private static DailyPlanCompileRequest Request()
    {
        var pickup = DailyPlanJointCalendarTests.Work("pickup", 1, 40);
        pickup.Kind = "collect_spawned_object";
        pickup.TileY = 2;
        pickup.OptionId = "foraging.collect_spawned_objects";
        pickup.QualifiedItemId = "(O)402";
        pickup.ExpectedEffect = "spawned_object_stand_tile=1,1;qualified_item_id=(O)402";
        var exit = DailyPlanPrimaryGoalTests.Connector("exit", "mail.process_letter", 2);
        exit.LocationId = "Farm";
        exit.TileX = 23;
        exit.TileY = 1;
        exit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        exit.Parameters.Single(p => p.Name == "estimated_minutes").Value = "25";
        return new() { StateHash = "world", UseJointCalendar = true, RequiredCandidateIds = ["pickup"],
            PrimaryCandidateIds = ["exit"], RankedEventCandidates = [pickup, exit] };
    }

    [Fact]
    public void LocalStopCannotMakeAnUnaffordableExitFitByChangingWalkRates()
    {
        var request = Request();
        var world = World(startX: 0);
        var talk = request.RankedEventCandidates[0];
        talk.Kind = "social_talk_current";
        talk.OptionId = "social.talk_npc";
        talk.Parameters =
        [
            new() { Name = "route_distance_tiles", Value = "14" },
            new() { Name = "stand_tile_x", Value = "14" }, new() { Name = "stand_tile_y", Value = "1" },
            new() { Name = "npc_tile_x", Value = "14" }, new() { Name = "npc_tile_y", Value = "2" },
            new() { Name = "npc_name", Value = "test" }
        ];
        var exit = request.RankedEventCandidates[1];
        exit.Parameters.Single(p => p.Name == "estimated_minutes").Value = "55";
        var compiler = new DailyPlanCompiler();
        var direct = new DailyPlanCompileRequest { StateHash = "world", UseJointCalendar = true,
            RankedEventCandidates = [exit], PrimaryCandidateIds = ["exit"] };
        Assert.Empty(compiler.CompileJointRequest(direct, world, 1500, 54, 100).Steps);
        Assert.Single(compiler.CompileJointRequest(direct, world, 1500, 55, 100).Steps);
        foreach (var limit in new[] { 54, 55 })
        {
            var late = compiler.CompileJointRequest(request, world, 1500, limit, 100);
            Assert.Equal(["move_to_tile", "social_interact"], late.Steps.Select(s => s.Kind));
            Assert.Contains("aggregate_time_budget_exceeded", late.CandidateAudit.Last().Reasons);
        }
        var fits = compiler.CompileJointRequest(request, world, 1500, 56, 100);
        Assert.Equal([20, 1, 35], fits.Steps.Select(s => s.EstimatedMinutes));
        Assert.Equal(0, fits.CandidateAudit.Last().RemainingMinutesAfter);
        var queue = new ActionQueueCompiler().Compile(fits, world);
        var items = queue.Items;
        Assert.Equal("14", items[0].NormalizedCommand.Parameters.Single(p => p.Name == "max_movement_tiles").Value);

        // Isolate duration validation from the NPC and inventory prerequisites
        // omitted in this geometry fixture. No command is dispatched.
        foreach (var item in items) item.Status = "pending";
        var verifier = new TimeBudgetValidator();
        var checkedBudget = verifier.Validate(new() { InGameTime = 1804 }, queue);
        Assert.Equal(56, checkedBudget.RequiredMinutes);
        Assert.True(checkedBudget.FitsRequiredPlusOptional);
        Assert.False(verifier.Validate(new() { InGameTime = 1805 }, queue).FitsRequired);
        items[0].NormalizedCommand.Steps.Single().EstimatedTicks--;
        Assert.False(verifier.Validate(new() { InGameTime = 1600 }, queue).FitsRequired);
    }

    [Fact]
    public void UnquotedLocalApproachUsesGridAndDoesNotDiscountInteraction()
    {
        var request = Request();
        var visit = request.RankedEventCandidates[0];
        visit.Kind = "interact_endpoint";
        visit.OptionId = "economy.sell_items";
        visit.TileX = 15;
        visit.TileY = 1;
        visit.ExpectedEffect = "move_to_adjacent=14,1";
        visit.EstimatedTicks = 42;
        var result = new DailyPlanCompiler().CompileJointRequest(request, World(startX: 0), 1500, 200, 100);
        Assert.Equal(20, result.Steps[0].EstimatedMinutes);
        Assert.Equal("interact", result.Steps[1].Kind);
        Assert.True(result.Steps[1].EstimatedMinutes > 0);
        Assert.Contains("route_origin_recheck_required", result.CandidateAudit.Last().Reasons);
    }

    [Fact]
    public void EarlierPickupChangesBothCalendarAndMechanicalConnectorOrigin()
    {
        var world = World();
        var request = Request();
        var compiler = new DailyPlanCompiler();
        var late = compiler.CompileJointRequest(request, world, 1500, 92, 100);
        Assert.Equal("collect_spawned_object", Assert.Single(late.Steps).Kind);
        Assert.Contains("aggregate_time_budget_exceeded", late.CandidateAudit.Last().Reasons);
        Assert.Equal(53, late.CandidateAudit.Last().CandidateMinutes);

        var fits = compiler.CompileJointRequest(request, world, 1500, 93, 100);
        Assert.Equal("traverse_connector", fits.Steps.Last().Kind);
        Assert.Equal(53, fits.Steps.Last().EstimatedMinutes);
        Assert.Equal(0, fits.CandidateAudit.Last().RemainingMinutesAfter);
        var queue = new ActionQueueCompiler().Compile(fits, world);
        var parameters = queue.Items.Last().NormalizedCommand.Parameters;
        string Value(string name) => parameters.Single(p => p.Name == name).Value;
        Assert.Equal("21", Value(ConnectorRouteExecutionBudgetPolicy.ShortestPathTilesParameter));
        Assert.Equal("37", Value("max_movement_tiles"));
        Assert.Equal("2220", Value("estimated_ticks"));
        Assert.Equal("53", Value("estimated_minutes"));
        Assert.Equal("25", request.RankedEventCandidates.Last().Parameters.Single(p => p.Name == "estimated_minutes").Value);
    }

    [Fact]
    public void MechanicalValidationDoesNotFallBackToOriginalReachableStart()
    {
        var world = World();
        var plan = new DailyPlanCompiler().CompileJointRequest(Request(), world, 1500, 120, 100);
        Assert.Equal("traverse_connector", plan.Steps.Last().Kind);
        plan.Steps.First().Parameters.Single(p => p.Name == "stand_tile_x").Value = "-1";
        var queue = new ActionQueueCompiler().Compile(plan, world);
        Assert.Contains("connector_start_segment_unreachable", queue.Items.Last().BlockingReasons);
    }

    [Fact]
    public void UnknownInteractionEndpointDoesNotInheritOriginalPosition()
    {
        var request = Request();
        request.RankedEventCandidates[0] = DailyPlanJointCalendarTests.Work("pickup", 1, 40);
        var result = new DailyPlanCompiler().CompileJointRequest(request, World(), 1500, 120, 100);
        Assert.Equal("water_crop", Assert.Single(result.Steps).Kind);
        Assert.Contains("route_origin_recheck_required", result.CandidateAudit.Last().Reasons);
    }

    [Fact]
    public void WateringOrderPaysForAdjacentApproachAndQueueRechecksTheQuote()
    {
        var world = WateringWorld();
        var request = WateringRequest();
        var compiler = new DailyPlanCompiler();
        var tight = compiler.CompileJointRequest(request, world, 1500, 7, 100);
        Assert.Single(tight.Steps);
        Assert.Contains("aggregate_time_budget_exceeded", tight.CandidateAudit.Last().Reasons);
        var plan = compiler.CompileJointRequest(request, world, 1500, 8, 100);
        Assert.Equal([5, 3], plan.Steps.Select(s => s.EstimatedMinutes));
        // The second stand is tied with (5,1); native neighbor order chooses (4,2).
        Assert.Equal((4, 2), Infrastructure.PlanTileProjection.EndTile(world, plan.Steps, 2));
        var queue = new ActionQueueCompiler().Compile(plan, world);
        Assert.True(queue.Status == "pending", string.Join(",", queue.Items.SelectMany(i =>
            i.BlockingReasons.Concat(i.MissingStateFactors)).Concat(queue.CompilerDiagnostics)));
        Assert.Equal([175, 115], queue.Items.Select(i => i.NormalizedCommand.Steps.Single().EstimatedTicks));
        Assert.Equal(8, new TimeBudgetValidator().Validate(new() { InGameTime = 1500 }, queue).RequiredMinutes);
        plan.Steps[0].Parameters.Single(p => p.Name == "budget.watering_end_x").Value = "5";
        Assert.Contains("watering_route_changed", new ActionQueueCompiler().Compile(plan, world).CompilerDiagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnprovenWateringExitWaitsForFreshSource(bool refill)
    {
        var request = WateringRequest();
        var exit = Request().RankedEventCandidates[1];
        request.RankedEventCandidates = [..request.RankedEventCandidates, exit];
        var world = WateringWorld(refill ? 1 : 2, refill ? "available" : "blocked");
        var compiler = new DailyPlanCompiler();
        var plan = compiler.CompileJointRequest(request, world, 1500, 120, 100);
        Assert.Equal(["water_crop", "water_crop"], plan.Steps.Select(s => s.Kind));
        Assert.Contains("route_origin_recheck_required", plan.CandidateAudit.Last().Reasons);
        Assert.Null(Infrastructure.PlanTileProjection.EndTile(world, plan.Steps, 2));
        var known = compiler.CompileJointRequest(request, WateringWorld(), 1500, 120, 100);
        Assert.Equal("traverse_connector", known.Steps.Last().Kind);
        var fresh = World(startX: 4);
        fresh.StateHash = "after-water";
        var next = compiler.CompileJointRequest(new() { StateHash = fresh.StateHash, UseJointCalendar = true,
            RankedEventCandidates = [exit] }, fresh, 1510, 100, 100);
        Assert.Equal("traverse_connector", Assert.Single(next.Steps).Kind);
    }

    private static DailyPlanCompileRequest WateringRequest()
    {
        var a = DailyPlanJointCalendarTests.Work("a", 1, 2);
        var b = DailyPlanJointCalendarTests.Work("b", 2, 2);
        a.TileX = b.TileX = 5;
        a.EstimatedTicks = b.EstimatedTicks = CropMaintenanceBudgetPolicy.WaterToolTicksPerTile;
        return new() { StateHash = "world", UseJointCalendar = true,
            RankedEventCandidates = [a, b], RequiredCandidateIds = ["a", "b"] };
    }

    private static SnapshotEnvelope WateringWorld(int water = 2, string grid = "available")
    {
        var world = World(gridStatus: grid, startX: 1);
        var player = JsonNode.Parse(world.State["player"].GetRawText())!;
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        player["inventory"] = Field(Array.Empty<object>());
        player["energy"] = Field(100);
        player["watering_can_state"] = Field(new { projection_status = "exact_vanilla_power_zero",
            runtime_type = "StardewValley.Tools.WateringCan", slot_index = 1, capacity = 40,
            water_left = water, is_bottomless = false, energy_cost_per_power_zero_action = 2 });
        world.State["player"] = JsonSerializer.SerializeToElement(player);
        world.State["current_location"] = JsonSerializer.SerializeToElement(new
            { crops = Field(new[] { 1, 2 }.Select(y => new { tile_x = 5, tile_y = y, needs_watering = true })) });
        world.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = false }) });
        return world;
    }

    [Fact]
    public void PickupBeforeLocalWalkPaysForAdditionalDistance()
    {
        var request = Request();
        var shop = request.RankedEventCandidates[1];
        shop.Kind = "interact_endpoint";
        shop.OptionId = "economy.sell_items";
        shop.ExpectedEffect = "move_to_adjacent=22,1";
        shop.EstimatedTicks = 420;
        var compiler = new DailyPlanCompiler();
        var plan = compiler.CompileJointRequest(request, World(), 1500, 120, 100);
        var walk = Assert.Single(plan.Steps, s => s.Kind == "move_to_tile");
        Assert.Equal(10 + GameClockBudgetPolicy.TicksToGameMinutes(20 * 60), walk.EstimatedMinutes);
        var late = compiler.CompileJointRequest(request, World(), 1500, 60, 100);
        Assert.Single(late.Steps);
        Assert.Contains("aggregate_time_budget_exceeded", late.CandidateAudit.Last().Reasons);
    }

    [Fact]
    public void ChangedOriginCannotExtendFishingWalkLimit()
    {
        var request = Request();
        var cast = DailyPlanCatchCapacityTests.Cast(2);
        cast.TileX = 22;
        cast.TileY = 1;
        request.RankedEventCandidates[1] = cast;
        request.PrimaryCandidateIds = [cast.CandidateId];
        var result = new DailyPlanCompiler().CompileJointRequest(request, World(), 1500, 200, 100);
        Assert.Single(result.Steps);
        Assert.Contains("route_origin_recheck_required", result.CandidateAudit.Last().Reasons);
        Assert.Equal("3", cast.Parameters.Single(p => p.Name == "route_distance_tiles").Value);
    }

    [Theory]
    [InlineData(false, "available")]
    [InlineData(true, "unavailable")]
    public void MissingRouteAfterPickupRequiresFreshDataWithoutChargingIt(bool connector, string gridStatus)
    {
        var result = new DailyPlanCompiler().CompileJointRequest(Request(), World(connector, gridStatus), 1500, 120, 100);
        Assert.Single(result.Steps);
        Assert.Contains("route_origin_recheck_required", result.CandidateAudit.Last().Reasons);
        Assert.Equal(80, result.CandidateAudit.Last().RemainingMinutesAfter);
    }
}
