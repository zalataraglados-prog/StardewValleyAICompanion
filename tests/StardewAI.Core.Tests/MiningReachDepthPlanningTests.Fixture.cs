using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Tests;

public sealed partial class MiningReachDepthPlanningTests
{
    internal static (SnapshotEnvelope Snapshot, SmallModelActionEnvelope Request, int Slot, string Id) SpendingFloor(
        string scenario, int stack, bool spare, int time = 1200, bool dense = true)
    {
        var slot = scenario == "stairs" ? 6 : 7;
        var id = scenario switch
        {
            "stairs" => "(BC)71", "bomb" => "(O)286", "lethal" => "(O)773", _ => "(O)194"
        };
        var health = scenario switch { "heal" => 10, "lethal" => 15, _ => 100 };
        var energy = scenario == "energy" ? 11 : 220;
        var s = MiningSnapshot(41, "ordinary_mines", health: health, energy: energy);
        var root = JsonSerializer.SerializeToNode(s.State)!;
        var mining = root["mining"]!;
        var resources = mining["player_resources"]!["value"]!;
        var tiles = mining["tiles"]!["value"]!;
        tiles["exits"]![0]!["tile_x"] = 1;
        tiles["exits"]![0]!["tile_y"] = 1;
        resources["current_time"] = time;
        resources["staircase_count"] = scenario == "stairs" ? stack + (spare ? 1 : 0) : 0;
        var slots = new JsonArray();
        void Add(int index, int count) => slots.Add(new JsonObject { ["slot_index"] = index,
            ["qualified_item_id"] = id, ["stack"] = count, ["quality"] = 0, ["runtime_type"] = "StardewValley.Object",
            ["health_recovery"] = 200, ["energy_recovery"] = 80, ["sell_price"] = 120, ["radius_tiles"] = 3 });
        Add(slot, stack);
        if (spare) Add(8, 1);
        resources[scenario switch { "bomb" => "bomb_slots", "stairs" => "staircase_slots", _ => "food_slots" }] = slots;
        if (scenario == "stairs")
            tiles["staircase_placement"] = JsonNode.Parse("""
        {
          "status":"available",
          "qualified_item_id":"(BC)71",
          "native_floor_rule_allows":true,
          "projection_status":"exact_native_direct_tile_subset_no_recursive_relocation",
          "candidates":[
            {
              "target_tile_x":3,
              "target_tile_y":2,
              "expected_ladder_tile_x":3,
              "expected_ladder_tile_y":2,
              "native_search_iteration":1,
              "target_rule_status":"exact_first_recursive_candidate_direct_tile"
            }
          ]
        }
        """);
        if (scenario == "lethal")
        {
            mining["monsters"]!["value"] = JsonNode.Parse("""[{"runtime_identity":"target","tile_x":2,"tile_y":2,"health":166,"damage_to_farmer":18}]""");
            resources["melee_weapons"] = JsonNode.Parse("""[{"slot_index":1,"qualified_item_id":"(W)4","can_damage":true,"minimum_damage":10,"maximum_damage":20,"attack_speed_ms":400}]""");
        }
        if (scenario == "bomb" && dense)
        {
            tiles["map"]!["width"] = 9;
            tiles["map"]!["height"] = 9;
            var grid = tiles["collision_context"]!;
            grid["width"] = 9;
            grid["height"] = 9;
            grid["blocked_rows"] = JsonSerializer.SerializeToNode(Enumerable.Range(0, 9)
                .Select(i => i is 0 or 8 ? "111111111" : "100000001"));
            mining["objects"]!["value"] = JsonSerializer.SerializeToNode(
                from x in new[] { 3, 4 } from y in new[] { 3, 4 }
                select new { tile_x = x, tile_y = y, is_breakable_stone = true, qualified_item_id = "(O)32", best_pickaxe_hits_remaining = 2 });
        }
        root["menus"] = JsonNode.Parse("""{"active_menu":{"status":"available","value":null}}""");
        root["player"]!["health"] = JsonSerializer.SerializeToNode(new { status = "available", value = health });
        root["player"]!["energy"] = JsonSerializer.SerializeToNode(new { status = "available", value = energy });
        root["player"]!["inventory"] = JsonSerializer.SerializeToNode(new { status = "available", value = slots });
        root["farm"] = JsonSerializer.SerializeToNode(new { material_inventory_graph = new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
                inventory_nodes = new[] { new { node_id = "player:123", inventory_kind = "player_inventory",
                    owner_player_id = 123, supply_state = "available", actor_use_authorized = true, slots } } } } });
        s.State = root.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        s.SaveId = new() { Status = "available", Value = "mine" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        var request = Request(s.StateHash);
        request.Actions[0].Parameters =
        [
            Parameter("target_depth", "45"), Parameter("target_location_family", "ordinary_mines"),
            Parameter("minimum_reserve_health", "20"), Parameter("minimum_reserve_energy", "10"),
            Parameter("latest_exit_time", "2400"), Parameter("resource_preservation_policy", scenario == "stairs"
                ? MiningResourcePreservationPolicies.AllowStaircaseConsumption : MiningResourcePreservationPolicies.PreserveStaircases)
        ];
        return (s, request, slot, id);
    }

    private static SnapshotEnvelope MiningSnapshot(int currentDepth, string targetFamily, string collisionStatus = "available", int health = 100, double energy = 220, string objectsStatus = "available", int deepestMineLevel = 120, string monsters = "[]", string objects = "[{\"tile_x\":3,\"tile_y\":2,\"qualified_item_id\":\"(O)32\",\"is_breakable_stone\":true,\"best_pickaxe_hits_remaining\":2}]", string staircasePlacement = "{}")
    {
        return Snapshot("""
        {
          "player": {
            "skills_detail": {"value":{"scoring_level":12,"skills":[{"skill_id":"combat","skill_index":4,"unmodified_level":4,"effective_level":4,"experience":1300,"next_level":5,"next_level_experience":2150,"experience_to_next_level":850,"at_vanilla_level_cap":false}]},"status":"available","source":{"kind":"game_object","path":"Game1.player.experiencePoints"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "mining": {
            "current_mine": {"value":{"location_id":"UndergroundMine","mine_level":CURRENT_DEPTH,"mine_area":40,"mine_kind":"TARGET_FAMILY","is_loaded_current_location":true,"is_skull_cavern":false,"is_quarry_mine":false,"is_dangerous":false,"additional_difficulty":0},"status":"available","source":{"kind":"game_object","path":"MineShaft.mineLevel"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tiles": {"value":{"player_tile":{"tile_x":1,"tile_y":2},"map":{"width":6,"height":5,"status":"loaded_field_only"},"collision_context":{"status":"COLLISION_STATUS","encoding":"row_major_strings_1_blocked_0_passable","width":6,"height":5,"blocked_rows":["111111","100001","100001","100001","111111"]},"exits":[{"tile_x":4,"tile_y":2,"tile_index":115,"expected_destination":{"location_id":"Mine","tile_x":23,"tile_y":8}}],"ladders":[],"shafts":[],"elevators":[],"staircase_placement":STAIRCASE_PLACEMENT},"status":"available","source":{"kind":"game_object","path":"MineShaft.map"},"adapter":"test","read_at_tick":1,"confidence":1},
            "objects": {"value":OBJECTS_JSON,"status":"OBJECTS_STATUS","source":{"kind":"game_object","path":"MineShaft.objects"},"adapter":"test","read_at_tick":1,"confidence":1},
            "resource_clumps": {"value":[],"status":"available","source":{"kind":"game_object","path":"MineShaft.resourceClumps"},"adapter":"test","read_at_tick":1,"confidence":1},
            "monsters": {"value":MONSTERS,"status":"available","source":{"kind":"game_object","path":"MineShaft.characters"},"adapter":"test","read_at_tick":1,"confidence":1},
            "floor_objectives": {"value":{"must_kill_all_monsters_to_advance":false,"enemy_count":0,"ladder_has_spawned":false},"status":"available","source":{"kind":"game_object","path":"MineShaft.mustKillAllMonstersToAdvance"},"adapter":"test","read_at_tick":1,"confidence":1},
            "reward_chests": {"value":[],"status":"available","source":{"kind":"game_object","path":"MineShaft.overlayObjects"},"adapter":"test","read_at_tick":1,"confidence":1},
            "player_resources": {"value":{"health":HEALTH,"max_health":100,"energy":ENERGY,"max_energy":270,"mining_level":5,"combat_level":4,"current_time":1200,"deepest_mine_level":DEEPEST_MINE_LEVEL,"staircase_count":2,"selected_slot_index":1,"food_slots":[],"cardinal_movement":{"tile_duration_ms":100.0,"status":"exact_mine_cardinal_input_without_collision_delay"}},"status":"available","source":{"kind":"game_object","path":"Game1.player"},"adapter":"test","read_at_tick":1,"confidence":1},
            "completeness": {"value":{"status":"complete","unavailable_reasons":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """.Replace("CURRENT_DEPTH", currentDepth.ToString()).Replace("TARGET_FAMILY", targetFamily).Replace("COLLISION_STATUS", collisionStatus).Replace("HEALTH", health.ToString()).Replace("ENERGY", energy.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("OBJECTS_STATUS", objectsStatus).Replace("DEEPEST_MINE_LEVEL", deepestMineLevel.ToString()).Replace("MONSTERS", monsters).Replace("OBJECTS_JSON", objects).Replace("STAIRCASE_PLACEMENT", staircasePlacement));
    }

    private static SmallModelActionEnvelope Request(string stateHash)
    {
        return new SmallModelActionEnvelope
        {
            ModelOutputId = "model-output.mining.test",
            SourceModel = "small-model.test",
            StateHash = stateHash,
            GoalId = "goal.mining.test",
            ExecutionMode = "training_singleplayer",
            Actor = new ActionActorRef
            {
                ActorId = "training_farmer.main",
                ActorType = "training_farmer",
                ControlSurface = "training_sandbox"
            },
            Actions = new[]
            {
                new SmallModelAction
                {
                    ActionId = "action.mining.test",
                    OptionId = "mining.reach_depth",
                    Rationale = "test"
                }
            }
        };
    }

    private static SmallModelActionParameter Parameter(string name, string value)
    {
        return new SmallModelActionParameter { Name = name, Value = value };
    }

    private static SnapshotEnvelope Snapshot(string stateJson)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stateJson, JsonOptions)!;
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-07-13T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
