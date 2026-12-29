using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanCatchCapacityTests
{
    // Keep the real collection projection and ranking. The exit lies east;
    // moving the forage farther south changes only the cost of the diversion.
    internal static (SnapshotEnvelope Source, DailyPlanCompileRequest Request) ReturnTrip(
        int south = 4, int free = 1, int existing = 0, int quantity = 1, bool pair = false)
    {
        var (source, _) = Forage(free, existing, "16", quantity: quantity);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var local = source.State["current_location"].Deserialize<JsonObject>()!;
        var objects = local["objects"]!["value"]!.AsArray();
        objects[0]!["tile_x"] = 6;
        objects[0]!["tile_y"] = south;
        if (pair)
        {
            objects[1]!["tile_x"] = 8;
            objects[1]!["tile_y"] = south;
        }
        else objects.RemoveAt(1);
        local["home_context"] = Field(new { home_available = true, home_location_id = "FarmHouse",
            bed_tile_has_bed = true, bed_tile_x = 3, bed_tile_y = 8 });
        source.State["current_location"] = JsonSerializer.SerializeToElement(local);
        var locations = source.State["locations"].Deserialize<JsonObject>()!;
        locations["route_connectors"] = Field(new { location_id = "Farm", connectors = new[] {
            new { kind = "warp", tile_x = 10, tile_y = 1, target_location = "FarmHouse", target_x = 3, target_y = 9, resolved = true }
        } });
        locations["route_graph"] = Field(new { edges = new[] {
            new { kind = "warp", from_location = "Farm", from_x = 10, from_y = 1,
                target_location = "FarmHouse", target_x = 3, target_y = 9, resolved = true }
        } });
        source.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(source, ["foraging.collect_spawned_objects"],
            includeExecutorCalibrationOptions: false);
        var rows = new EventCandidateRanker().Rank(new(), options, "grandpa.maximum_21")
            .Where(c => c.Kind == "collect_spawned_object" && c.Available).ToArray();
        Assert.Equal(pair ? 2 : 1, rows.Length);
        var request = Request(rows);
        request.GoalId = "grandpa.maximum_21";
        request.CompareOptionalLocalWork = true;
        request.PlanDayClose = true;
        return (source, request);
    }

    private static SmallModelPlanEnvelope Closing(SnapshotEnvelope source, DailyPlanCompileRequest request,
        int budget = 300) => new DailyPlanCompiler().CompileJointRequest(request, source, 1400, budget, 100);

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(0, 998, 1)]
    [InlineData(0, 997, 2)]
    public void LocalWorkShortDiversionKeepsAConfirmedPickupAndChargesTheWholeTrip(int free, int existing, int quantity)
    {
        var (source, request) = ReturnTrip(free: free, existing: existing, quantity: quantity);
        var plan = Closing(source, request);
        var audit = Assert.Single(plan.CandidateAudit);
        Assert.True(audit.Decision == "accepted", string.Join(",", audit.Reasons));
        Assert.Contains("optional_local_return_pickup", audit.Reasons);
        var step = Assert.Single(plan.Steps);
        AssertPickup(step, quantity);
        Assert.Equal(step.EstimatedMinutes, audit.RemainingMinutesBefore - audit.RemainingMinutesAfter);
        var reserve = int.Parse(step.Parameters.Single(p => p.Name == PlannedDayClose.ReserveParameter).Value);
        Assert.True(reserve > 0);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, source).Status);
        Assert.Empty(Closing(source, request, step.EstimatedMinutes!.Value + reserve).Steps);
    }

    [Fact]
    public void LocalWorkConfirmsOnlyOnePickupAndNeverOverridesTheMainJob()
    {
        var (source, request) = ReturnTrip(pair: true);
        var plan = Closing(source, request);
        Assert.Single(plan.Steps);
        Assert.Contains(plan.CandidateAudit, row => row.Reasons.Contains("rolling_horizon_fresh_replan_barrier"));
        request.PrimaryCandidateIds = [request.RankedEventCandidates.Last().CandidateId];
        var primary = Closing(source, request);
        Assert.Equal(request.PrimaryCandidateIds.Single(),
            Assert.Single(primary.CandidateAudit, a => a.Decision == "accepted").CandidateId);
    }

    [Theory]
    [InlineData("missing_product")]
    [InlineData("missing_quality")]
    [InlineData("changed_yield")]
    [InlineData("unknown_capacity")]
    [InlineData("full_bag")]
    [InlineData("missing_route")]
    [InlineData("missing_home")]
    [InlineData("energy_cost")]
    public void LocalWorkExtraDiversionRequiresLiveBenefitSpaceAndBothRoutes(string fault)
    {
        var (source, request) = ReturnTrip();
        var player = source.State["player"].Deserialize<JsonObject>()!;
        var local = source.State["current_location"].Deserialize<JsonObject>()!;
        var target = local["objects"]!["value"]![0]!.AsObject();
        switch (fault)
        {
            case "missing_product": local["objects"]!["value"]!.AsArray().Clear(); break;
            case "missing_quality": target.Remove("projected_harvest_quality"); break;
            case "changed_yield": target["projected_total_quantity"] = 2; break;
            case "unknown_capacity": player["inventory_capacity"]!["status"] = "unavailable"; break;
            case "full_bag":
                var (full, _) = Forage(0, 999, "16");
                player = full.State["player"].Deserialize<JsonObject>()!;
                break;
            case "missing_route": source.State.Remove("locations"); break;
            case "missing_home": local.Remove("home_context"); break;
            case "energy_cost": request.RankedEventCandidates.Single().EnergyCost = 1; break;
        }
        source.State["player"] = JsonSerializer.SerializeToElement(player);
        source.State["current_location"] = JsonSerializer.SerializeToElement(local);
        Assert.Empty(Closing(source, request).Steps);
    }

    [Fact]
    public void LocalWorkExtraPickupDoesNotTradeRestForUncommittedLoot()
    {
        var (source, request) = ReturnTrip();
        var compiler = new DailyPlanCompiler();
        var late = compiler.CompileJointRequest(request, source, 2350, 300, 100);
        Assert.Empty(late.Steps);
        request.RequiredCandidateIds = [request.RankedEventCandidates.Single().CandidateId];
        Assert.Single(compiler.CompileJointRequest(request, source, 2350, 300, 100).Steps);
    }

    [Fact]
    public void LocalWorkWillNotMakeAnUnnecessaryLongDiversion()
    {
        var (source, request) = ReturnTrip(south: 10);
        var plan = Closing(source, request);
        Assert.Empty(plan.Steps);
        Assert.Contains("optional_local_detour_deferred", Assert.Single(plan.CandidateAudit).Reasons);
    }
}
