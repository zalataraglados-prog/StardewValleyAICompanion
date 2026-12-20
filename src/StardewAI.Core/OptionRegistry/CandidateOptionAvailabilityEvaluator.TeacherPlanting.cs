using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    // Farm.addCrows starts checking at 16 crops. No protection proof here;
    // larger layouts and opening new ground stay with the crop planner.
    private const int FirstCrowCheck = 16;

    private void AddLocalPlanting(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        OptionAvailabilityEnvelope availability)
    {
        bool Known(string section, string field) => ReadableStatus(ReadStateFieldStatus(snapshot, section, field));
        if (!Known("player", "location_id") || ReadStateFieldString(snapshot, "player", "location_id") != "Farm" ||
            !Known("player", "seed_inventory") || !Known("player", "energy") ||
            ReadStateFieldValue(snapshot, "player", "seed_inventory") is not { ValueKind: JsonValueKind.Array } seeds ||
            seeds.GetArrayLength() == 0 || !Known("farm", "crops") || !Known("farm", "crop_catalog") ||
            ReadStateFieldValue(snapshot, "farm", "crops") is not { ValueKind: JsonValueKind.Array } crops ||
            crops.GetArrayLength() == 0 || crops.GetArrayLength() + 1 >= FirstCrowCheck ||
            !Known("current_location", "planting_context") || !Known("current_location", "terrain_features") ||
            ReadStateFieldValue(snapshot, "current_location", "planting_context") is not { ValueKind: JsonValueKind.Object } context ||
            ReadString(context, "location_id") != "Farm" || ReadBool(context, "is_farm") != true ||
            !context.TryGetProperty("hoe_dirt_tiles", out var tiles) || tiles.ValueKind != JsonValueKind.Array ||
            ReadStateFieldValue(snapshot, "current_location", "terrain_features") is not { ValueKind: JsonValueKind.Array } terrain ||
            ActiveMenuOpenForCandidate(snapshot)) return;

        var px = ReadStateFieldIntOptional(snapshot, "player", "tile_x");
        var py = ReadStateFieldIntOptional(snapshot, "player", "tile_y");
        var wet = terrain.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object &&
                NullableReadInt(row, "hoe_dirt_state") == 1 && ReadBool(row, "has_crop") == false)
            .Select(row => (NullableReadInt(row, "tile_x"), NullableReadInt(row, "tile_y"))).ToHashSet();
        var nearby = tiles.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object &&
            NullableReadInt(t, "tile_x") is int x && NullableReadInt(t, "tile_y") is int y &&
            PlanTileProjection.Adjacent(px, py, x, y) && wet.Contains((x, y)) &&
            ReadBool(t, "has_crop") == false && ReadBool(t, "is_garden_pot") == false).ToArray();
        if (nearby.Length == 0) return;

        var catalog = CropCatalogBySeed(snapshot);
        var costs = SeedUnitCosts(snapshot);
        var allowed = new Dictionary<(int Slot, string Id), bool>();
        var rows = new List<EventCandidate>();
        foreach (var tile in nearby)
        {
            var x = ReadInt(tile, "tile_x");
            var y = ReadInt(tile, "tile_y");
            if (!tile.TryGetProperty("seed_results", out var results) || results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() == 0 ||
                CropMaintenanceCapacityEvaluator.Evaluate(snapshot, "Farm",
                    [new(x, y, true, false, false, false)]) is not { MovementTileCount: 0, BlockingReasons.Length: 0 })
                continue;
            foreach (var row in PlantSeedCandidatesForTile(snapshot, tile, "Farm", catalog, costs))
            {
                if (!row.Available || row.SlotIndex is not int slot ||
                    results.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object &&
                        NullableReadInt(r, "slot_index") == slot).ToArray() is not [var result] ||
                    !ConfirmedBatch(snapshot, crops, result, row.ItemId) ||
                    !catalog.TryGetValue(row.ItemId, out var crop) || string.IsNullOrWhiteSpace(crop.HarvestItemId))
                    continue;
                if (!allowed.TryGetValue((slot, row.ItemId), out var free))
                    allowed[(slot, row.ItemId)] = free = LocalPlantingSupply.CanSpend(snapshot, ledger, slot, row.ItemId, row.Quantity);
                if (!free) continue;
                row.Parameters = row.Parameters.Append(Parameter(LocalPlantingSupply.Marker, LocalPlantingSupply.Stamp(ledger))).ToArray();
                rows.Add(MaintenancePlanting(row));
            }
        }
        if (rows.Count == 0) return;
        var support = EvaluateOne(snapshot, new OptionAvailabilityCandidate { OptionId = "farm.maintain_crops" },
            ledger, rows.ToArray());
        if (support.Available && support.EventCandidates.Length != 0)
            availability.Options = availability.Options.Append(support).ToArray();
    }

    private static bool ConfirmedBatch(SnapshotEnvelope snapshot, JsonElement crops, JsonElement result, string id)
    {
        var packet = PlantingPacket.Read(snapshot, result);
        return !packet.Mixed && packet.Id == id && ReadBool(result, "crop_catalog_match") == true &&
            ReadBool(result, "season_allowed") == true && ReadBool(result, "can_plant_seeds_here") == true &&
            ReadBool(result, "can_mature_before_season_end_with_paddy_if_eligible") == true &&
            NullableReadInt(result, "adjusted_grow_days_with_paddy_if_eligible") is int grow && grow > 0 &&
            NullableReadInt(result, "days_remaining_in_season") >= grow &&
            crops.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.Object && ReadString(c, "location_id") == "Farm" &&
                ReadString(c, "harvest_source_seed_id") == id && ReadBool(c, "dead") == false &&
                ReadBool(c, "is_garden_pot") == false && ReadBool(c, "harvest_outcome_stochastic") == false &&
                NullableReadInt(c, "current_phase") == 0 && NullableReadInt(c, "day_of_current_phase") == 0);
    }
}
