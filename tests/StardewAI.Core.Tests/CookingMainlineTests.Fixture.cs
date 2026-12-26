using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;

namespace StardewAI.Core.Tests;

public sealed partial class CookingMainlineTests
{
    internal static OptionAvailabilityCandidate Intent() => new()
    {
        OptionId = "crafting.cook_recipe",
        ExplicitConfirmationGranted = true,
        Parameters = new[]
        {
            P("recipe_name", "Fried Egg"),
            P("craft_count", "1"),
            P("cooking_reason", "explicit_test_meal")
        }
    };

    private static SmallModelActionParameter P(string name, string value) => new() { Name = name, Value = value };

    private static SnapshotEnvelope Snapshot()
    {
        var ingredientRows = "[{\"requirement_id_or_category\":\"176\",\"required_count\":1,\"available_count_before_this_ingredient\":1,\"satisfied\":true,\"native_consumption_plan\":[{\"source_id\":\"kitchen-fridge:FarmHouse\",\"slot_index\":0,\"qualified_item_id\":\"(O)176\",\"amount\":1,\"unit_sale_price\":50,\"total_sale_value\":50}]}]";
        var seasoningRows = "[{\"requirement_id_or_category\":\"917\",\"required_count\":1,\"available_count_before_seasoning\":1,\"satisfied\":true,\"native_consumption_plan\":[{\"source_id\":\"player:1\",\"slot_index\":1,\"qualified_item_id\":\"(O)917\",\"amount\":1,\"unit_sale_price\":100,\"total_sale_value\":100}]}]";
        var json = $$$"""
        {
          "player":{
            "location_id":{"value":"FarmHouse","status":"available"},
            "tile_x":{"value":4,"status":"available"},
            "tile_y":{"value":5,"status":"available"},
            "inventory":{"value":[{"slot_index":1,"item_id":"917","qualified_item_id":"(O)917","stack":1,"quality":0,"maximum_stack_size":999,"is_empty":false}],"status":"available"},
            "inventory_capacity":{"value":{"occupied_stacks":1,"empty_slots":11,"has_empty_slot":true},"status":"available"},
            "cooking":{"value":{
              "projection_status":"complete_learned_cooking_recipe_and_native_source_projection",
              "rows":[{
                "recipe_name":"Fried Egg","known_recipe":true,
                "cooking_source_id":"kitchen:FarmHouse:5,5","cooking_source_kind":"kitchen",
                "location_id":"FarmHouse","interaction_tile_x":5,"interaction_tile_y":5,
                "material_container_ids":["kitchen-fridge:FarmHouse"],
                "material_container_topology_json":"[\"kitchen-fridge:FarmHouse\"]",
                "output_item_id":"194","output_qualified_item_id":"(O)194","output_display_name":"Fried Egg",
                "output_count_per_craft":1,"output_quality":2,"output_order_data":"","recipes_cooked_before":2,
                "ingredient_rows":{{{ingredientRows}}},"ingredient_rows_json":{{{JsonSerializer.Serialize(ingredientRows)}}},
                "seasoning_rows":{{{seasoningRows}}},"seasoning_rows_json":{{{JsonSerializer.Serialize(seasoningRows)}}},
                "output_inventory_acceptance_after_material_consumption":true,
                "craft_candidate_status":"ready_for_native_cooking_page"
              }]
            },"status":"available"}
          },
          "locations":{
            "route_graph":{"value":{"edges":[]},"status":"available"},
            "collision_grid":{"value":{"location_id":"FarmHouse","width":40,"height":40,"notable_tiles":[]},"status":"available"}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}}
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-17T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    internal static (SnapshotEnvelope Snapshot, string FridgeId) CookingInputs(string storage, int stack,
        bool seasoningStock, bool seasoningInFridge = false)
    {
        var snapshot = Snapshot();
        snapshot.SaveId.Value = "declared-cooking-stock"; snapshot.SaveId.Status = FieldStatus.Available;
        snapshot.PlayerId.Value = "1"; snapshot.PlayerId.Status = FieldStatus.Available;
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        var row = player["cooking"]!["value"]!["rows"]![0]!;
        var ingredient = row["ingredient_rows"]![0]!;
        var alias = storage == "player" ? "player:1" : storage == "built" ? "kitchen-fridge:FarmHouse" : "mini-fridge:FarmHouse:8,7";
        ingredient["native_consumption_plan"]![0]!["source_id"] = alias;
        ingredient["available_count_before_this_ingredient"] = stack;
        row["ingredient_rows_json"] = row["ingredient_rows"]!.ToJsonString();
        if (storage == "player") player["inventory"]!["value"]!.AsArray().Add(JsonNode.Parse(
            "{\"slot_index\":0,\"item_id\":\"176\",\"qualified_item_id\":\"(O)176\",\"stack\":" + stack + ",\"quality\":0,\"is_empty\":false}"));
        if (seasoningStock)
        {
            player["inventory"]!["value"]![0]!["stack"] = stack;
            row["seasoning_rows"]![0]!["available_count_before_seasoning"] = stack;
            if (seasoningInFridge)
            {
                row["seasoning_rows"]![0]!["native_consumption_plan"]![0]!["source_id"] = alias;
                player["inventory"]!["value"]!.AsArray().RemoveAt(0);
            }
            row["seasoning_rows_json"] = row["seasoning_rows"]!.ToJsonString();
        }
        var container = storage == "mini" ? alias : "kitchen-fridge:FarmHouse";
        row["material_container_ids"] = new JsonArray(container);
        row["material_container_topology_json"] = row["material_container_ids"]!.ToJsonString();
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var playerSlots = snapshot.State["player"].GetProperty("inventory").GetProperty("value").EnumerateArray().Select(item => new MaterialInventorySlot
        { SlotIndex = item.GetProperty("slot_index").GetInt32(), QualifiedItemId = item.GetProperty("qualified_item_id").GetString()!,
            Stack = item.GetProperty("stack").GetInt32(), Quality = 0, RuntimeType = "StardewValley.Object", MaximumStackSize = 999 }).ToArray();
        var fridgeId = storage == "mini" ? "chest:FarmHouse:8,7" : "chest:FarmHouse:9,8";
        var graph = new MaterialInventoryGraph { PlayerId = 1, PhysicalInventoryCount = 2, InventoryNodes = [new()
        { NodeId = "player:1", InventoryKind = "player_inventory", LocationId = "FarmHouse", OwnerPlayerId = 1,
            ActorUseAuthorized = true, SupplyState = "available", Slots = playerSlots }, new()
        { NodeId = fridgeId, InventoryKind = "fridge", LocationId = "FarmHouse", TileX = storage == "mini" ? 8 : 9,
            TileY = storage == "mini" ? 7 : 8, OwnerPlayerId = 1, ActorUseAuthorized = true, SupplyState = "available",
            Slots = [new() { SlotIndex = 0, QualifiedItemId = "(O)176", Stack = stack, Quality = 0,
                RuntimeType = "StardewValley.Object", MaximumStackSize = 999 }] }], AccessPoints = [new()
        { AccessPointId = "declared-native-fridge-access", NodeId = fridgeId, AccessKind = storage == "mini" ? "placed_chest" : "built_in_fridge",
            LocationId = "FarmHouse", TileX = storage == "mini" ? 8 : 9, TileY = storage == "mini" ? 7 : 8,
            IsFridge = true, IsPlayerChest = true, ActorUseAuthorized = true }] };
        if (seasoningInFridge)
            graph.InventoryNodes[1].Slots = [.. graph.InventoryNodes[1].Slots, new MaterialInventorySlot
                { SlotIndex = 1, QualifiedItemId = "(O)917", Stack = stack, Quality = 0,
                    RuntimeType = "StardewValley.Object", MaximumStackSize = 999 }];
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(new { material_inventory_graph = new { status = "available", value = graph } });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return (snapshot, fridgeId);
    }
}
