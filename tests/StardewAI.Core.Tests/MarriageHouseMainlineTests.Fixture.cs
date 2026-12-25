using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;

namespace StardewAI.Core.Tests;

public sealed partial class MarriageHouseMainlineTests
{
    internal static SnapshotEnvelope Supply(int level, int first, int second = 0, int[]? order = null, string? firstItem = null)
    {
        var (id, count, cost) = level switch
        {
            0 => ("(O)388", 450, 10000),
            1 => ("(O)709", 100, 65000),
            _ => ("", 0, 100000)
        };
        var s = Snapshot(level, level + 1, cost, id, count, 150000, first + second, "ready", -1);
        var slots = new JsonArray();
        void Add(int slot, string item, int stack)
        {
            if (stack > 0) slots.Add(new JsonObject { ["slot_index"] = slot, ["qualified_item_id"] = item,
                ["item_id"] = item[3..], ["stack"] = stack, ["quality"] = 0,
                ["runtime_type"] = "StardewValley.Object", ["is_empty"] = false });
        }
        Add(2, firstItem ?? id, first);
        Add(5, id, second);
        Add(8, "(O)390", 1);
        var root = JsonSerializer.SerializeToNode(s.State)!;
        root["player"]!["inventory"]!["value"] = slots;
        root["farm"]!["material_inventory_graph"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
                inventory_nodes = new[] { new { node_id = "player:123", inventory_kind = "player_inventory",
                    owner_player_id = 123, supply_state = "available", actor_use_authorized = true, slots } } } });
        if (order is not null)
            root["world_progress"]!["marriage_house"]!["value"]!["house_upgrade"]!["required_item_native_stacks"] =
                JsonSerializer.SerializeToNode(order.Select(i => new { slot_index = i, stack = i == 2 ? first : second }));
        s.State = root.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        s.SaveId = new() { Status = "available", Value = "house" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        return s;
    }

    internal static SnapshotEnvelope Snapshot(
        int levelBefore,
        int levelAfter,
        int price,
        string itemId,
        int requiredCount,
        int money,
        int inventoryCount,
        string status,
        int days,
        string machineRowsJson = "[]",
        string routeGraphJson = "{\"edges\":[]}",
        string machineCraftingJson = "{\"projection_status\":\"complete_known_machine_recipe_projection\",\"unclassified_known_recipe_count\":0,\"rows\":[]}")
    {
        var upgradeId = "farmhouse_level_" + levelAfter;
        var meetsGrandpaHouseLevel = levelAfter >= 2 ? "true" : "false";
        var unlocksCellar = levelBefore == 2 && levelAfter == 3 ? "true" : "false";
        var capacityStatus = unlocksCellar == "true"
            ? "cellar_static_map_capacity_available"
            : "no_new_machine_location_from_this_upgrade";
        var json = $$$"""
        {
          "player": {
            "location_id":{"value":"ScienceHouse","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":8,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"machine_crafting":{"value":{{{machineCraftingJson}}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress": {
            "marriage_house":{"value":{
              "location_accessible":true,
              "is_current_location":true,
              "carpenter_action_tile_x":10,
              "carpenter_action_tile_y":10,
              "carpenter_action_raw":"Carpenter",
              "is_master_game":true,
              "robin_present_at_counter":true,
              "building_under_construction":false,
              "married_or_roommate":false,
              "engaged":false,
              "spouse":"",
              "pending_roommate":false,
              "farmhouse_upgrade_level":{{{levelBefore}}},
              "days_until_farmhouse_upgrade":{{{days}}},
              "money":{{{money}}},
              "grandpa_factor_satisfied":false,
              "cellar_infrastructure":{
                "projection_status":"cellar_static_map_capacity_available",
                "location_id":"Cellar",
                "map_width":20,
                "map_height":20,
                "static_placeable_tile_count":250,
                "occupied_object_count":33,
                "machine_count":33,
                "machine_counts_by_qualified_id":{"(BC)163":33}
              },
              "house_upgrade":{
                "upgrade_id":"{{{upgradeId}}}",
                "level_before":{{{levelBefore}}},
                "level_after":{{{levelAfter}}},
                "price":{{{price}}},
                "required_item_id":"{{{itemId}}}",
                "required_item_count":{{{requiredCount}}},
                "inventory_item_count":{{{inventoryCount}}},
                "construction_days":3,
                "meets_grandpa_house_level_after_construction":{{{meetsGrandpaHouseLevel}}},
                "grandpa_factor_satisfied_after_construction":false,
                "direct_grandpa_score_delta_after_construction":0,
                "unlocks_cellar":{{{unlocksCellar}}},
                "unlocks_cask_recipe":{{{unlocksCellar}}},
                "adds_indoor_machine_placement_location":{{{unlocksCellar}}},
                "machine_capacity_projection_status":"{{{capacityStatus}}}",
                "action_status":"{{{status}}}"
              }
            },"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm": {
            "machines":{"value":{{{machineRowsJson}}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "time": {
            "time":{"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid":{"value":{"location_id":"ScienceHouse","width":64,"height":64,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_graph":{"value":{{{routeGraphJson}}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-07-18T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
