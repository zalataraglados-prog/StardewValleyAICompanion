using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    [Theory]
    [InlineData("material", true)]
    [InlineData("craft", true)]
    [InlineData("craft_reserved", false)]
    [InlineData("place", true)]
    [InlineData("place_blocks_exit", false)]
    [InlineData("place_spare", true)]
    [InlineData("place_two_slots", false)]
    [InlineData("place_at_edge", true)]
    [InlineData("place_obstructs_edge", false)]
    [InlineData("place_invalid_edge", false)]
    [InlineData("place_unknown_access", false)]
    [InlineData("other_material", true)]
    [InlineData("same_visit", true)]
    [InlineData("different_value", false)]
    [InlineData("different_exit", false)]
    [InlineData("different_house", false)]
    [InlineData("different_goal", false)]
    [InlineData("quest", false)]
    [InlineData("no_spare_time", false)]
    [InlineData("low_energy", false)]
    [InlineData("protected", false)]
    [InlineData("spare_slot", false)]
    [InlineData("short", false)]
    [InlineData("stack_full", false)]
    [InlineData("unknown_bag", false)]
    [InlineData("already_carried", false)]
    [InlineData("missing_recipe", false)]
    [InlineData("explicit", false)]
    [InlineData("lower_rank", false)]
    [InlineData("timed", false)]
    public void FirstStorageNeedsOneJobAndAFeasibleUncommittedVisit(string test, bool takeJob)
    {
        var input = test switch
        {
            "protected" => "active_reservation", "spare_slot" => "two_slots", "stack_full" => "stack_limit", _ => test
        };
        var craft = test.StartsWith("craft");
        var place = test.StartsWith("place");
        var (world, ledger, item) = StorageSlotFixture(craft ? "enough" : place ? "already_carried" : input);
        var (route, _) = DailyPlanRouteOriginTests.QuestMailFixture("approach");
        var exitX = test switch
        {
            "place_at_edge" or "place_obstructs_edge" => 24,
            "place_invalid_edge" => 25,
            _ => 23
        };
        var locations = JsonSerializer.SerializeToNode(route.State["locations"])!;
        if (exitX != 23)
        {
            var warp = locations["route_connectors"]!["value"]!["connectors"]![0]!.AsObject();
            warp["tile_x"] = exitX;
            warp.Remove("stand_tile_x");
            warp.Remove("stand_tile_y");
        }
        world.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var player = JsonSerializer.SerializeToNode(world.State["player"])!;
        foreach (var key in new[] { "location_id", "tile_x", "tile_y" })
            player[key] = JsonSerializer.SerializeToNode(route.State["player"].GetProperty(key));
        if (place && test != "place_unknown_access")
            world.State["current_location"] = JsonSerializer.SerializeToElement(new
            {
                chests = new { status = "available", value = new { schema_version = "storage_infrastructure.v1",
                    status = "available", scope_location_id = "Farm", access_points = Array.Empty<object>() } }
            });
        if (test == "place_two_slots")
            player["inventory_capacity"]!["value"]!["empty_slots"] = 2;
        else if (place && test != "place_spare")
        {
            player["inventory_capacity"]!["value"]!["empty_slots"] = 0;
            player["inventory_capacity"]!["value"]!["has_empty_slot"] = false;
        }
        world.State["player"] = JsonSerializer.SerializeToElement(player);
        ledger.SourceStateHash = world.StateHash = SnapshotHash.ComputeStateHash(world.State);
        var read = new StrategyCommitmentRead(world, _ => ledger);
        var gather = new PolicyEventCandidatePrediction
        {
            OptionId = "foraging.chop_wild_tree", Kind = "clear_obstacle_tile", CandidateId = "wood",
            LocationId = "Farm", TileX = 11, TileY = 2, EstimatedTicks = 1140, EnergyCost = 30,
            Rank = test == "lower_rank" ? 4 : 1, Available = true, TimelineStatus = "ready_now",
            ExpectedEffect = "move_to_adjacent=11,1;clear_completion_mode=wild_tree_removed",
            Parameters = [new() { Name = "stand_tile_x", Value = "11" }, new() { Name = "stand_tile_y", Value = "1" },
                new() { Name = "route_distance_tiles", Value = "1" },
                new() { Name = "tree_chop_guaranteed_minimum_outputs_json",
                    Value = JsonSerializer.Serialize(new[] { new { qualifiedItemId = item, quality = 0, quantityMin = 2 } }) }]
        };

        if (craft || place)
        {
            gather.OptionId = "farm.process_machines";
            gather.Kind = place ? "place_storage_item" : "craft_storage_item";
            gather.CandidateId = gather.Kind;
            gather.EnergyCost = 0;
            gather.EstimatedTicks = 60;
            gather.QualifiedItemId = "(BC)130";
            gather.Quantity = 1;
            gather.SlotIndex = place ? 3 : null;
            gather.TileX = place ? test is "place_blocks_exit" or "place_obstructs_edge" ? 12 : 11 : null;
            gather.TileY = place ? test is "place_blocks_exit" or "place_obstructs_edge" ? 1 : 2 : null;
            gather.ExpectedEffect = place ? "move_to_adjacent=11,1;storage_placed=true" : "craft_storage_item";
            gather.Parameters = [
                new() { Name = "grandpa_storage_support", Value = place ? "placement_pending" : "bootstrap_ordinary_storage" },
                new() { Name = "storage_demand_class", Value = "bootstrap_ordinary_storage" },
                new() { Name = "storage_role", Value = "ordinary_material" },
                new() { Name = "crafting_source", Value = "native_personal_crafting_menu" },
                new() { Name = "output_qualified_item_id", Value = "(BC)130" }, new() { Name = "output_count", Value = "1" },
                new() { Name = "material_reservation_guard_status", Value = test == "craft_reserved" ? "blocked" : "ready_no_active_material_reservations" },
                new() { Name = "inventory_slot_index", Value = "3" }, new() { Name = "inventory_stack_before", Value = "1" },
                new() { Name = "stand_tile_x", Value = "11" }, new() { Name = "stand_tile_y", Value = "1" },
                new() { Name = "route_distance_tiles", Value = "1" }];
            if (craft) gather.Parameters = gather.Parameters.Where(p => p.Name is not
                ("stand_tile_x" or "stand_tile_y" or "route_distance_tiles" or "inventory_slot_index" or
                 "inventory_stack_before")).ToArray();
        }

        var alternate = test is "same_visit" or "different_value" or "different_exit" or "different_house" or "different_goal";
        var first = StorageVisit("Alex", 2, alternate || test == "no_spare_time", exitX, test);
        var second = StorageVisit("Sam", 3, false, exitX, test);
        var result = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = world.StateHash, GoalId = "goal.social.raise_friendships",
            ExecutionMode = "training_singleplayer", PlanDayClose = true, CompareOptionalLocalWork = test != "explicit",
            RankedEventCandidates = alternate ? [gather, first, second] : [gather, first],
            PrimaryCandidateIds = alternate && test != "different_goal" ? [first.CandidateId, second.CandidateId] : [first.CandidateId]
        }, world, 600, 820, test == "low_energy" ? 30 : 100, ledger, read);
        var choice = Assert.Single(result.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Equal(takeJob ? gather.CandidateId : first.CandidateId, choice.CandidateId);
        Assert.Equal(takeJob, choice.Reasons.Contains("first_storage_before_visit_replan"));
        Assert.Equal(takeJob ? place || craft ? gather.Kind : "clear_obstacle" : "traverse_connector", result.Steps.Last().Kind);
        Assert.Contains(first.CandidateId, result.PrimaryCandidateIds!);
    }

    [Theory]
    [InlineData("different_house", true)]
    [InlineData("same_exit_limit", false)]
    [InlineData("within_exit", true)]
    [InlineData("other_purpose", false)]
    [InlineData("no_conflict", false)]
    [InlineData("missing_reserve", false)]
    [InlineData("missing_endpoint", false)]
    [InlineData("walk_to_box", false)]
    [InlineData("different_exit", false)]
    [InlineData("different_value", false)]
    [InlineData("timed", false)]
    [InlineData("quest", false)]
    public void OnlyBoundedEntryPreparationCanCompareAnotherHome(string test, bool allowed)
    {
        var first = StorageVisit("Alex", 2, false, 12, test);
        var other = StorageVisit("Sam", 3, false, 12, "different_house");
        if (test == "different_exit") other.TileX = 13;
        if (test == "different_value") other.Parameters.Single(p => p.Name == "expected_friendship_delta").Value = "10";
        if (test == "missing_endpoint") other.Parameters.Single(p => p.Name == "route.projected_end_x").Value = "";
        if (test == "quest") first.Parameters = [.. first.Parameters, new() { Name = "quest_candidate_id", Value = "intro" }];
        var deposit = new PolicyEventCandidatePrediction
        {
            Kind = "transfer_inventory_item", OptionId = "inventory.transfer_item",
            Parameters = [new() { Name = CandidateOptionAvailabilityEvaluator.TeacherStorage,
                Value = test == "other_purpose" ? "release_inventory_slot" : CandidateOptionAvailabilityEvaluator.EntryWorkSlot }]
        };
        static SmallModelPlanStep Exit(string reserve) => new()
        {
            Kind = "traverse_connector", EstimatedMinutes = 69,
            Parameters = [new() { Name = PlannedDayClose.ReserveParameter, Value = reserve }]
        };
        var direct = new SmallModelPlanEnvelope { Steps = [Exit("267")] };
        var alternative = new SmallModelPlanEnvelope
        {
            Steps = [new() { Kind = "move_to_tile", EstimatedMinutes = test == "walk_to_box" ? 1 : 0 },
                new() { Kind = "transfer_material", EstimatedMinutes = 8 },
                Exit(test switch { "missing_reserve" => "", "same_exit_limit" => "328", "within_exit" => "327", _ => "275" })],
            CandidateAudit = [new() { CandidateId = first.CandidateId, Decision = "skipped",
                Reasons = [test == "no_conflict" ? "other" : "projected_social_schedule_conflict"] }]
        };
        Assert.Equal(allowed, DailyPlanCompiler.FeasibleVisitQuote(first, other, deposit, direct, alternative));
    }

    private static PolicyEventCandidatePrediction StorageVisit(string npc, int rank, bool limited, int exitX, string test)
    {
        var visit = DailyPlanPrimaryGoalTests.Connector($"social:talk:{npc}:route:Farm:{exitX},1", "social.talk_npc", rank);
        visit.LocationId = "Farm";
        visit.TileX = exitX;
        visit.TileY = 1;
        var target = rank == 3 && test == "different_house" ? "Shop" : "Town";
        visit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        if (rank == 3 && test == "different_exit")
            visit.Parameters.Single(p => p.Name == "expected_arrival_tile_x").Value = "63";
        visit.Parameters = [..visit.Parameters, new() { Name = "npc_name", Value = npc },
            new() { Name = "continuation.npc_name", Value = npc }, new() { Name = "target_location", Value = target },
            new() { Name = "continuation.target_location", Value = target },
            new() { Name = "route.projected_end_map", Value = target }, new() { Name = "route.projected_end_x", Value = "64" },
            new() { Name = "route.projected_end_y", Value = "15" },
            new() { Name = "social_route.projected_followup_minutes", Value = "0" },
            new() { Name = "friendship_row_exists_before", Value = "true" }, new() { Name = "friendship_points_before", Value = "20" },
            new() { Name = "expected_friendship_delta", Value = rank == 3 && test == "different_value" ? "10" : "20" },
            new() { Name = "grandpa_friendship_deficit_before", Value = "1955" },
            new() { Name = "grandpa_friendship_deficit_after", Value = "1935" },
            new() { Name = "grandpa_binding_rule_id", Value = "grandpa.direct.raise_friendships" }];
        if (limited) visit.Parameters = [..visit.Parameters, new() { Name = "route.latest_first_finish_minute", Value = "395" }];
        if (test == "timed") visit.ClosesAt = 1800;
        if (test == "quest") visit.Parameters = [..visit.Parameters, new() { Name = "quest_candidate_id", Value = "intro" }];
        return visit;
    }
}
