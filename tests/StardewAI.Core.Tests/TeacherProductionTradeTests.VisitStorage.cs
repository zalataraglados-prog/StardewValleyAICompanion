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

    [Theory]
    [InlineData("gather", true)]
    [InlineData("craft", true)]
    [InlineData("place", true)]
    [InlineData("same_gate_limit", false)]
    [InlineData("just_inside", true)]
    [InlineData("no_tool_trip", false)]
    [InlineData("duplicate_reserve", false)]
    [InlineData("unrelated_action", false)]
    [InlineData("missing_duration", false)]
    [InlineData("other_map", false)]
    [InlineData("lower_rank", false)]
    [InlineData("no_schedule_conflict", false)]
    [InlineData("mismatched_job", false)]
    [InlineData("required_introduction", false)]
    [InlineData("different_reward", false)]
    public void FirstChestWorkCanUseAnotherHouseOnlyWithinTheSharedTrip(string test, bool allowed)
    {
        var first = StorageVisit("Alex", 2, false, 12, "direct");
        var other = StorageVisit("Sam", 3, false, 12, "different_house");
        if (test == "required_introduction")
            first.Parameters = [.. first.Parameters, new() { Name = "quest_candidate_id", Value = "intro" }];
        if (test == "different_reward") other.Parameters.Single(p => p.Name == "expected_friendship_delta").Value = "10";
        var job = test switch
        {
            "craft" => "craft_storage_item", "place" => "place_storage_item",
            "unrelated_action" => "sell_to_shop", _ => "clear_obstacle"
        };
        var prep = new PolicyEventCandidatePrediction
        {
            Available = true, TimelineStatus = "ready_now", Rank = test == "lower_rank" ? 2 : 1,
            LocationId = test == "other_map" ? "Town" : "Farm",
            Kind = job == "clear_obstacle" ? "clear_obstacle_tile" : job,
            OptionId = job == "clear_obstacle" ? "foraging.chop_wild_tree" : "farm.process_machines"
        };
        static SmallModelPlanStep Exit(int minutes, string reserve) => new()
        {
            Kind = "traverse_connector", EstimatedMinutes = minutes,
            Parameters = [new() { Name = PlannedDayClose.ReserveParameter, Value = reserve }]
        };
        var direct = new SmallModelPlanEnvelope { Steps = [Exit(42, "267")] };
        var exit = Exit(60, test switch { "same_gate_limit" => "291", "just_inside" => "290", _ => "275" });
        if (test == "duplicate_reserve") exit.Parameters = [exit.Parameters[0], exit.Parameters[0]];
        var work = new SmallModelPlanStep
        {
            Kind = test == "mismatched_job" ? "place_storage_item" : job,
            EstimatedMinutes = test == "missing_duration" ? null : 27
        };
        var pair = new SmallModelPlanEnvelope
        {
            Steps = test == "craft" ? [work, exit] : [new() { Kind = "move_to_tile", EstimatedMinutes = 19 }, work, exit],
            CandidateAudit = [new() { CandidateId = first.CandidateId, Decision = "skipped",
                Reasons = [test == "no_schedule_conflict" ? "other" : "projected_social_schedule_conflict"] }]
        };
        Assert.Equal(allowed, DailyPlanCompiler.FeasibleVisitQuote(first, other, prep, direct, pair,
            firstStorageTrip: test != "no_tool_trip"));
    }

    [Theory]
    [InlineData("entry", true)]
    [InlineData("no_intro", false)]
    [InlineData("other_intro", false)]
    [InlineData("other_hop", false)]
    [InlineData("other_entry", false)]
    [InlineData("later_entry", false)]
    [InlineData("wrong_script", false)]
    [InlineData("not_next", false)]
    [InlineData("duplicate", false)]
    [InlineData("unavailable", false)]
    [InlineData("known", false)]
    [InlineData("new_fallback", false)]
    [InlineData("timed", false)]
    public void EntryUsesOnlyTheHigherRankedIntroductionOnTheMissedHop(string test, bool expected)
    {
        Assert.True(VanillaBasicQuestEventRouteCatalog.TryGet("13", "Quest", out var route));
        var fallback = StorageVisit("Sam", 8, false, 12, test);
        static void Set(PolicyEventCandidatePrediction r, string key, string value) =>
            r.Parameters.Single(p => p.Name == key).Value = value;
        if (test == "new_fallback") Set(fallback, "friendship_row_exists_before", "false");
        PolicyEventCandidatePrediction Person(string npc, int rank)
        {
            var row = StorageVisit(npc, rank, false, 12, "direct");
            Set(row, "expected_target_location", "Beach");
            Set(row, "target_location", "FishShop");
            Set(row, "continuation.target_location", "FishShop");
            Set(row, "friendship_row_exists_before", test == "known" ? "true" : "false");
            return row;
        }

        var visit = Person("Willy", 7);
        var intro = Person(test == "other_intro" ? "Alex" : "Willy", 6);
        intro.CandidateId = "quest:9:SocializeQuest:bound:" + intro.CandidateId;
        intro.OptionId = "quest.advance";
        Set(intro, "continuation.option_id", "quest.advance");
        intro.Parameters = [..intro.Parameters, new() { Name = "quest_candidate_id", Value = "quest:9:SocializeQuest" },
            new() { Name = "continuation.quest_candidate_id", Value = "quest:9:SocializeQuest" },
            new() { Name = "quest_family", Value = "ordinary_quest" }, new() { Name = "quest_id", Value = "9" },
            new() { Name = "quest_runtime_type", Value = "SocializeQuest" },
            new() { Name = "quest_next_action", Value = "greet_npcs" }, new() { Name = "quest_interaction_kind", Value = "report" }];
        if (test == "other_hop") intro.TileX = 13;

        var entry = DailyPlanPrimaryGoalTests.Connector("quest:13:Quest:bound:route:Farm:12,1:warp:to=Beach:arrival=64,15",
            "quest.advance", test == "later_entry" ? 9 : 2);
        entry.Available = test != "unavailable";
        entry.LocationId = visit.LocationId;
        entry.TileX = test == "other_entry" ? 11 : visit.TileX;
        entry.TileY = visit.TileY;
        Set(entry, "expected_target_location", "Beach");
        entry.Parameters = [..entry.Parameters, new() { Name = "quest_id", Value = "13" },
            new() { Name = "quest_runtime_type", Value = "Quest" }, new() { Name = "quest_family", Value = "ordinary_quest" },
            new() { Name = "quest_candidate_id", Value = "quest:13:Quest" },
            new() { Name = "quest_next_action", Value = "trigger_location_event" },
            new() { Name = "quest_target_location", Value = "Beach" },
            new() { Name = "quest_route_remaining_connector_count", Value = test == "not_next" ? "2" : "1" },
            new() { Name = "quest_event_id", Value = route.EventId },
            new() { Name = "quest_event_required_mail_id", Value = route.RequiredMailId },
            new() { Name = "quest_event_script_sha256", Value = test == "wrong_script" ? "other" : route.ScriptSha256 },
            new() { Name = "quest_event_start_time_inclusive", Value = "600" },
            new() { Name = "quest_event_end_time_inclusive", Value = "1710" }];
        PolicyEventCandidatePrediction[] rows = [entry, visit, fallback];
        if (test != "no_intro") rows = [..rows, intro];
        if (test == "duplicate") rows = [..rows, entry];
        Assert.Same(expected ? entry : null, DailyPlanCompiler.EntryBeforeVisit(rows, visit.CandidateId, fallback, route));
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
