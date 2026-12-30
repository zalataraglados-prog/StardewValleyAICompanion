using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherStorageDepositTests
{
    [Theory]
    [InlineData("stackable", true)]
    [InlineData("exact_room", true)]
    [InlineData("overflow", false)]
    [InlineData("second_product", false)]
    [InlineData("other_quality", false)]
    [InlineData("unknown_yield", false)]
    [InlineData("at_chest", false)]
    [InlineData("slow_work", false)]
    [InlineData("tired", false)]
    [InlineData("required", false)]
    [InlineData("multiple_jobs", false)]
    public void DistantDepositCanYieldOnlyToSingleLocalWorkThatFits(string scenario, bool work)
    {
        var world = Snapshot();
        var (trip, _) = DailyPlanCatchCapacityTests.ReturnTrip();
        var player = world.State["player"].Deserialize<JsonObject>()!;
        var x = scenario == "at_chest" ? 4 : 45;
        player["tile_x"]!["value"] = x;
        player["tile_y"]!["value"] = 4;
        world.State["player"] = JsonSerializer.SerializeToElement(player);
        var locations = world.State["locations"].Deserialize<JsonObject>()!;
        foreach (var key in new[] { "route_connectors", "route_graph" })
            locations[key] = JsonSerializer.SerializeToNode(trip.State["locations"].GetProperty(key));
        world.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var local = trip.State["current_location"].Deserialize<JsonObject>()!;
        local.Remove("objects");
        world.State["current_location"] = JsonSerializer.SerializeToElement(local);
        world.StateHash = SnapshotHash.ComputeStateHash(world.State);
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage", SourceStateHash = world.StateHash };
        var options = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(world, [], ledger,
            prepareStorage: true);
        var deposit = Assert.Single(new EventCandidateRanker().Rank(new(), options)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available));
        deposit.Rank = 1;
        var output = new List<object>();
        if (scenario != "unknown_yield")
            output.Add(new { qualified_item_id = "(O)390", quality = scenario == "other_quality" ? 2 : 0,
                quantity = scenario switch { "exact_room" => 959, "overflow" => 960, _ => 2 } });
        if (scenario == "second_product") output.Add(new { qualified_item_id = "(O)382", quality = 0, quantity = 1 });
        var gather = new PolicyEventCandidatePrediction
        {
            OptionId = "executor.clear_obstacle", Kind = "clear_obstacle_tile", CandidateId = "mine-stone",
            LocationId = "Farm", TileX = x - 1, TileY = 3, EstimatedTicks = scenario == "slow_work" ? 6000 : 540,
            EnergyCost = 2, Rank = 2, Available = true, TimelineStatus = "ready_now",
            ExpectedEffect = $"move_to_adjacent={x-1},4",
            Parameters = [new() { Name = "stand_tile_x", Value = (x - 1).ToString() },
                new() { Name = "stand_tile_y", Value = "4" }, new() { Name = "route_distance_tiles", Value = "1" },
                new() { Name = "clear_output_projection_status", Value = "exact" },
                new() { Name = "clear_output_items_json", Value = JsonSerializer.Serialize(output) }]
        };
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = world.StateHash, GoalId = "grandpa.maximum_21",
            ExecutionMode = "training_singleplayer", PlanDayClose = true, CompareOptionalLocalWork = true,
            MaxCandidates = scenario == "multiple_jobs" ? 2 : 1,
            RequiredCandidateIds = scenario == "required" ? [deposit.CandidateId] : [],
            RankedEventCandidates = [deposit, gather]
        }, world, 1500, 400, scenario == "tired" ? 2 : 100, ledger);
        var accepted = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Equal(work ? gather.CandidateId : deposit.CandidateId, accepted.CandidateId);
        if (work) Assert.True(DailyPlanCompiler.IsHomeboundWork(world, plan, gather));
    }
}
