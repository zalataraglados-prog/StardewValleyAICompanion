using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class DonationReservationTests
{
    private const string Center = "community_center.donate_bundle_items";
    private const string CenterGoal = "goal.world_progress.complete_community_center";

    private static SnapshotEnvelope CenterFrame(bool remote, int stack, int required, bool alternative)
    {
        var s = CommunityCenterDonationMainlineTests.Snapshot(1);
        if (remote) s = CommunityCenterDonationMainlineTests.RemoteSnapshot(s);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var slots = player["inventory"]!["value"]!.AsArray();
        var progress = JsonSerializer.SerializeToNode(s.State["world_progress"])!;
        var bundle = progress["community_center"]!["value"]!["bundle_rows"]![0]!;
        var candidates = bundle["donation_candidates"]!.AsArray();
        var c = candidates[0]!;
        int grade = required == 5 ? 2 : 0;
        var ids = grade == 2 ? new[] { "24", "254", "276", "270" } : new[] { "24", "188", "190", "192" };
        bundle["ingredients"] = JsonSerializer.SerializeToNode(ids.Select((id, index) => new {
            ingredient_index = index, item_id_or_category = id, required_stack = required,
            minimum_quality = grade, completed = index == 1 }));
        bundle["bundle_id"] = grade == 2 ? 3 : 0;
        bundle["bundle_data_key"] = grade == 2 ? "Pantry/3" : "Pantry/0";
        bundle["required_slot_count"] = grade == 2 ? 3 : 4;
        c["ingredient_index"] = 0;
        c["quality"] = grade;
        c["required_stack"] = required;
        c["stack_before"] = stack;
        c["stack_after"] = stack - required;
        c["inventory_item_total_before"] = alternative ? stack * 2 : stack;
        c["inventory_item_total_after"] = alternative ? stack * 2 - required : stack - required;
        slots[0]!["stack"] = stack;
        slots[0]!["quality"] = grade;
        if (alternative)
        {
            slots.Add(slots[0]!.DeepClone());
            slots[1]!["slot_index"] = 1;
            candidates.Add(c.DeepClone());
            candidates[1]!["inventory_slot_index"] = 1;
        }
        s.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        return s;
    }

    [Theory]
    [InlineData(false, 1, 1, 1, false)]
    [InlineData(true, 1, 1, 1, false)]
    [InlineData(false, 5, 5, 5, false)]
    [InlineData(false, 6, 5, 2, false)]
    [InlineData(true, 6, 5, 2, false)]
    [InlineData(false, 6, 5, 1, true)]
    [InlineData(true, 6, 5, 1, true)]
    public void BundleUsesOnlyUnreservedUnits(bool remote, int stack, int required, int reserved, bool allowed)
    {
        var s = CenterFrame(remote, stack, required, false);
        Verify(s, Center, remote ? "executor.traverse_connector" : "executor.donate_community_center_item",
            0, reserved, allowed, CenterGoal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BundleSelectsTheOtherStackOnDepartureAndArrival(bool remote)
    {
        var s = CenterFrame(remote, 1, 1, true);
        var ledger = Hold(s, 0, 1, CenterGoal);
        var plan = Plan(s, Center, ledger, CenterGoal);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, s, ledger).Items);
        Assert.Equal("pending", item.Status);
        Assert.Equal("1", item.NormalizedCommand.Parameters.Single(p =>
            p.Name == (remote ? "continuation.inventory_slot_index" : "inventory_slot_index")).Value);
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(2, 2, false)]
    [InlineData(2, 1, true)]
    public void FieldOfficeConsumesExactlyOnePiece(int stack, int reserved, bool allowed)
    {
        var s = DonationTestSources.FieldOffice(false, 5);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        player["inventory"]!["value"]![0]!["stack"] = stack;
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        var progress = JsonSerializer.SerializeToNode(s.State["world_progress"])!;
        var candidate = progress["island_field_office"]!["value"]!["donation_candidates"]![0]!;
        candidate["stack_before"] = stack;
        candidate["stack_after"] = stack - 1;
        s.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        Verify(s, "island.field_office_donate", "executor.donate_field_office_piece", 0, reserved, allowed);
    }

    private static SnapshotEnvelope DeliveryFrame(bool npc, int stack, int target, bool alternative = false)
    {
        var state = JsonNode.Parse(npc ? DonationTestSources.NpcDelivery : DonationTestSources.OrderBox)!;
        var player = state["player"]!;
        var slots = player["inventory"]!["value"]!.AsArray();
        slots[0]!["stack"] = stack;
        if (alternative)
        {
            slots.Add(slots[0]!.DeepClone());
            slots[1]!["slot_index"] = 3;
        }
        if (npc)
        {
            state["quests"]!["active_quests"]!["value"]![0]!["per_type_fields"]!["target_count"] = target;
            player["tile_x"] = Field(9);
            player["tile_y"] = Field(10);
            player["current_tool_index"] = Field(2);
            state["locations"] = new JsonObject
            {
                ["collision_grid"] = Field(new { location_id = "ScienceHouse", width = 40, height = 30, notable_tiles = new int[0] }),
                ["route_action_branch_coverage"] = Field(new { rows = new int[0] })
            };
            var row = state["npcs"]!["social_interaction"]!["value"]![0]!;
            row["friendship_points"] = 100;
            row["talked_to_today"] = false;
            row["expected_talk_friendship_delta_complete"] = true;
            row["expected_talk_friendship_delta"] = 20;
            row["expected_talk_friendship_points_after"] = 120;
        }
        return new SnapshotEnvelope { State = state.Deserialize<Dictionary<string, JsonElement>>()! };
    }

    private static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;

    [Theory]
    [InlineData(false, 4, 3, 2, false)]
    [InlineData(false, 4, 3, 1, true)]
    [InlineData(false, 2, 3, 1, false)]
    [InlineData(true, 1, 1, 1, false)]
    [InlineData(true, 25, 25, 25, false)]
    [InlineData(true, 26, 25, 2, false)]
    [InlineData(true, 26, 25, 1, true)]
    public void DeliveryRespectsNativeQuantity(bool npc, int stack, int target, int reserved, bool allowed)
    {
        Verify(DeliveryFrame(npc, stack, target), "quest.advance",
            npc ? "executor.quest_npc_interact" : "executor.quest_drop_box_donate", 2, reserved, allowed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeliveryCanUseAFreeMatchingStack(bool npc)
    {
        var s = DeliveryFrame(npc, 3, 3, true);
        var ledger = Hold(s, 2, 3, "");
        var plan = Plan(s, "quest.advance", ledger, "");
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        var item = Assert.Single(queue.Items.Where(i => i.OptionId ==
            (npc ? "executor.quest_npc_interact" : "executor.quest_drop_box_donate")));
        Assert.Equal("pending", queue.Status);
        Assert.Equal("3", item.NormalizedCommand.Parameters.Single(p => p.Name == "slot_index").Value);
    }

    [Theory]
    [InlineData(12, 12, false)]
    [InlineData(13, 2, false)]
    [InlineData(13, 1, true)]
    public void CompletedCollectionDoesNotAuthorizeUsingReservedJuice(int stack, int reserved, bool allowed)
    {
        var state = JsonNode.Parse(DonationTestSources.OrderBox)!;
        var order = state["quests"]!["special_orders"]!["value"]![0]!;
        order["quest_key"] = "Pam";
        order["is_island_order"] = 0;
        var objectives = order["objectives"]!.AsArray();
        var tags = new[] { "juice_item, preserve_sheet_index_192" };
        objectives[0] = JsonSerializer.SerializeToNode(new
        {
            current_count = 12, max_count = 12, runtime_type = "CollectObjective", complete = true,
            per_type_fields = new { available = true, acceptable_context_tag_sets = tags }
        });
        objectives[1]!["max_count"] = 12;
        var fields = objectives[1]!["per_type_fields"]!;
        fields["acceptable_context_tag_sets"] = JsonSerializer.SerializeToNode(tags);
        fields["drop_box"] = "PamKitchen";
        fields["drop_box_game_location"] = "Trailer";
        fields["resolved_drop_box_game_location"] = "Trailer";
        state["player"]!["inventory"]!["value"]![0] = JsonSerializer.SerializeToNode(new
        {
            slot_index = 2, item_id = "350", qualified_item_id = "(O)350", stack, is_empty = false,
            context_tags = new[] { "juice_item", "preserve_sheet_index_192" }
        });
        state["player"]!["location_id"]!["value"] = "Trailer";
        state["locations"]!["collision_grid"]!["value"]!["location_id"] = "Trailer";
        state["current_location"]!["map"]!["value"]!["location_id"] = "Trailer";
        var tile = state["current_location"]!["drop_box_action_tiles"]!["value"]![0]!;
        tile["action"] = "DropBox PamKitchen";
        tile["box_id"] = "PamKitchen";
        var s = new SnapshotEnvelope { State = state.Deserialize<Dictionary<string, JsonElement>>()! };
        Verify(s, "quest.advance", "executor.quest_drop_box_donate", 2, reserved, allowed);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void SpecialDeliveryUsesOnlyTheRemainingObjective(int reserved, bool allowed)
    {
        var s = DeliveryFrame(true, 4, 3);
        var quests = JsonSerializer.SerializeToNode(s.State["quests"])!;
        quests["active_quests"]!["value"] = new JsonArray();
        quests["special_orders"]!["value"] = JsonSerializer.SerializeToNode(new[] { new
        {
            quest_key = "Delivery", quest_name = "Delivery", quest_state = "InProgress",
            objectives = new[] { new { runtime_type = "DeliverObjective", current_count = 2, max_count = 5,
                per_type_fields = new { available = true, target_name = "Robin", acceptable_context_tag_sets = new[] { "item_wood" } } } }
        } });
        s.State["quests"] = JsonSerializer.SerializeToElement(quests);
        Verify(s, "quest.advance", "executor.quest_npc_interact", 2, reserved, allowed);
    }

    [Theory]
    [InlineData("IslandFieldOffice", 2, false)]
    [InlineData("IslandFieldOffice", 1, true)]
    [InlineData("QiNutRoom", 2, false)]
    [InlineData("QiNutRoom", 1, true)]
    [InlineData("ScienceHouse", 2, false)]
    [InlineData("ScienceHouse", 1, true)]
    public void DepartureRetainsTheSameConsumptionQuote(string target, int reserved, bool allowed)
    {
        var piece = target == "IslandFieldOffice";
        var s = piece ? DonationTestSources.FieldOffice(false, 5) : DeliveryFrame(target == "ScienceHouse", 4, 3);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        player["location_id"]!["value"] = "Town";
        player["tile_x"]!["value"] = 9;
        player["tile_y"]!["value"] = 10;
        player["energy"] = Field(270);
        // The social route requires an empty hand, unlike the local quest terminal.
        player["current_tool_index"] = Field(0);
        player["active_object_qualified_id"] = Field("");
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        if (piece)
        {
            var progress = JsonSerializer.SerializeToNode(s.State["world_progress"])!;
            var office = progress["island_field_office"]!["value"]!;
            office["is_current_location"] = false;
            office["donation_candidates"]![0]!["action_status"] = "route_to_field_office_required";
            s.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        }
        s.State["time"] = JsonSerializer.SerializeToElement(new { time = Field(900) });
        s.State["locations"] = JsonSerializer.SerializeToElement(new
        {
            collision_grid = Field(new { location_id = "Town", width = 40, height = 30, notable_tiles = Array.Empty<object>() }),
            route_graph = Field(new { status = "complete", edges = new[] { new
            {
                kind = "action_warp", from_location = "Town", from_x = 10, from_y = 10,
                target_location = target, target_x = 5, target_y = 8, resolved = true
            } } }),
            route_connectors = Field(new { location_id = "Town", connectors = new[] { new
            {
                kind = "action_warp", tile_x = 10, tile_y = 10, target_location = target, target_x = 5, target_y = 8,
                source_property = "Buildings.Action", action = "Warp 5 8 " + target, resolved = true
            } } }),
            route_gate_context = Field(new { location_id = "Town", action_gates = new[] { new { tile_x = 10, tile_y = 10, allowed_now = true } } }),
            route_action_branch_coverage = Field(new { rows = Array.Empty<object>() })
        });
        Verify(s, piece ? "island.field_office_donate" : "quest.advance", "executor.traverse_connector",
            piece ? 0 : 2, reserved, allowed);
    }

    internal static void Verify(SnapshotEnvelope s, string option, string executor, int slot, int reserved,
        bool allowed, string goal = "")
    {
        var ledger = Hold(s, slot, reserved, goal);
        var plan = Plan(s, option, null, goal);
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, s);
        var item = Assert.Single(queue.Items.Where(i => i.OptionId == executor));
        Assert.Equal("pending", queue.Status);
        var guard = new ActionQueueDispatchReadinessService();
        Assert.Equal(allowed, guard.Evaluate(queue, item, ledger, s.StateHash, s).Ready);
        Assert.Equal(allowed, guard.Evaluate(queue, item, ledger, s.StateHash).Ready);
        Assert.Equal(allowed, compiler.Compile(plan, s, ledger).Status == "pending");
        var updated = Plan(s, option, ledger, goal);
        if (!allowed) Assert.Empty(updated.Steps);
        else Assert.Equal("pending", compiler.Compile(updated, s, ledger).Status);

        var released = new MaterialReservationLedgerService().Cancel(ledger, s, "held", new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
        }, "2026-01-01T00:01:00Z");
        Assert.True(released.Accepted);
        var ready = guard.Evaluate(queue, item, released.Ledger!, s.StateHash, s);
        Assert.Equal("ready", ready.Status);
        Assert.Equal("pending", compiler.Compile(Plan(s, option, released.Ledger, goal), s, released.Ledger).Status);
    }

    internal static SmallModelPlanEnvelope Plan(SnapshotEnvelope s, string option, StrategyCommitmentLedger? ledger, string goal)
    {
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], true, ledger);
        var ranked = new EventCandidateRanker().Rank(new(), available, goal);
        return new DailyPlanCompiler().Compile(ranked, s.StateHash, goal);
    }

    internal static StrategyCommitmentLedger Hold(SnapshotEnvelope s, int slot, int reserved, string goal)
    {
        s.SaveId = new() { Status = "available", Value = "donor" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        var slots = s.State["player"].GetProperty("inventory").GetProperty("value").EnumerateArray().ToArray();
        s.State["farm"] = JsonSerializer.SerializeToElement(new { material_inventory_graph = new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
                inventory_nodes = new[] { new { node_id = "player:123", inventory_kind = "player",
                    supply_state = "available", actor_use_authorized = true, slots } } } } });
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var held = new MaterialReservationLedgerService().Upsert(null, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held",
            SourceDecisionId = "different", GoalId = goal.Length > 0 ? goal : "other", Purpose = "later",
            NodeId = "player:123", SlotIndex = slot, Quantity = reserved,
            QualifiedItemId = slots.Single(row => row.GetProperty("slot_index").GetInt32() == slot)
                .GetProperty("qualified_item_id").GetString()!
        }, "2026-01-01T00:00:00Z");
        Assert.True(held.Accepted, string.Join(",", held.Errors));
        return held.Ledger!;
    }
}
