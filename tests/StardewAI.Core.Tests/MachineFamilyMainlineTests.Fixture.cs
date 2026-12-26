using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Tests;

public sealed partial class MachineFamilyMainlineTests
{
    private static string FamilySnapshot(MachineFamily family)
    {
        return BaseSnapshot(
            "63", "15",
            """
            [{"slot_index":0,"item_id":"INPUT_ID","qualified_item_id":"INPUT_QID","stack":2,"quality":0,"maximum_stack_size":999,"is_empty":false},{"slot_index":1,"is_empty":true}]
            """
            .Replace("INPUT_ID", family.InputItemId)
            .Replace("INPUT_QID", family.InputQualifiedId),
            "2", "1", "true",
            MachineRow(64, 15, family, ready: true, minutes: 0, held: true, loadable: false) + "," +
            MachineRow(66, 15, family, ready: false, minutes: -1, held: false, loadable: true));
    }

    internal static string MaterialGraphSnapshot(MachineFamily family)
    {
        return FamilySnapshot(family).Replace(
            "\"machines\": {\"value\"",
            "\"material_inventory_graph\": {\"value\":{" +
            "\"schema_version\":\"material_inventory_graph.v1\"," +
            "\"status\":\"available\",\"player_id\":123," +
            "\"inventory_nodes\":[{\"node_id\":\"player:123\"," +
            "\"inventory_kind\":\"player\",\"supply_state\":\"available\"," +
            "\"actor_use_authorized\":true,\"slots\":[{" +
            "\"slot_index\":0,\"qualified_item_id\":\"" +
            family.InputQualifiedId + "\",\"stack\":2}]}]}" +
            ",\"status\":\"available\",\"source\":{" +
            "\"kind\":\"game_object\",\"path\":\"test\"}," +
            "\"adapter\":\"test\",\"read_at_tick\":1,\"confidence\":1}," +
            "\"machines\": {\"value\"",
            StringComparison.Ordinal);
    }

