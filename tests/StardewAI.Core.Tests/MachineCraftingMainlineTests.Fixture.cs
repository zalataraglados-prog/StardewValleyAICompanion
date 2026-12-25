using System.Text.Json;
using StardewAI.Contracts.State;

namespace StardewAI.Core.Tests;

public sealed partial class MachineCraftingMainlineTests
{
    internal static SnapshotEnvelope Snapshot(
        int timesCrafted,
        bool ready,
        int potentialInputs = 1,
        bool includeQuest = false,
        int cropDaysUntilHarvest = -1,
        int processMinutes = 1000,
        int placedMachineCount = 0,
        string recipeName = "Keg",
        string machineQualifiedId = "(BC)12",
        string machineItemId = "12",
        string inputQualifiedId = "(O)262",
        string inputItemId = "262",
        string predictedOutputQualifiedId = "(O)346",
        string predictedOutputItemId = "346",
        string predictedPreservedItemId = "",
        bool includeRaccoonRequest = false,
        int totalDays = 0,
        bool includeStaticFruitTrigger = false,
        string triggerCondition = "",
        int machineAdditionalConsumedCount = 0)
    {
        var status = ready ? "ready_for_native_personal_crafting_menu" : "blocked_output_cannot_fit_after_material_consumption";
        var stateJson = """
        {
          "player": {
            "location_id": {"value":"FarmHouse","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[{"slot_index":0,"item_id":"388","qualified_item_id":"(O)388","stack":30,"quality":0,"maximum_stack_size":999,"is_empty":false},{"slot_index":1,"item_id":"390","qualified_item_id":"(O)390","stack":1,"quality":0,"maximum_stack_size":999,"is_empty":false}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory_capacity": {"value":{"occupied_stacks":2,"empty_slots":0,"has_empty_slot":false},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "machine_crafting": {"value":{"projection_status":"complete_known_machine_recipe_projection","rows":[{
              "recipe_name":"RECIPE_NAME","times_crafted":TIMES_CRAFTED,"output_selection_status":"exact_single_machine_output","output_item_id":"MACHINE_ITEM_ID","output_qualified_item_id":"MACHINE_QUALIFIED_ID","output_count_per_craft":1,"output_context_tags":["item_machine"],"output_machine_data":{"status":"available","additional_consumed_item_count":MACHINE_ADDITIONAL_COUNT,"additional_consumed_items":[],"prevent_time_pass_count":0,"ready_time_modifier_count":0,"only_complete_overnight":false,"output_rules":[{"minutes_until_ready":PROCESS_MINUTES,"triggers":MACHINE_TRIGGERS,"output_item":{"item_id":"PREDICTED_OUTPUT_ITEM_ID","qualified_item_id":"PREDICTED_OUTPUT_QUALIFIED_ID","preserve_id":"PREDICTED_PRESERVED_ITEM_ID"}}]},
              "ingredient_rows":[{"requirement_id_or_category":"388","required_count":30,"available_count_before_this_ingredient":30,"satisfied":true,"reverse_slot_consumption_plan":[{"slot_index":0,"qualified_item_id":"(O)388","amount":30,"unit_sale_price":2,"sell_to_store_price":2,"total_sale_value":60}]}],
              "has_ingredients_for_one":true,"craftable_count_from_player_inventory":1,"potential_loadable_input_count":POTENTIAL_INPUTS,"potential_loadable_inputs":POTENTIAL_ROWS,"output_inventory_acceptance_after_material_consumption":READY,"craft_candidate_status":"STATUS"
            }]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm": {
            "crops":{"value":CROP_ROWS,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "machines":{"value":MACHINE_ROWS,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "material_inventory_graph":{"value":{"schema_version":"material_inventory_graph.v1","status":"available","player_id":123,"inventory_nodes":[{"node_id":"player:123","inventory_kind":"player_inventory","supply_state":"available","owner_player_id":123,"ownership_class":"actor_owned","actor_use_authorized":true,"slots":[{"slot_index":0,"item_id":"388","qualified_item_id":"(O)388","stack":30},{"slot_index":1,"item_id":"390","qualified_item_id":"(O)390","stack":1}]}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "quests": {
            "active_quests":{"value":ACTIVE_QUESTS,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "special_orders":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress":{"raccoon_request":{"value":RACCOON_REQUEST,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "time":{"time":{"value":600,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},"total_days":{"value":TOTAL_DAYS,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "menus": {"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}}
        }
        """
        .Replace("TIMES_CRAFTED", timesCrafted.ToString())
        .Replace("TOTAL_DAYS", totalDays.ToString())
        .Replace("POTENTIAL_INPUTS", potentialInputs.ToString())
        .Replace("POTENTIAL_ROWS", potentialInputs > 0
            ? "[{\"slot_index\":2,\"item_id\":\"" + inputItemId + "\",\"qualified_item_id\":\"" + inputQualifiedId + "\",\"stack\":" + potentialInputs + ",\"unit_sale_price\":100,\"sell_to_store_price\":100,\"accepting_contexts\":[{\"location_id\":\"Farm\",\"predicted_output\":{\"status\":\"available\",\"effective_minutes_until_ready\":" + processMinutes + ",\"required_count\":1,\"sale_price\":300,\"sell_to_store_price\":300,\"stack\":1,\"preserved_item_id\":\"" + predictedPreservedItemId + "\",\"item\":{\"item_id\":\"" + predictedOutputItemId + "\",\"qualified_item_id\":\"" + predictedOutputQualifiedId + "\"}}}]}]"
            : "[]")
        .Replace("RECIPE_NAME", recipeName)
        .Replace("MACHINE_QUALIFIED_ID", machineQualifiedId)
        .Replace("MACHINE_ITEM_ID", machineItemId)
        .Replace("PROCESS_MINUTES", processMinutes.ToString())
        .Replace("PREDICTED_OUTPUT_ITEM_ID", predictedOutputItemId)
        .Replace("PREDICTED_OUTPUT_QUALIFIED_ID", predictedOutputQualifiedId)
        .Replace("PREDICTED_PRESERVED_ITEM_ID", predictedPreservedItemId)
        .Replace("MACHINE_ADDITIONAL_COUNT", machineAdditionalConsumedCount.ToString())
        .Replace("MACHINE_TRIGGERS", includeStaticFruitTrigger
            ? "[{\"trigger\":\"ItemPlacedInMachine\",\"condition\":\"" + triggerCondition + "\",\"required_item_id\":\"\",\"required_tags\":[\"category_fruits\"],\"required_count\":1}]"
            : "[]")
        .Replace("CROP_ROWS", cropDaysUntilHarvest >= 0
            ? "[{\"harvest_item_id\":\"" + inputItemId + "\",\"harvest_item_qualified_id\":\"" + inputQualifiedId + "\",\"days_until_next_harvest_if_watered\":" + cropDaysUntilHarvest + ",\"harvest_min_stack\":1,\"dead\":false}]"
            : "[]")
        .Replace("MACHINE_ROWS", "[" + string.Join(",", Enumerable.Range(0, placedMachineCount).Select(index => "{\"qualified_item_id\":\"" + machineQualifiedId + "\",\"minutes_until_ready\":-1,\"ready_for_harvest\":false}")) + "]")
        .Replace("RACCOON_REQUEST", includeRaccoonRequest
            ? "{\"projection_status\":\"exact_native_Raccoon.GetBundle\",\"request_available\":true,\"ingredients\":[{\"ingredient_index\":1,\"item_id\":\"SmokedFish\",\"preserves_item_id\":\"136\",\"completed\":false}]}"
            : "null")
        .Replace("ACTIVE_QUESTS", includeQuest
            ? "[{\"id\":\"craft-keg\",\"completed\":false,\"runtime_type\":\"CraftingQuest\",\"per_type_fields\":{\"item_id\":\"12\"}}]"
            : "[]")
        .Replace("READY", ready.ToString().ToLowerInvariant())
        .Replace("STATUS", status);
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stateJson, JsonOptions)!;
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-07-19T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
}
