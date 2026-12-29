namespace StardewAI;

internal static class StorageCraftFixture
{
    internal const string StateJson = """
        {
          "player":{
            "location_id":{"value":"FarmHouse","status":"available"},
            "inventory":{"value":[{"slot_index":0,"item_id":"388","qualified_item_id":"(O)388","stack":50,"quality":0,"maximum_stack_size":999,"is_empty":false}],"status":"available"},
            "inventory_capacity":{"value":{"empty_slots":1,"has_empty_slot":true},"status":"available"},
            "storage_placement":{"value":{"schema_version":"storage_placement.v1","projection_status":"complete_inventory_player_chests_across_persistent_player_locations","inventory_storage_count":0,"rows":[]},"status":"available"},
            "storage_crafting":{"value":{"schema_version":"storage_crafting.v1","projection_status":"complete_known_storage_recipe_projection","rows":[{
              "recipe_name":"Chest","times_crafted":0,"output_selection_status":"exact_single_native_storage_output",
              "output_item_id":"130","output_qualified_item_id":"(BC)130","output_count_per_craft":1,
              "native_storage_branch":"native_object_placement_normal_chest","special_chest_type":"None","actual_capacity":36,
              "ordinary_material_storage":true,
              "ingredient_rows":[{"requirement_id_or_category":"388","required_count":50,"available_count_before_this_ingredient":50,"satisfied":true,"reverse_slot_consumption_plan":[{"slot_index":0,"qualified_item_id":"(O)388","amount":50}]}],
              "workbench_crafting_sources":[],"has_ingredients_for_one":true,"craftable_count_from_player_inventory":1,
              "output_inventory_acceptance_after_material_consumption":true,
              "craft_candidate_status":"ready_for_native_personal_crafting_menu"
            }]},"status":"available"}
          },
          "farm":{
            "machines":{"value":[],"status":"available"},
            "chests":{"value":{
              "schema_version":"storage_infrastructure.v1","status":"available","source_graph_schema_version":"material_inventory_graph.v1",
              "source_graph_player_id":123,"inventory_node_reference":"farm.material_inventory_graph.inventory_nodes[node_id]",
              "access_points":[],"access_point_count":0,"distinct_inventory_node_count":0,"actor_authorized_access_point_count":0,
              "locked_access_point_count":0,"removable_empty_access_point_count":0,"nonempty_shove_access_point_count":0,
              "content_duplication_policy":"reference_canonical_material_graph_nodes"
            },"status":"available"},
            "material_inventory_graph":{"value":{"schema_version":"material_inventory_graph.v1","status":"available","player_id":123,"inventory_nodes":[]},"status":"available"}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}}
        }
        """;
}
