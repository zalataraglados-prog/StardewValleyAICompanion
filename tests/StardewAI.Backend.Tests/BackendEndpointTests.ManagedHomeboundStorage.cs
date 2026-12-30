using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ManagedStorageFrame(string scenario, int wood, bool carrying)
    {
        var frame = ManagedLastLeg(scenario switch
        {
            "menu" or "late" or "unknown" or "blocked" => scenario,
            "carry_blocked" => "blocked",
            _ => "none"
        });
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        var slots = new JsonArray();
        var empty = scenario == "room" ? 2 : scenario == "full" || carrying ? 0 : 1;
        for (var i = 0; i < 12 - empty; i++)
        {
            var chest = carrying && i == 11;
            var id = i == 0 ? "388" : chest ? "130" : "390";
            slots.Add(JsonSerializer.SerializeToNode(new { slot_index = i, item_id = id,
                qualified_item_id = (chest ? "(BC)" : "(O)") + id, stack = i == 0 ? wood : chest ? 1 : 999,
                maximum_stack_size = 999, quality = 0, is_empty = false, can_be_shipped = false,
                runtime_type = "StardewValley.Object" }));
        }
        player["inventory"] = Field(slots);
        player["inventory_capacity"] = Field(new { empty_slots = empty, has_empty_slot = empty > 0,
            max_items = 12, occupied_item_stacks = slots.Count });
        player["multiplayer_runtime"] = Field(new { local_player_id = "1", context_is_main_player = true,
            context_is_multiplayer = false, game_is_server = false, original_server_active = false,
            farmers = new[] { new { player_id = "1" } } });
        var chestRow = new
        {
            inventory_slot_index = 11, item_id = "130", qualified_item_id = "(BC)130", display_name = "Chest",
            stack = 1, runtime_type = "StardewValley.Object", placed_runtime_type = "StardewValley.Objects.Chest",
            native_storage_branch = "native_object_placement_normal_chest", special_chest_type = "None",
            actual_capacity = 36, global_inventory_id = "", ordinary_material_storage = true,
            shared_global_storage = false, shipping_storage = false, fridge_storage = false,
            locations = new[] { new { location_id = "Farm", location_is_current = true, location_runtime_type = "StardewValley.Farm",
                placement_probe_status = "native_legal_tiles_available", static_legal_tile_count = 1,
                static_legal_tile_ranges = new[] { new { y = 8, start_x = 8, end_x = 8 } } } }
        };
        player["storage_placement"] = Field(new { schema_version = "storage_placement.v1",
            projection_status = "complete_inventory_player_chests_across_persistent_player_locations",
            static_projection_fingerprint = "storage-placement:8-8", rows = carrying ? new[] { chestRow } : [] });
        if (!carrying)
            player["storage_crafting"] = Field(new { schema_version = "storage_crafting.v1",
                projection_status = "complete_known_storage_recipe_projection", rows = new[] { new {
                    recipe_name = "Chest", times_crafted = 0, output_selection_status = "exact_single_native_storage_output",
                    output_item_id = "130", output_qualified_item_id = "(BC)130", output_count_per_craft = 1,
                    native_storage_branch = "native_object_placement_normal_chest", special_chest_type = "None",
                    actual_capacity = 36, ordinary_material_storage = true,
                    ingredient_rows = new[] { new { requirement_id_or_category = "388", required_count = 50,
                        available_count_before_this_ingredient = wood, satisfied = true, reverse_slot_consumption_plan =
                            new[] { new { slot_index = 0, qualified_item_id = "(O)388", amount = 50 } } } },
                    workbench_crafting_sources = Array.Empty<object>(), has_ingredients_for_one = true,
                    craftable_count_from_player_inventory = 1,
                    output_inventory_acceptance_after_material_consumption = empty > 0,
                    craft_candidate_status = "ready_for_native_personal_crafting_menu"
                } } });
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        if (scenario == "drop")
            here["debris"] = DropFrame().State["current_location"].GetProperty("debris").Deserialize<JsonObject>();
        if (scenario != "missing_access")
            here["chests"] = Field(new { schema_version = "storage_infrastructure.v1", status = "available",
                scope_location_id = "Farm", access_points = Array.Empty<object>() });
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        if (carrying)
        {
            var menus = frame.State["menus"].Deserialize<JsonObject>()!;
            menus["menu_specific_state"] = Field(new { type = "none" });
            menus["sleep_prompt_context"] = Field(new { prompt_open = false });
            frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
            if (scenario != "no_stand")
            {
                var maps = frame.State["locations"].Deserialize<JsonObject>()!;
                var edge = maps["route_graph"]!["value"]!["edges"]![0]!;
                var door = maps["route_connectors"]!["value"]!["connectors"]![0]!;
                foreach (var row in new[] { edge, door })
                {
                    row["kind"] = "building_door";
                    row["building_type"] = "Farmhouse";
                    row["building_tile_x"] = 11;
                    row["building_tile_y"] = 4;
                }
                door["stand_tile_x"] = 16;
                door["stand_tile_y"] = 7;
                frame.State["locations"] = JsonSerializer.SerializeToElement(maps);
            }
        }
        if (carrying && scenario != "lower_rank")
        {
            var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
            npcs["social_interaction"]!["value"]![0]!["talked_to_today"] = true;
            frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        }
        var farm = frame.State["farm"].Deserialize<JsonObject>()!;
        farm["machines"] = Field(Array.Empty<object>());
        farm["chests"] = Field(new { schema_version = "storage_infrastructure.v1", status = "available",
            source_graph_schema_version = "material_inventory_graph.v1", source_graph_player_id = 1,
            inventory_node_reference = "farm.material_inventory_graph.inventory_nodes[node_id]",
            content_duplication_policy = "reference_canonical_material_graph_nodes", access_points = Array.Empty<object>() });
        farm["material_inventory_graph"] = Field(new { schema_version = "material_inventory_graph.v1",
            status = "available", player_id = 1, inventory_nodes = new[] { new { node_id = "player:1",
                inventory_kind = "player_inventory", supply_state = "available", owner_player_id = 1,
                ownership_class = "actor_owned", actor_use_authorized = true, capacity = 12, location_id = "Farm", slots } } });
        frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("craft", 52, "executor.craft_storage_item")]
    [InlineData("craft", 59, "executor.craft_storage_item")]
    [InlineData("carry", 2, "executor.place_storage")]
    [InlineData("missing_access", 2, null)]
    [InlineData("carry_blocked", 2, null)]
    [InlineData("lower_rank", 2, null)]
    [InlineData("no_stand", 2, null)]
    [InlineData("room", 52, null)]
    [InlineData("full", 52, null)]
    [InlineData("drop", 52, "executor.pickup_debris")]
    [InlineData("reserved", 52, null)]
    [InlineData("unknown", 52, null)]
    [InlineData("blocked", 52, null)]
    [InlineData("menu", 52, null)]
    [InlineData("late", 52, null)]
    [InlineData("explicit", 52, null)]
    [InlineData("mandatory", 52, null)]
    public async Task ManagedHomeboundStorageRequiresFreshSingleJobAndRealReturn(string scenario, int wood, string? expected)
    {
        var repo = new InMemoryStrategyCommitmentRepository();
        using var app = SocialRecoveryApp(repo);
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        if (scenario == "explicit") options.RequireStructuredPolicy = true;
        var frame = ManagedStorageFrame(scenario, wood,
            scenario is "carry" or "carry_blocked" or "missing_access" or "lower_rank" or "no_stand");
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        if (scenario == "reserved")
        {
            var held = repo.UpsertMaterial(frame, new()
            {
                StateHash = frame.StateHash, ExpectedLedgerRevision = repo.Get(frame).Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "craft", NodeId = "player:1",
                SlotIndex = 0, QualifiedItemId = "(O)388", Quantity = 3
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
        }
        var drop = scenario == "drop" ? CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(
            DropFrame("empty"), frame, ProducingWork()) : null;
        if (scenario == "drop") Assert.NotNull(drop);
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var step = CloseStep(scenario == "mandatory" ? CropTeacherRunStageKinds.ExecuteCropBatch : CropTeacherRunStageKinds.RouteHome);
        var method = program.GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
            method.Invoke(null, [http, options, frame, step, Array.Empty<JsonObject>(), true,
                (Func<bool, EventCandidate?>)(_ => drop), true])!;
        if (expected is null)
        {
            Assert.Null(result);
            return;
        }

        Assert.NotNull(result);
        var (plan, ranking, lease) = result.Value;
        var selected = Assert.Single(lease.Candidates);
        var row = selected.RankedCandidate.Deserialize<PolicyEventCandidatePrediction>()!;
        if (drop is not null) Assert.Equal(drop.CandidateId, selected.CandidateId);
        else
        {
            Assert.Equal(1, row.Rank);
            Assert.Equal("farm.process_machines", selected.OptionId);
            Assert.Equal("retained_return_only_quote_independent_local_work", (string?)ranking["goal_resolution_binding_filter"]?["policy"]);
        }
        Assert.False(DailyPlanCompiler.IsHomeboundWork(frame, plan.Deserialize<SmallModelPlanEnvelope>()!, row));
        var refresh = program.GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, _, queue, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, frame.StateHash, (string)plan["goal_id"]!, selected, null, true])!;
        Assert.Equal("pending", (string?)queue["status"]);
        var item = queue["items"]!.AsArray().Last()!.AsObject();
        Assert.Equal(expected, (string?)item["option_id"]);
        if (expected is not ("executor.craft_storage_item" or "executor.place_storage")) return;

        // Exercise the same command -> request -> native evidence check as the managed run.
        var build = program.GetMethod("BuildExecutionRequest", BindingFlags.NonPublic | BindingFlags.Static)!;
        var request = (TrainingExecutionRequest)build.Invoke(null,
            [options, item, frame.StateHash, (string)queue["queue_id"]!, selected.OptionId])!;
        Assert.Equal(expected, request.OptionId);
        var command = item["normalized_command"]!.Deserialize<NormalizedCommand>()!;
        var verify = typeof(NativeExecutionFrameReader).GetMethod("ValidateWireParameters",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        verify.Invoke(null, [JsonSerializer.SerializeToElement(request), command]);
        Assert.Equal("native_object_placement_normal_chest", request.NativeStorageBranch);
        Assert.Equal("None", request.SpecialChestType);
        Assert.Equal(36, request.ExpectedStorageCapacity);
        Assert.Equal("ordinary_material", request.StorageRole);
    }
}