    internal static SnapshotEnvelope Furnaces(int ore, int fuel, int spare = 0, bool? spareFirst = null, bool loaded = false)
    {
        var family = new MachineFamily("Furnace", "(BC)13", "380", "(O)380", "335", "(O)335", 10, 120, 120);
        var state = System.Text.Json.Nodes.JsonNode.Parse(MaterialGraphSnapshot(family))!;
        state["player"]!["tile_x"]!["value"] = 65;
        var stacks = new[] { ore, fuel, spare }.Select((stack, slot) => new
        {
            slot_index = slot, item_id = slot == 0 ? "380" : "382",
            qualified_item_id = slot == 0 ? "(O)380" : "(O)382", stack, quality = 0, is_empty = false
        }).Where(s => s.stack > 0).ToArray();
        var player = state["farm"]!["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!;
        player["inventory_kind"] = "player_inventory";
        player["slots"] = JsonSerializer.SerializeToNode(stacks);
        state["player"]!["inventory"]!["value"] = player["slots"]!.DeepClone();
        var rows = state["farm"]!["machines"]!["value"]!.AsArray();
        rows.RemoveAt(0);
        var machine = rows[0]!;
        var input = machine["loadable_inputs"]![0]!;
        input["stack"] = ore;
        input["predicted_output"]!["required_count"] = 5;
        input["predicted_output"]!["additional_consumed_item_count"] = 1;
        var data = machine["machine_data"]!;
        data["additional_consumed_item_count"] = 1;
        data["additional_consumed_items"] = JsonSerializer.SerializeToNode(new[]
        {
            new { item_id = "382", qualified_item_id = "(O)382", amount = 1, sale_price = 15 }
        });
        if (spareFirst is bool reverse)
            data["additional_consumed_items"]![0]!["native_stacks"] = JsonSerializer.SerializeToNode(
                stacks.Skip(1).OrderBy(s => reverse ? -s.slot_index : s.slot_index));
        var other = machine.DeepClone();
        other["tile_x"] = 65;
        other["tile_y"] = 16;
        rows.Add(other);
        if (loaded)
        {
            machine["minutes_until_ready"] = 120;
            machine["loadable_inputs"] = new System.Text.Json.Nodes.JsonArray();
        }
        var snapshot = Snapshot(state.ToJsonString());
        snapshot.PlayerId = new() { Status = "available", Value = "123" };
        snapshot.SaveId = new() { Status = "available", Value = "smelting" };
        snapshot.InGameTime = new() { Status = "available", Value = 900 };
        return snapshot;
    }

    private static string BlockedFamilySnapshot(MachineFamily family)
    {
        return BaseSnapshot(
            "69", "15",
            """
            [{"slot_index":0,"item_id":"390","qualified_item_id":"(O)390","stack":999,"quality":0,"maximum_stack_size":999,"is_empty":false},{"slot_index":1,"item_id":"382","qualified_item_id":"(O)382","stack":999,"quality":0,"maximum_stack_size":999,"is_empty":false}]
            """,
            "2", "0", "false",
            MachineRow(70, 15, family, ready: false, minutes: 10, held: false, loadable: true) + "," +
            MachineRow(72, 15, family, ready: false, minutes: -1, held: false, loadable: false) + "," +
            MachineRow(74, 15, family, ready: true, minutes: 0, held: false, loadable: false) + "," +
            MachineRow(76, 15, family, ready: true, minutes: 0, held: true, loadable: false) + "," +
            MachineRow(80, 15, family, ready: true, minutes: 0, held: true, loadable: true) + "," +
            Occupier(79, 15) + "," + Occupier(81, 15) + "," + Occupier(80, 14) + "," + Occupier(80, 16));
    }

    private static string BaseSnapshot(string playerX, string playerY, string inventory, string occupiedStacks, string emptySlots, string hasEmptySlot, string machines)
    {
        return """
        {
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":PLAYER_X,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":PLAYER_Y,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory_capacity": {"value":{"occupied_stacks":OCCUPIED_STACKS,"empty_slots":EMPTY_SLOTS,"has_empty_slot":HAS_EMPTY_SLOT},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":INVENTORY,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm": {
            "machines": {"value":[MACHINES],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "map": {"value":{"location_id":"Farm","width":100,"height":100},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"Farm","width":100,"height":100,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """
        .Replace("PLAYER_X", playerX)
        .Replace("PLAYER_Y", playerY)
        .Replace("OCCUPIED_STACKS", occupiedStacks)
        .Replace("EMPTY_SLOTS", emptySlots)
        .Replace("HAS_EMPTY_SLOT", hasEmptySlot)
        .Replace("INVENTORY", inventory)
        .Replace("MACHINES", machines);
    }

    private static string MachineRow(int x, int y, MachineFamily family, bool ready, int minutes, bool held, bool loadable)
    {
        return """
        {"location_id":"Farm","location_kind":"farm_outdoor","machine_has_input":true,"tile_x":TILE_X,"tile_y":TILE_Y,"qualified_item_id":"MACHINE_QID","display_name":"MACHINE_NAME","ready_for_harvest":READY,"minutes_until_ready":MINUTES,"machine_execution_semantics":{"status":"available","execution_status":"available_data_driven","input_dispatch_kind":"base_object_data_driven","prediction_training_status":"exact_current_snapshot_probe_supported"},"harvest_experience_raw":"","harvest_experience_entries":[],"harvest_experience_deltas":[],"harvest_experience_deltas_json":"[]","harvest_mastery_experience_delta":0,"harvest_experience_projection_status":"exact_no_configured_experience","machine_data":{"status":"available","has_output":true,"additional_consumed_item_count":0,"output_rule_count":1,"output_rules":[{"id":"family_rule","required_item_id":"INPUT_QID","minutes_until_ready":DURATION,"output_item":{"item_id":"OUTPUT_ID","qualified_item_id":"OUTPUT_QID","stack":1,"sale_price":OUTPUT_PRICE}}]},"held_item":HELD,"loadable_inputs":LOADABLE}
        """
        .Replace("TILE_X", x.ToString())
        .Replace("TILE_Y", y.ToString())
        .Replace("MACHINE_QID", family.MachineQualifiedId)
        .Replace("MACHINE_NAME", family.DisplayName)
        .Replace("READY", ready.ToString().ToLowerInvariant())
        .Replace("MINUTES", minutes.ToString())
        .Replace("INPUT_QID", family.InputQualifiedId)
        .Replace("DURATION", family.MinutesUntilReady.ToString())
        .Replace("OUTPUT_ID", family.OutputItemId)
        .Replace("OUTPUT_QID", family.OutputQualifiedId)
        .Replace("OUTPUT_PRICE", family.OutputSalePrice.ToString())
        .Replace("HELD", held ? HeldItem(family) : "null")
        .Replace("LOADABLE", loadable ? LoadableInput(family) : "[]");
    }

    private static string HeldItem(MachineFamily family)
    {
        return """
        {"item_id":"OUTPUT_ID","qualified_item_id":"OUTPUT_QID","stack":1,"quality":0,"sale_price":OUTPUT_PRICE,"maximum_stack_size":999}
        """
        .Replace("OUTPUT_ID", family.OutputItemId)
        .Replace("OUTPUT_QID", family.OutputQualifiedId)
        .Replace("OUTPUT_PRICE", family.OutputSalePrice.ToString());
    }

    private static string LoadableInput(MachineFamily family)
    {
        return """
        [{"slot_index":0,"item_id":"INPUT_ID","qualified_item_id":"INPUT_QID","stack":2,"quality":0,"sale_price":INPUT_PRICE,"sell_to_store_price":INPUT_PRICE,"predicted_output":{"status":"available","training_eligibility_status":"exact_current_snapshot_probe_supported","source":"MachineDataUtility.GetOutputItem(probe:true)","matched_rule_id":"family_rule","required_item_id":"INPUT_QID","required_count":1,"additional_consumed_item_count":0,"effective_minutes_until_ready":DURATION,"item":{"item_id":"OUTPUT_ID","qualified_item_id":"OUTPUT_QID","stack":1,"quality":0,"sale_price":OUTPUT_PRICE},"sale_price":OUTPUT_PRICE,"sell_to_store_price":OUTPUT_PRICE,"stack":1,"quality":0},"probe_source":"Object.performObjectDropInAction(probe:true)","load_executor_status":"covered_for_runtime_load"}]
        """
        .Replace("INPUT_ID", family.InputItemId)
        .Replace("INPUT_QID", family.InputQualifiedId)
        .Replace("INPUT_PRICE", family.InputSalePrice.ToString())
        .Replace("DURATION", family.MinutesUntilReady.ToString())
        .Replace("OUTPUT_ID", family.OutputItemId)
        .Replace("OUTPUT_QID", family.OutputQualifiedId)
        .Replace("OUTPUT_PRICE", family.OutputSalePrice.ToString());
    }

    private static string Occupier(int x, int y)
    {
        return """
        {"location_id":"Farm","location_kind":"farm_outdoor","machine_has_input":true,"tile_x":TILE_X,"tile_y":TILE_Y,"qualified_item_id":"(BC)12","display_name":"Keg","ready_for_harvest":false,"minutes_until_ready":10,"held_item":null,"loadable_inputs":[]}
        """
        .Replace("TILE_X", x.ToString())
        .Replace("TILE_Y", y.ToString());
    }

    internal static SnapshotEnvelope Snapshot(string stateJson)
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

    public sealed record MachineFamily(
        string DisplayName,
        string MachineQualifiedId,
        string InputItemId,
        string InputQualifiedId,
        string OutputItemId,
        string OutputQualifiedId,
        int InputSalePrice,
        int OutputSalePrice,
        int MinutesUntilReady);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
