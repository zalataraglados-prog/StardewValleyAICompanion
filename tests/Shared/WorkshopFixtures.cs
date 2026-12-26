using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;

namespace StardewAI.Core.Tests;

public sealed partial class ForgeMainlineTests
{
    internal static OptionAvailabilityCandidate Intent() => new()
    {
        OptionId = "crafting.forge_item", ExplicitConfirmationGranted = true,
        Parameters = new[] { P("forge_operation", "gem_forge"), P("forge_reason", "combat_upgrade"), P("left_source_id", "inventory:0"), P("right_source_id", "inventory:1") }
    };

    private static SmallModelActionParameter P(string name, string value) => new() { Name = name, Value = value };

    internal static SnapshotEnvelope Snapshot()
    {
        const string left = "{\"qualified_item_id\":\"(W)4\",\"runtime_type\":\"StardewValley.Tools.MeleeWeapon\"}";
        const string right = "{\"qualified_item_id\":\"(O)64\",\"runtime_type\":\"StardewValley.Object\"}";
        const string output = "{\"qualified_item_id\":\"(W)4\",\"enchantments\":[{\"runtime_type\":\"RubyEnchantment\",\"level\":1}]}";
        var json = $$$"""
        {
          "player":{
            "location_id":{"value":"Farm","status":"available"},"tile_x":{"value":9,"status":"available"},"tile_y":{"value":10,"status":"available"},
            "inventory":{"value":[],"status":"available"},"inventory_capacity":{"value":{"empty_slots":10},"status":"available"},
            "forge":{"value":{"projection_status":"complete_loaded_native_forge_source_and_live_input_projection","rows":[{
              "forge_candidate_id":"mini-forge:Farm:10,10:gem_forge:inventory:0:inventory:1","forge_operation":"gem_forge",
              "forge_source_id":"mini-forge:Farm:10,10","forge_source_kind":"mini_forge","location_id":"Farm","interaction_tile_x":10,"interaction_tile_y":10,
              "left_source_id":"inventory:0","left_state_json":{{{JsonSerializer.Serialize(left)}}},"right_source_id":"inventory:1","right_state_json":{{{JsonSerializer.Serialize(right)}}},
              "shard_cost":10,"shard_refund":0,"shard_count_before":20,"times_enchanted_before":0,"times_enchanted_after":0,
              "output_contract_kind":"exact_item_state","expected_output_state_json":{{{JsonSerializer.Serialize(output)}}},"random_outcome_contract_json":"",
              "left_display_name":"Galaxy Sword","left_qualified_item_id":"(W)4","output_inventory_acceptance_after_input_removal":true,
              "forge_candidate_status":"ready_for_native_forge_menu"
            }]} ,"status":"available"}
          },
          "locations":{"route_graph":{"value":{"edges":[]},"status":"available"},"collision_grid":{"value":{"location_id":"Farm","width":40,"height":40,"notable_tiles":[]},"status":"available"}},
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}}
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        return new SnapshotEnvelope { StateHash = SnapshotHash.ComputeStateHash(state), GameTick = 1, RealTimestamp = "2026-08-18T00:00:00Z", Completeness = "complete", State = state };
    }
}

public sealed partial class TailoringMainlineTests
{
    internal static SnapshotEnvelope Snapshot()
    {
        const string left = "{\"qualified_item_id\":\"(O)428\",\"runtime_type\":\"StardewValley.Object\",\"stack\":1}";
        const string right = "{\"qualified_item_id\":\"(O)388\",\"runtime_type\":\"StardewValley.Object\",\"stack\":1}";
        const string output = "{\"qualified_item_id\":\"(S)1176\",\"runtime_type\":\"StardewValley.Objects.Clothing\",\"stack\":1}";
        var native = "live_Tailoring_action_or_BC247_checkAction_then_native_TailoringMenu_inventory_slot_clicks_start_1500ms_update_collect_leftovers_and_verify_without_direct_inventory_tailoredItems_boot_or_clothing_mutation";
        var json = $$$"""
        {
          "player":{
            "location_id":{"value":"Farm","status":"available"},"tile_x":{"value":9,"status":"available"},"tile_y":{"value":10,"status":"available"},
            "inventory":{"value":[],"status":"available"},"inventory_capacity":{"value":{"empty_slots":10},"status":"available"},
            "tailoring":{"value":{"projection_status":"complete_live_native_tailoring_recipe_input_endpoint_and_output_domain_projection","rows":[{
              "tailoring_candidate_id":"sewing-machine:Farm:10,10:recipe:inventory:0:inventory:1","tailoring_operation":"recipe",
              "tailoring_purpose":"first_tailor_discovery","recipe_id":"BasicPullover_FromWood",
              "source_id":"sewing-machine:Farm:10,10","source_kind":"placed_sewing_machine","source_ready":true,
              "location_id":"Farm","interaction_tile_x":10,"interaction_tile_y":10,
              "left_source_id":"inventory:0","left_state_json":{{{JsonSerializer.Serialize(left)}}},
              "right_source_id":"inventory:1","right_state_json":{{{JsonSerializer.Serialize(right)}}},
              "left_display_name":"Cloth","right_display_name":"Wood","left_qualified_item_id":"(O)428",
              "spend_left_count":1,"spend_right_count":1,"output_contract_kind":"exact_item_state",
              "expected_output_state_json":{{{JsonSerializer.Serialize(output)}}},"random_outcome_contract_json":"",
              "tailored_counts_before_json":"{}","marks_tailored_item":true,
              "tailoring_candidate_status":"ready_for_native_tailoring_menu","native_contract":{{{JsonSerializer.Serialize(native)}}}
            }]},"status":"available"}
          },
          "locations":{"route_graph":{"value":{"edges":[]},"status":"available"},"collision_grid":{"value":{"location_id":"Farm","width":40,"height":40,"notable_tiles":[]},"status":"available"}},
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}}
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-31T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }
}
