namespace StardewAI;

internal static class WildTreeFixture
{
    internal static string StateJson(
        string status,
        bool hasSeed,
        bool hasMoss,
        int minimumWood = 17,
        long treesChoppedAfter = 26) => $$$"""
    {
      "player": {
        "location_id":{"value":"Farm","status":"available"}, "tile_x":{"value":10,"status":"available"}, "tile_y":{"value":10,"status":"available"},
        "energy":{"value":270,"status":"available"}, "inventory":{"value":[],"status":"available"},
        "inventory_capacity":{"value":{"has_empty_slot":true,"empty_slots":12},"status":"available"},
        "skills_detail":{"value":{"foraging":{"level":4,"experience":620}},"status":"available"}
      },
      "time":{"time":{"value":900,"status":"available"}},
      "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}},
      "current_location":{"map":{"value":{"id":"Farm"},"status":"available"},"debris":{"value":[],"status":"available"},"objects":{"value":[],"status":"available"},"terrain_features":{"value":[{
        "tile_x":12,"tile_y":10,"type":"StardewValley.TerrainFeatures.Tree","runtime_type":"StardewValley.TerrainFeatures.Tree","tree_type":"1",
        "growth_stage":5,"health":10,"stump":false,"tapped":false,"falling":false,"has_moss":{{{hasMoss.ToString().ToLowerInvariant()}}},"has_seed":{{{hasSeed.ToString().ToLowerInvariant()}}},"max_shake":0,
        "tree_chop_acquisition_status":"{{{status}}}","tree_chop_data_contract_status":"exact_locked_base_1.6.15_chop","tree_chop_protection_status":"unprotected",
        "tree_chop_completion_mode":"wild_tree_removed","tree_chop_tool_slot_index":2,"tree_chop_required_tool_kind":"axe","tree_chop_expected_tool_swings":6,"tree_chop_energy_cost":7.2,
        "tree_chop_guaranteed_minimum_outputs":[{"qualifiedItemId":"(O)388","quality":0,"quantityMin":{{{minimumWood}}}},{"qualifiedItemId":"(O)92","quality":0,"quantityMin":6}],
        "tree_chop_optional_output_domain":[{"kind":"exact","qualified_item_id":"(O)388","quality":0,"quantity_max":null,"branch":"quantity_above_guaranteed"}],
        "tree_chop_authoritative_route_sources":[{"route_kind":"native_wild_tree_chop_drop","source_id":"wild_tree:1:0","qualified_item_id":"(O)92"}],
        "tree_chop_output_distribution_status":"complete_stochastic_native_branch_domain_no_rng_consumed","tree_chop_projection_status":"exact_live_tree_and_locked_wild_tree_chop_domain",
        "tree_chop_foraging_experience_before":620,"tree_chop_foraging_experience_delta":16,"tree_chop_foraging_experience_after":636,
        "tree_chop_trees_chopped_before":25,"tree_chop_trees_chopped_delta":1,"tree_chop_trees_chopped_after":{{{treesChoppedAfter}}},
        "tree_chop_expected_tree_present_after":false,
        "tree_chop_native_contract":"Axe native tool lifecycle -> Tree.performToolAction -> Tree.performTreeFall(trunk,stump) -> Tree.tickUpdate falling settlement; locked Data/WildTrees DropWoodOnChop, DropHardwoodOnLumberChop, ChopItems, SeedItemId, and SeedOnChopChance; complete stochastic output domain; no direct tree, RNG, debris, inventory, stats, or skill mutation"
      }],"status":"available"}},
      "locations":{"collision_grid":{"value":{"location_id":"Farm","width":100,"height":100,"notable_tiles":[]},"status":"available"},"route_action_branch_coverage":{"value":{"rows":[]},"status":"available"}}
    }
    """;
}
