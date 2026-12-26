using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;

namespace StardewAI.Core.Tests;

internal static class TeacherLocalPlantingFixture
{
    internal static SnapshotEnvelope FarmInput(string id, int stack, bool spare = false, bool afterFirst = false)
    {
        var (s, _) = Source("ordinary");
        var fertilizer = id == "368";
        var state = JsonSerializer.SerializeToNode(s.State)!;
        var slots = new[] { 2, 8 }.Take(spare ? 2 : 1).Select(slot => new
        {
            slot_index = slot, item_id = id, qualified_item_id = "(O)" + id, quality = 0,
            stack = slot == 2 ? stack : 1, runtime_type = "StardewValley.Object", maximum_stack_size = 999,
            seed_id = fertilizer ? "" : "472"
        }).ToArray();
        state["player"]!["inventory"]!["value"] = JsonSerializer.SerializeToNode(slots);
        state["player"]!["seed_inventory"]!["value"] = fertilizer ? new JsonArray() : JsonSerializer.SerializeToNode(slots);
        var farm = state["farm"]!;
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"] = JsonSerializer.SerializeToNode(slots);
        farm["crop_catalog"]!["value"] = JsonSerializer.SerializeToNode(new[] { "472", "474", "475", "427", "429" }
            .Select(seed => new { seed_id = seed, grow_days = 5, harvest_item_id = "24", harvest_item_qualified_id = "(O)24" }));
        var context = state["current_location"]!["planting_context"]!["value"]!;
        context["season"] = "spring";
        foreach (var tile in context["hoe_dirt_tiles"]!.AsArray())
        {
            var used = afterFirst && tile!["tile_x"]!.GetValue<int>() == 3;
            tile!["has_crop"] = used && !fertilizer;
            tile["seed_results"] = fertilizer ? new JsonArray() : JsonSerializer.SerializeToNode(slots.Select(row =>
                new { row.slot_index, seed_id = "472", hard_rule_allows_planting = !used,
                    can_mature_before_season_end_with_paddy_if_eligible = true, days_remaining_in_season = 27 }));
            if (fertilizer)
                tile["fertilizer_results"] = JsonSerializer.SerializeToNode(slots.Select(row =>
                    new { row.slot_index, row.item_id, row.qualified_item_id, row.stack, hard_rule_allows_application = !used }));
        }
        s.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }

    internal static (SnapshotEnvelope, StrategyCommitmentLedger) Source(string scenario, string seed = "472")
    {
        var frame = MaterialTransferTestFixture.Snapshot(false);
        frame.SaveId = new() { Status = "available", Value = "s" };
        frame.PlayerId = new() { Status = "available", Value = "1" };
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        frame.State["time"] = JsonSerializer.SerializeToElement(new
            { season = Field("spring"), weather = Field("sun"), time = Field(scenario == "no_time" ? 1900 : 800) });
        frame.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = scenario == "menu" }) });
        var packet = scenario == "mixed" ? "770" : seed;
        var bag = new[] { new { slot_index = 2, item_id = packet, qualified_item_id = "(O)" + packet,
            seed_id = seed, stack = 2, quality = 0, crop_catalog_match = true } };
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        player["inventory"] = Field(bag);
        player["seed_inventory"] = Field(bag);
        player["energy"] = Field(scenario == "energy" ? 0 : 100);
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var farm = JsonSerializer.SerializeToNode(frame.State["farm"])!;
        var slot = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]![0]!;
        slot["qualified_item_id"] = "(O)" + packet;
        slot["stack"] = scenario == "stale_stack" ? 1 : 2;
        var crops = Enumerable.Range(0, scenario switch { "empty" => 0, "crow" => 15, _ => 1 }).Select(i => new
        {
            location_id = "Farm", tile_x = i, tile_y = 9, dead = false, is_garden_pot = false,
            harvest_outcome_stochastic = false, harvest_source_seed_id = scenario == "other_crop" ? "other" : seed,
            current_phase = scenario == "mature_batch" ? 3 : 0, day_of_current_phase = 0
        }).ToArray();
        farm["crops"] = Field(crops);
        farm["crop_catalog"] = Field(new[] { new { seed_id = seed, harvest_item_id = "produce",
            harvest_item_qualified_id = "(O)produce", harvest_unit_sale_price = 30, harvest_min_stack = 1 } });
        frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        int y = scenario switch { "far" => 10, "diagonal" => 7, _ => 6 };
        var tiles = new[] { 3, 5 }.Select(x => new
        {
            tile_x = x, tile_y = y, has_crop = false, is_garden_pot = false,
            seed_results = new[] { new { slot_index = 2, seed_id = seed, crop_catalog_match = true,
                hard_rule_allows_planting = true, season_allowed = true, can_plant_seeds_here = true,
                can_mature_before_season_end_with_paddy_if_eligible = scenario == "unknown_maturity" ? (bool?)null : true,
                adjusted_grow_days_with_paddy_if_eligible = 5, days_remaining_in_season = scenario == "last_day" ? 4 : 5 } }
        }).ToArray();
        var dirt = tiles.Select(t => new { t.tile_x, t.tile_y, has_crop = scenario == "occupied",
            hoe_dirt_state = scenario == "dry" ? 0 : 1 }).ToArray();
        frame.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            crops = Field(crops), terrain_features = Field(scenario == "no_soil" ? [] : dirt),
            planting_context = Field(new { location_id = "Farm", is_farm = true, hoe_dirt_tiles = tiles })
        });
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var ledger = new StrategyCommitmentLedger { LedgerId = "test", SaveId = scenario == "wrong_save" ? "x" : "s",
            PlayerId = "1", SourceStateHash = frame.StateHash };
        if (scenario == "active_owner") ledger.CropPlantingCommitments = [new() { Status = "active" }];
        return (frame, ledger);
    }
}
