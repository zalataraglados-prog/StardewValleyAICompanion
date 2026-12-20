using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class DailyPlanRouteOriginTests
{
    private static SnapshotEnvelope World(bool connector = true, string gridStatus = "available") => new()
    {
        StateHash = "world",
        State = new()
        {
            ["player"] = JsonSerializer.SerializeToElement(new
            {
                location_id = new { status = "available", value = "Farm" },
                tile_x = new { status = "available", value = 21 },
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
