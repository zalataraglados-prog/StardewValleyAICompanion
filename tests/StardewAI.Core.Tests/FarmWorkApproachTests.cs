using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class FarmWorkApproachTests
{
    [Theory]
    [InlineData("farm.maintain_crops", "crop_farming_rule.v1", 30)]
    [InlineData("farm.collect_animal_products", "native_animal_tool_steps.v1", 2)]
    [InlineData("farm.care_for_pets", "native_pet_care_steps.v1", 2)]
    public void HighLevelOptionsRetainTheirTimingContracts(string option, string estimator, int minutes)
    {
        var report = new TimeBudgetValidator().Validate(new() { InGameTime = 900 }, new()
        {
            Items = [new() { OptionId = option, Status = "pending",
                NormalizedCommand = new() { Steps = [new() { EstimatedTicks = 60 }] } }]
        });
        var row = Assert.Single(report.Items);
        Assert.Equal(estimator, row.Estimator);
        Assert.Equal(minutes, row.EstimatedMinutes);
        if (option != "farm.maintain_crops") Assert.Contains("assumption_domain:animals", row.Notes);
    }

    private static SnapshotEnvelope Farm(string obstacles = "", int x = 4, int y = 4, bool raised = false)
    {
        var state = JsonNode.Parse(PetCareMainlineTests.PetStateJson())!;
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var player = state["player"]!;
        player["seed_inventory"] = Field(new[] { new { slot_index = 0, item_id = "472", qualified_item_id = "(O)472", stack = 3 } });
        player["inventory"] = Field(new[] { new { slot_index = 2, item_id = "368", qualified_item_id = "(O)368", stack = 4 } });
        player["watering_can_state"] = Field(new { projection_status = "exact_vanilla_power_zero",
            runtime_type = "StardewValley.Tools.WateringCan", slot_index = 1, capacity = 40, water_left = 20,
            is_bottomless = false, energy_cost_per_power_zero_action = 2 });
        state["time"] = new JsonObject { ["time"] = Field(900), ["weather"] = Field("sunny"), ["season"] = Field("spring") };
        state["farm"]!["crop_catalog"] = Field(new[] { new { seed_id = "472", is_raised = raised, harvest_item_id = "24" } });
        var location = state["current_location"]!;
        location["crops"] = Field(new[] { new { tile_x = x, tile_y = y, needs_watering = true } });
        location["planting_context"] = Field(new { location_id = "Farm", hoe_dirt_tiles = new[] { new
        {
            tile_x = x, tile_y = y, has_crop = false,
            seed_results = new[] { new { slot_index = 0, seed_id = "472", hard_rule_allows_planting = true,
                can_mature_before_season_end_with_paddy_if_eligible = true, adjusted_grow_days_with_paddy_if_eligible = 4,
                days_remaining_in_season = 20 } },
            fertilizer_results = new[] { new { slot_index = 2, item_id = "368", qualified_item_id = "(O)368",
                stack = 4, apply_status = "allowed", hard_rule_allows_application = true } }
        } } });
        location["site_preparation_context"] = Field(new
        {
            projection_status = "complete_bounded_current_farm_region", location_id = "Farm",
            hoe_tool_slot_index = 2, hoe_tool_qualified_item_id = "(T)Hoe", hoe_energy_cost_per_single_tile_action = 2,
            tiles = new[] { y, y + 2 }.Select(ty => new { tile_x = x, tile_y = ty, status = "ready_to_till" })
        });
        (int X, int Y)[] blocked = obstacles switch
        {
            "wall" => Enumerable.Range(0, 12).Select(i => (7, i)).ToArray(),
            "pocket" => [(5, 3), (6, 4), (5, 5)],
            "fork" => [(5, 3), (6, 4), (5, 5), (4, 5), (3, 5)],
            "sealed" => [(5, 4), (3, 4), (4, 5), (4, 3)],
            _ => []
        };
        state["locations"]!["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
            blocked.Select(p => new { tile_x = p.X, tile_y = p.Y, collision_blocked = true }));
        return PetCareMainlineTests.Snapshot(state.ToJsonString());
    }

    private static PolicyEventCandidatePrediction Pick(SnapshotEnvelope s, string kind, int? y = null)
    {
        var option = kind switch { "till_soil_tile" => "executor.till_soil", "pet_daily_interaction" => "farm.care_for_pets",
            _ => "farm.maintain_crops" };
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], true);
        return new EventCandidateRanker().Rank(new(), available).First(row => row.Kind == kind && (!y.HasValue || row.TileY == y));
    }

    private static SmallModelPlanEnvelope Plan(SnapshotEnvelope s, int minutes, params PolicyEventCandidatePrediction[] rows)
    {
        for (var i = 0; i < rows.Length; i++) rows[i].Rank = i + 1;
        return new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = s.StateHash, UseJointCalendar = true, RankedEventCandidates = rows
        }, s, 900, minutes, 100);
    }

    private static ActionQueueEnvelope Verify(SnapshotEnvelope s, SmallModelPlanEnvelope plan)
    {
        var queue = new ActionQueueCompiler().Compile(plan, s);
        Assert.True(queue.Status == "pending", string.Join(",", queue.CompilerDiagnostics.Concat(
            queue.Items.SelectMany(i => i.MissingStateFactors.Concat(i.BlockingReasons)))));
        var budget = new TimeBudgetValidator().Validate(new() { InGameTime = 900 }, queue);
        Assert.Equal(plan.Steps.Sum(step => step.EstimatedMinutes), budget.RequiredMinutes);
        return queue;
    }

    [Theory]
    [InlineData("plant_seed_tile", "", 390)]
    [InlineData("apply_fertilizer_tile", "", 390)]
    [InlineData("plant_seed_tile", "wall", 510)]
    [InlineData("apply_fertilizer_tile", "wall", 510)]
    [InlineData("till_soil_tile", "wall", 960)]
    [InlineData("water_crop_tile", "pocket", 415)]
    [InlineData("plant_seed_tile", "pocket", 390)]
    [InlineData("till_soil_tile", "pocket", 720)]
    public void NativeApproachAndJointMinutesAgree(string kind, string obstacles, int ticks)
    {
        var s = Farm(obstacles);
        var candidate = Pick(s, kind, 4);
        var minutes = GameClockBudgetPolicy.TicksToGameMinutes(ticks);
        Assert.Empty(Plan(s, minutes - 1, candidate).Steps);
        var plan = Plan(s, minutes, candidate);
        Assert.Equal(minutes, Assert.Single(plan.Steps).EstimatedMinutes);
        Assert.Equal(ticks, Verify(s, plan).Items.Single().NormalizedCommand.Steps.Single().EstimatedTicks);
        if (obstacles == "pocket") Assert.Equal((4, 5), PlanTileProjection.EndTile(s, plan.Steps, 1));
    }

    [Theory]
    [InlineData("plant_seed_tile")]
    [InlineData("apply_fertilizer_tile")]
    [InlineData("water_crop_tile")]
    public void InPlaceFarmWorkCanHandOffToPricedInteraction(string kind)
    {
        var s = Farm(x: 10, y: 9);
        var plan = Plan(s, 30, Pick(s, kind), Pick(s, "pet_daily_interaction"));
        Assert.Equal(3, plan.Steps.Length);
        Assert.Equal((10, 10), PlanTileProjection.EndTile(s, plan.Steps, 1));
        Assert.Equal(1, plan.Steps[1].EstimatedMinutes);
        Verify(s, plan);
    }

    [Fact]
    public void PricedInteractionBeginsWhereThePreviousToolActuallyStopped()
    {
        var s = Farm("wall");
        var water = Pick(s, "water_crop_tile");
        var pet = Pick(s, "pet_daily_interaction");
        // From (5,4) to (11,10), the wall at x=7 requires crossing at y=12.
        var minutes = GameClockBudgetPolicy.TicksToGameMinutes(535) + 1 +
            GameClockBudgetPolicy.TicksToGameMinutes(16 * 60 + 120);
        Assert.Single(Plan(s, minutes - 1, water, pet).Steps);
        var plan = Plan(s, minutes, water, pet);
        Assert.Equal(3, plan.Steps.Length);
        Assert.Equal((5, 4), PlanTileProjection.EndTile(s, plan.Steps, 1));
        Assert.Equal((11, 10), PlanTileProjection.EndTile(s, plan.Steps, 3));
        Assert.Equal([535, 10, 1080], Verify(s, plan).Items.Select(i => i.NormalizedCommand.Steps.Single().EstimatedTicks));
    }

    [Fact]
    public void ConsecutiveTillingKeepsRebindAndUsesNewOrigin()
    {
        var s = Farm("wall");
        var plan = Plan(s, 60, Pick(s, "till_soil_tile", 4), Pick(s, "till_soil_tile", 6));
        Assert.Equal(2, plan.Steps.Length);
        Assert.All(plan.Steps, step => Assert.Contains(step.Parameters,
            p => p.Name == "fresh_snapshot_rebind_required" && p.Value == "true"));
        Assert.Equal((5, 4), PlanTileProjection.EndTile(s, plan.Steps, 1));
        Assert.Equal((5, 6), PlanTileProjection.EndTile(s, plan.Steps, 2));
        Assert.Equal([960, 180], Verify(s, plan).Items.Select(i => i.NormalizedCommand.Steps.Single().EstimatedTicks));
    }

    [Fact]
    public void ExplicitStandIsNotAnEarlyStopAndCannotBeForged()
    {
        var s = Farm("pocket");
        var row = Pick(s, "plant_seed_tile");
        row.Parameters = [..row.Parameters, new() { Name = "stand_tile_x", Value = "5" },
            new() { Name = "stand_tile_y", Value = "4" }];
        var plan = Plan(s, 30, row);
        Assert.Equal((5, 4), PlanTileProjection.EndTile(s, plan.Steps, 1));
        Assert.Equal(450, Verify(s, plan).Items.Single().NormalizedCommand.Steps.Single().EstimatedTicks);
        plan.Steps[0].Parameters.Single(p => p.Name == "budget.farm_walk_tiles").Value = "11";
        Assert.Contains("farm_route_changed", new ActionQueueCompiler().Compile(plan, s).CompilerDiagnostics);
        row.Parameters = [..row.Parameters, new() { Name = "max_movement_tiles", Value = "11" }];
        Assert.Empty(Plan(s, 30, row).Steps);
    }

    [Fact]
    public void MissingRouteAndRaisedCropDoNotAuthorizeBlindContinuation()
    {
        var sealedMap = Farm("sealed");
        Assert.Empty(Plan(sealedMap, 60, Pick(sealedMap, "apply_fertilizer_tile")).Steps);
        var raised = Farm(x: 10, y: 9, raised: true);
        var plan = Plan(raised, 60, Pick(raised, "plant_seed_tile"), Pick(raised, "pet_daily_interaction"));
        Assert.Equal("plant_seed", Assert.Single(plan.Steps).Kind);
        Assert.Contains("rolling_horizon_fresh_replan_barrier", plan.CandidateAudit.Last().Reasons);
    }

    [Theory]
    [InlineData("plant_seed_tile", 510)]
    [InlineData("apply_fertilizer_tile", 510)]
    [InlineData("water_crop_tile", 535)]
    [InlineData("till_soil_tile", 960)]
    public void EqualPathsCanProveWorkWithoutProvingTheNextOrigin(string kind, int ticks)
    {
        var s = Farm("fork");
        var row = Pick(s, kind, 4);
        SmallModelPlanEnvelope Required(int minutes, bool close = false) => new DailyPlanCompiler().CompileJointRequest(
            new() { StateHash = s.StateHash, UseJointCalendar = true, PlanDayClose = close,
                RankedEventCandidates = [row], RequiredCandidateIds = [row.CandidateId] }, s, 900, minutes, 100);
        var cost = GameClockBudgetPolicy.TicksToGameMinutes(ticks);
        Assert.Empty(Required(cost - 1).Steps);
        var single = Required(cost);
        Assert.Equal(cost, Assert.Single(single.Steps).EstimatedMinutes);
        Assert.Equal(ticks, Verify(s, single).Items.Single().NormalizedCommand.Steps.Single().EstimatedTicks);
        Assert.Null(PlanTileProjection.EndTile(s, single.Steps, 1));
        var plan = Plan(s, 180, row, Pick(s, "pet_daily_interaction"));
        Assert.Single(plan.Steps);
        Assert.Contains("rolling_horizon_fresh_replan_barrier", plan.CandidateAudit.Last().Reasons);
        Assert.Contains(Required(180, true).CandidateAudit, a => a.Reasons.Contains("planned_return_unverified"));
        var prefix = kind == "water_crop_tile" ? "budget.watering_" : "budget.farm_";
        Assert.Contains(single.Steps[0].Parameters, p => p.Name == prefix + "end_recheck" && p.Value == "true");
        single.Steps[0].Parameters = [..single.Steps[0].Parameters,
            new() { Name = prefix + "end_x", Value = "3" }, new() { Name = prefix + "end_y", Value = "4" }];
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(single, s).Status);
    }
}
