using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class GrandpaDailySubgoalResolver
{
    // Compare the first unit only. The lightweight snapshot does not prove
    // how many sites are usable. Layout, clearance, routes and subsequent
    // care still belong to the existing crop Teacher, not this handoff.
    private static bool PreferInitialCropReview(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        decimal deferred, bool requireCurrentSite = false)
    {
        if (ledger is null || ledger.PreparedInventoryConsumption is not null || ledger.PreparedMaterialTransfer is not null ||
            ledger.CropPlantingCommitments.Any(c => c.Status == StrategyCommitmentStatuses.Active) ||
            snapshot.SaveId.Status != FieldStatus.Available || ledger.SaveId != snapshot.SaveId.Value ||
            snapshot.PlayerId.Status != FieldStatus.Available || ledger.PlayerId != snapshot.PlayerId.Value ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "farm", "crops")) ||
            ReadStateFieldValue(snapshot, "farm", "crops") is not { ValueKind: JsonValueKind.Array } crops ||
            crops.GetArrayLength() != 0 || ReadCropWindow(snapshot) is not { } window ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            ReadStateFieldString(snapshot, "player", "location_id") != "Farm" ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "seed_inventory")) ||
            ReadStateFieldValue(snapshot, "player", "seed_inventory") is not { ValueKind: JsonValueKind.Array } seeds ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } bag)
            return false;

        var items = bag.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object &&
            !ReadBool(i, "is_empty") && ReadInt(i, "stack") > 0).ToArray();
        if (!items.Any(i => ReadString(i, "runtime_type") == "StardewValley.Tools.Hoe")) return false;
        var claims = PlayerMaterialClaimScope.Read(ledger);
        var bySeed = window.Catalog.EnumerateArray().ToLookup(row => ReadString(row, "seed_id"), StringComparer.Ordinal);
        foreach (var seed in seeds.EnumerateArray())
        {
            if (!ReadBool(seed, "crop_catalog_match") || ReadIntOptional(seed, "slot_index") is not int slot ||
                slot < 0 || claims?.Guards(slot) == true || ReadInt(seed, "stack") <= 0 ||
                items.Where(i => ReadIntOptional(i, "slot_index") == slot).ToArray() is not [var item] ||
                ReadString(item, "qualified_item_id") != ReadString(seed, "qualified_item_id") ||
                ReadInt(item, "stack") != ReadInt(seed, "stack") ||
                ReadIntOptional(item, "sell_to_store_price") is not int seedValue || seedValue < 0)
                continue;
            var id = ReadString(seed, "seed_id");
            if (string.IsNullOrWhiteSpace(id) || ReadString(item, "item_id") != id ||
                string.IsNullOrWhiteSpace(ReadString(item, "qualified_item_id")) ||
                bySeed[id].ToArray() is not [var crop] ||
                !crop.TryGetProperty("seasons", out var seasons) || seasons.ValueKind != JsonValueKind.Array ||
                !seasons.EnumerateArray().Any(s => s.ValueKind == JsonValueKind.String &&
                    string.Equals(s.GetString(), window.Season, StringComparison.OrdinalIgnoreCase)) ||
                ReadIntOptional(crop, "plantable_location_rule_count") != 0 ||
                !crop.TryGetProperty("needs_watering", out var water) ||
                water.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                continue;

            var growth = ReadInt(crop, "grow_days");
            var minimum = ReadInt(crop, "harvest_min_stack");
            var price = ReadInt(crop, "harvest_unit_sale_price");
            if (price <= 0 || minimum <= 0 || growth > window.End - window.Today ||
                !CropProductionObligationProjector.FirstHarvestFitsWindow(window.Today, growth, window.End) ||
                !CanStartOneSite(snapshot, items, water.GetBoolean())) continue;
            var first = window.Today + growth;
            var harvest = CropProductionObligationProjector.Project(window.Today, first, first,
                null, 1, minimum, water.GetBoolean(), price);
            if (harvest.MinimumGrossRevenue - seedValue > deferred &&
                (!requireCurrentSite || HasCurrentPlantingSite(snapshot, ledger, crop, slot, ReadInt(seed, "stack"), water.GetBoolean())))
                return true;
        }
        return false;
    }

    // A previously excluded income direction may only request a new assessment
    // for an observable, reachable site and owned seed, not speculative clearing.
    private static bool HasCurrentPlantingSite(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        JsonElement crop, int slot, int stack, bool water)
    {
        var id = ReadString(crop, "seed_id");
        if (!string.Equals(ReadString(crop, "harvest_method"), "Grab", StringComparison.OrdinalIgnoreCase) ||
            ReadNullableBool(crop, "is_raised") != false || ReadNullableBool(crop, "is_paddy_crop") != false ||
            ActiveMenuOpenForCandidate(snapshot) || !LocalPlantingSupply.CanSpend(snapshot, ledger, slot, id, stack) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "planting_context")) ||
            ReadStateFieldValue(snapshot, "current_location", "planting_context") is not { ValueKind: JsonValueKind.Object } context ||
            ReadString(context, "location_id") != "Farm" || !ReadBool(context, "is_farm") ||
            !context.TryGetProperty("hoe_dirt_tiles", out var tiles) || tiles.ValueKind != JsonValueKind.Array)
            return false;

        foreach (var tile in tiles.EnumerateArray())
        {
            if (tile.ValueKind != JsonValueKind.Object || ReadNullableBool(tile, "has_crop") != false ||
                ReadNullableBool(tile, "is_garden_pot") != false || ReadString(tile, "occupied_object_qualified_id").Length != 0 ||
                NullableReadInt(tile, "tile_x") is not int x || NullableReadInt(tile, "tile_y") is not int y ||
                !tile.TryGetProperty("seed_results", out var rows) || rows.ValueKind != JsonValueKind.Array ||
                rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object &&
                    NullableReadInt(r, "slot_index") == slot).ToArray() is not [var result] ||
                !ReadBool(result, "hard_rule_allows_planting") || !ReadBool(result, "can_plant_seeds_here") ||
                !ReadBool(result, "crop_catalog_match") || !ReadBool(result, "season_allowed") ||
                !ReadBool(result, "can_mature_before_season_end_with_paddy_if_eligible") ||
                PlantingPacket.Read(snapshot, result) is not { Mixed: false, Stack: > 0, Id: var packet } || packet != id)
                continue;
            if (CropMaintenanceCapacityEvaluator.Evaluate(snapshot, "Farm",
                    [new(x, y, true, water, false, false)]).BlockingReasons.Length == 0)
                return true;
        }
        return false;
    }

    private static bool CanStartOneSite(SnapshotEnvelope snapshot, JsonElement[] items, bool water)
    {
        // Single-tile hoe upper energy bound and stationary action costs.
        const double hoeEnergy = 2;
        var ticks = CropMaintenanceBudgetPolicy.TillTicksPerTile + CropMaintenanceBudgetPolicy.PlantTicksPerTile;
        double waterEnergy = 0;
        if (water)
        {
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "watering_can_state")) ||
                !CropMaintenanceCapacityEvaluator.TryReadExactWateringCan(
                    ReadStateFieldValue(snapshot, "player", "watering_can_state"),
                    out var slot, out var left, out _, out var bottomless, out waterEnergy) ||
                (bottomless != true && left is not > 0) ||
                !items.Any(i => ReadIntOptional(i, "slot_index") == slot &&
                    ReadString(i, "runtime_type") == "StardewValley.Tools.WateringCan"))
                return false;
            ticks += CropMaintenanceBudgetPolicy.WaterToolTicksPerTile;
        }
        return DailyPlanResourceBudget.JointEnergyBudget(snapshot) >=
                hoeEnergy + waterEnergy + CropMaintenanceBudgetPolicy.MinimumEnergyReserve &&
            SnapshotGameClockBudgetReader.AvailableMinutes(snapshot, GameClockBudgetPolicy.AutonomousRecoveryStartTime) >=
                GameClockBudgetPolicy.TicksToGameMinutes(ticks);
    }
}
