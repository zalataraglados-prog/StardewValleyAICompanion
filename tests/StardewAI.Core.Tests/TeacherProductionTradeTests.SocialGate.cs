using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    [Theory]
    [InlineData("talk", true)]
    [InlineData("gift", true)]
    [InlineData("full-stackable", true)]
    [InlineData("full-overflow", false)]
    [InlineData("disabled", false)]
    [InlineData("storage-first", false)]
    [InlineData("required", false)]
    [InlineData("quest", false)]
    [InlineData("timed", false)]
    [InlineData("unneeded", false)]
    [InlineData("no-work", false)]
    [InlineData("no-energy-margin", false)]
    [InlineData("no-time-margin", false)]
    [InlineData("no-return-budget", false)]
    [InlineData("uncertain", false)]
    [InlineData("other-person", false)]
    [InlineData("stale", false)]
    [InlineData("ordinary", false)]
    public void SocialGatePricesTheSameTripButDispatchesOnlyUsefulLocalWork(string scenario, bool local)
    {
        var (world, ledger, item) = StorageSlotFixture(scenario switch
        {
            "full-overflow" => "stack_limit", "unneeded" => "enough", _ => "short"
        });
        var (route, _) = DailyPlanRouteOriginTests.QuestMailFixture("approach");
        var (home, _) = DailyPlanCatchCapacityTests.ReturnTrip();
        var player = world.State["player"].Deserialize<JsonObject>()!;
        foreach (var key in new[] { "location_id", "tile_x", "tile_y" })
            player[key] = JsonSerializer.SerializeToNode(route.State["player"].GetProperty(key));
        // One remaining slot has its own, independent first-chest rule.
        var free = scenario.StartsWith("full-") ? 0 : scenario == "storage-first" ? 1 : 2;
        player["inventory_capacity"]!["value"]!["empty_slots"] = free;
        player["inventory_capacity"]!["value"]!["has_empty_slot"] = free > 0;
        if (scenario == "gift")
            player["inventory"]!["value"]!.AsArray().Add(new
                { slot_index = 1, qualified_item_id = "(O)24", stack = 1, maximum_stack_size = 999, quality = 0 });
        world.State["player"] = JsonSerializer.SerializeToElement(player);
        world.State["current_location"] = home.State["current_location"];
        var locations = route.State["locations"].Deserialize<JsonObject>()!;
        var returns = home.State["locations"].Deserialize<JsonObject>()!;
        var door = returns["route_connectors"]!["value"]!["connectors"]![0]!.DeepClone();
        door["tile_x"] = 1;
        locations["route_connectors"]!["value"]!["connectors"]!.AsArray().Add(door);
        var graph = returns["route_graph"]!.DeepClone();
        var edges = graph["value"]!["edges"]!.AsArray();
        edges[0]!["from_x"] = 1;
        edges.Add(new { kind = "warp", from_location = "Plaza", from_x = 65, from_y = 15,
            target_location = "Farm", target_x = 21, target_y = 1, resolved = true });
        locations["route_graph"] = graph;
        world.State["locations"] = JsonSerializer.SerializeToElement(locations);
        world.State["npcs"] = JsonSerializer.SerializeToElement(new
        {
            schedules = new { status = "available", value = new[] { new
            {
                name = scenario == "other-person" ? "Sam" : "Alex", schedule_key = "spring",
                schedule_loaded = scenario != "uncertain", follow_schedule = true, ignore_schedule_today = false,
                entries = new[] { new { time = 610, target_location_name = "Town" },
                    new { time = 700, target_location_name = "Plaza" } }
            } } }
        });
        ledger.SourceStateHash = world.StateHash = SnapshotHash.ComputeStateHash(world.State);
        var gather = new PolicyEventCandidatePrediction
        {
            OptionId = "foraging.chop_wild_tree", Kind = "clear_obstacle_tile", CandidateId = "wood",
            LocationId = "Farm", TileX = 11, TileY = 2, EstimatedTicks = 1140, EnergyCost = 30,
            Rank = 1, Available = true, TimelineStatus = "ready_now",
            ExpectedEffect = "move_to_adjacent=11,1;clear_completion_mode=wild_tree_removed",
            Parameters = [new() { Name = "stand_tile_x", Value = "11" }, new() { Name = "stand_tile_y", Value = "1" },
                new() { Name = "route_distance_tiles", Value = "1" },
                new() { Name = "tree_chop_guaranteed_minimum_outputs_json",
                    Value = JsonSerializer.Serialize(new[] { new { qualifiedItemId = item, quality = 0, quantityMin = 4 } }) }]
        };
        var visit = StorageVisit("Alex", 2, false, 23, scenario);
        foreach (var p in visit.Parameters)
        {
            if (p.Name is "target_location" or "continuation.target_location" or "route.projected_end_map") p.Value = "Plaza";
            if (p.Name == "social_route.projected_followup_minutes") p.Value = "70";
        }
        visit.Parameters = [..visit.Parameters,
            new() { Name = "grandpa_source_state_hash", Value = scenario == "stale" ? "old" : world.StateHash },
            new() { Name = "social_route.remaining_connector_count", Value = "2" },
            new() { Name = "route.snapshot_policy", Value = "one_connector_then_fresh_snapshot" },
            new() { Name = "social_route.position_source", Value = "npcs.social_interaction.current_loaded_instance" }];
        if (scenario != "ordinary")
            visit.Parameters = [..visit.Parameters, new() { Name = "social_route.earliest_arrival_minute",
                Value = scenario == "no-time-margin" ? "485" : "760" }];
        if (scenario == "gift")
        {
            visit.OptionId = "social.gift_npc";
            visit.CandidateId = "social:gift:Alex:slot:1:(O)24:route:Farm:23,1";
            visit.SlotIndex = 1;
            visit.QualifiedItemId = "(O)24";
            visit.Parameters.Single(p => p.Name == "continuation.option_id").Value = visit.OptionId;
            visit.Parameters = [..visit.Parameters, new() { Name = "continuation.slot_index", Value = "1" },
                new() { Name = "continuation.qualified_item_id", Value = visit.QualifiedItemId }];
        }
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = world.StateHash, ExecutionMode = "training_singleplayer", GoalId = "goal.social.raise_friendships",
            UseJointCalendar = true, PlanDayClose = true, CompareOptionalLocalWork = true,
            CompareWorkBeforeSocialGate = scenario != "disabled",
            RequiredCandidateIds = scenario == "required" ? [visit.CandidateId] : [],
            PrimaryCandidateIds = [visit.CandidateId], RankedEventCandidates = scenario == "no-work" ? [visit] : [gather, visit]
        }, world, 600, scenario == "no-return-budget" ? 390 : 820, scenario == "no-energy-margin" ? 30 : 100, ledger);
        var accepted = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted"));
        var firstWork = local || scenario == "storage-first";
        Assert.Equal(firstWork ? gather.CandidateId : visit.CandidateId, accepted.CandidateId);
        Assert.Equal(local, accepted.Reasons.Contains(DailyPlanCompiler.SocialGateWork));
        Assert.Equal(visit.CandidateId, Assert.Single(plan.PrimaryCandidateIds!));
        Assert.Equal(firstWork ? "clear_obstacle" : "traverse_connector", plan.Steps.Last().Kind);
        if (local)
        {
            Assert.DoesNotContain(plan.Steps, step => step.Kind == "traverse_connector");
            var latest = int.Parse(plan.Steps[0].Parameters.Single(p => p.Name == PlannedDayClose.DispatchParameter).Value);
            Assert.True(latest >= 360 && latest + accepted.CandidateMinutes + 70 < 760);
        }
    }
}
