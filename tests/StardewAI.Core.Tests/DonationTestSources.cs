using System.Text.Json;
using StardewAI.Contracts.State;

namespace StardewAI.Core.Tests;

internal static class DonationTestSources
{
    internal const string NpcDelivery = """
        {
          "player": {
            "location_id": {"value":"ScienceHouse","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "active_object_qualified_id": {"value":"(O)388","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[{"slot_index":2,"item_id":"388","qualified_item_id":"(O)388","stack":25,"is_empty":false,"context_tags":["item_wood"]}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "quests": {
            "active_quests": {"value":[{
              "id":"3","quest_type":3,"runtime_type":"ItemDeliveryQuest","accepted":true,"completed":false,
              "per_type_fields":{"available":true,"target_npc":"Robin","item_id":"388","target_count":25,"current_count":0}
            }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "special_orders": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "completed_special_orders": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "accepted_special_order_types": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "mail_received": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress": {
            "community_center": {"value":{},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "achievements": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "npcs": {
            "social_interaction": {"value":[{
              "name":"Robin","location_id":"ScienceHouse","tile_x":10,"tile_y":10,
              "master_data_present":true,"current_instance_loaded":true,"current_route_window_complete":true,
              "can_socialize_complete":true,"can_socialize":true,"is_villager":true,"is_monster":false,
              "is_invisible":false,"is_sleeping":false,"is_busy":false,"has_controller":false
            }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;

    internal const string OrderBox = """
        {
          "player": {
            "location_id": {"value":"QiNutRoom","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":8,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[{
              "slot_index":2,"item_id":"348","qualified_item_id":"(O)348","stack":5,"is_empty":false,
              "runtime_type":"StardewValley.Objects.ColoredObject","context_tags":["artisan_good","color_blue"],
              "donate_color_context":{
                "is_colored_object":true,"preserved_parent_item_id":"613",
                "preserved_parent_base_context_tags":["color_red","item_apple"],
                "projection_status":"exact_native_preserved_parent_base_context_tags"
              }
            }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "map": {"value":{"location_id":"QiNutRoom"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "drop_box_action_tiles": {"value":[{"tile_x":10,"tile_y":10,"action":"DropBox QiChallengeBox","action_type":"DropBox","box_id":"QiChallengeBox"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"QiNutRoom","width":40,"height":30,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "quests": {
            "active_quests": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "special_orders": {"value":[{
              "quest_key":"QiChallenge12","quest_name":"Qi's Prismatic Grange","quest_state":"InProgress","special_rule":"","is_island_order":1,
              "objectives":[
                {"description":"Red","current_count":0,"max_count":3,"runtime_type":"DonateObjective","fail_on_completion":false,"complete":false,
                 "per_type_fields":{"available":true,"acceptable_context_tag_sets":["color_red/color_dark_red"],"drop_box":"QiChallengeBox","drop_box_game_location":"QiNutRoom","resolved_drop_box_game_location":"QiNutRoom","drop_box_tile_x":10,"drop_box_tile_y":10,"minimum_capacity":1,"confirmed":false}},
                {"description":"Blue","current_count":0,"max_count":10,"runtime_type":"DonateObjective","fail_on_completion":false,"complete":false,
                 "per_type_fields":{"available":true,"acceptable_context_tag_sets":["color_blue"],"drop_box":"QiChallengeBox","drop_box_game_location":"QiNutRoom","resolved_drop_box_game_location":"QiNutRoom","drop_box_tile_x":10,"drop_box_tile_y":10,"minimum_capacity":1,"confirmed":false}}
              ],
              "rewards":[]
            }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "completed_special_orders": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "accepted_special_order_types": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "mail_received": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {"active_menu": {"value":{"is_open":false},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "time": {"time": {"value":1200,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "world_progress": {
            "community_center": {"value":{},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "achievements": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;

    internal static SnapshotEnvelope FieldOffice(bool pieceDonated, int donatedCount)
    {
        var candidateRows = pieceDonated ? "[]" : """
        [{"slot_index":0,"item_id":"823","qualified_item_id":"(O)823","runtime_type":"StardewValley.Object",
          "stack_before":2,"stack_after":1,"target_piece_index":0,"target_piece_kind":"skeleton_back_leg",
          "target_set_kind":"center_skeleton","donated_piece_count_before":5,"donated_piece_count_after":6,
          "completes_set":true,
          "new_reward_items":[{"qualified_item_id":"(O)73","stack":6,"quality":0},{"qualified_item_id":"(O)69","stack":1,"quality":0}],
          "uncollected_rewards_before":[],
          "uncollected_rewards_after":[{"qualified_item_id":"(O)73","stack":6,"quality":0},{"qualified_item_id":"(O)69","stack":1,"quality":0}],
          "expected_collected_nut_key":"IslandCenterSkeletonRestored","collected_nut_before":false,
          "expected_finale_ready_after":false,"action_status":"ready"}]
        """;
        var json = $$$"""
        {
          "player":{
            "location_id":{"value":"IslandFieldOffice","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":5,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":8,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory":{"value":[{"slot_index":0,"item_id":"823","qualified_item_id":"(O)823","stack":2}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress":{"island_field_office":{"value":{
            "location_id":"IslandFieldOffice","is_current_location":true,"north_cave_opened":true,
            "professor_available":true,"intro_received_or_pending":true,"mutex_locked":false,"menu_clear":true,
            "desk_action_tiles":[{"tile_x":7,"tile_y":7,"action_raw":"FieldOfficeDesk"}],
            "survey_action_tiles":[{"tile_x":4,"tile_y":3,"action_raw":"FieldOfficeSurvey"}],
            "pieces":[],"donated_piece_count":{{{donatedCount}}},"center_skeleton_restored":false,
            "snake_restored":false,"bat_restored":false,"frog_restored":false,
            "plants_restored_left":false,"plants_restored_right":false,"has_failed_survey_today":false,
            "next_survey_kind":"purple_flower","next_survey_answer":22,"finale_ready":false,
            "finale_received_or_pending":false,"golden_walnuts_found":0,"uncollected_rewards":[],
            "donation_candidates":{{{candidateRows}}},"projection_status":"exact_locked_base_1.6.15"
          },"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
          "golden_walnuts":{"value":{"found":0,"current":0},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "locations":{
            "collision_grid":{"value":{"location_id":"IslandFieldOffice","width":16,"height":16,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_connectors":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}}
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-30T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }
}
