using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    // Expose only unowned field work to the global Teacher. Keep one option entry
    // when a ripe crop and an eligible planting tile are both visible.
    private void AddLocalCropWork(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        OptionAvailabilityEnvelope availability, bool planting, bool harvest)
    {
        EventCandidate[] rows = harvest ? LocalHarvestCandidates(snapshot, ledger) : [];
        if (planting) rows = [.. rows, .. LocalPlantingCandidates(snapshot, ledger)];
        if (rows.Length == 0) return;

        var support = EvaluateOne(snapshot, new OptionAvailabilityCandidate { OptionId = "farm.maintain_crops" },
            ledger, rows);
        if (support.Available && support.EventCandidates.Length != 0)
            availability.Options = availability.Options.Append(support).ToArray();
    }

    private static EventCandidate[] LocalHarvestCandidates(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger)
    {
        if (SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            string.IsNullOrWhiteSpace(ledger.LedgerId) ||
            snapshot.SaveId.Status != FieldStatus.Available || snapshot.SaveId.Value != ledger.SaveId ||
            snapshot.PlayerId.Status != FieldStatus.Available || snapshot.PlayerId.Value != ledger.PlayerId ||
            ledger.PreparedInventoryConsumption is not null || ledger.PreparedMaterialTransfer is not null ||
            ledger.CropPlantingCommitments.Any(c => c.Status == StrategyCommitmentStatuses.Active) ||
            ActiveMenuOpenForCandidate(snapshot) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            ReadStateFieldString(snapshot, "player", "location_id") != "Farm" ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "crops")) ||
            CurrentLocationCropArray(snapshot) is not { ValueKind: JsonValueKind.Array } local ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "farm", "crops")) ||
            ReadStateFieldValue(snapshot, "farm", "crops") is not { ValueKind: JsonValueKind.Array } plots)
            return [];

        // Farm-wide observations alone cannot authorize harvesting from another map.
        // The crop owner records batch quantities, not a per-tile release.
        static bool Ripe(JsonElement crop) => crop.ValueKind == JsonValueKind.Object &&
            ReadString(crop, "location_id") == "Farm" && ReadBool(crop, "ready_for_harvest") == true &&
            ReadBool(crop, "dead") == false && ReadBool(crop, "is_garden_pot") == false &&
            ReadBool(crop, "forage_crop") == false && ReadBool(crop, "harvest_outcome_resolved") == true &&
            NullableReadInt(crop, "tile_x") is >= 0 &&
            NullableReadInt(crop, "tile_y") is >= 0 &&
            !string.IsNullOrWhiteSpace(ReadString(crop, "harvest_source_seed_id")) &&
            !string.IsNullOrWhiteSpace(ReadString(crop, "harvest_item_id")) &&
            ReadString(crop, "harvest_item_qualified_id") == "(O)" + ReadString(crop, "harvest_item_id");
        static IEnumerable<JsonElement> UniqueRipe(JsonElement crops) => crops.EnumerateArray()
            .Where(c => c.ValueKind == JsonValueKind.Object)
            .GroupBy(c => (NullableReadInt(c, "tile_x"), NullableReadInt(c, "tile_y")))
            .Where(g => g.Count() == 1 && Ripe(g.First())).Select(g => g.First());

        var ready = UniqueRipe(plots).Select(Key).ToHashSet();
        if (ready.Count == 0) return [];
        ready.IntersectWith(UniqueRipe(local).Select(Key));
        if (ready.Count == 0) return [];
        var rows = HarvestCropCandidates(snapshot, crop => ready.Contains(Key(crop)) &&
            (ReadString(crop, "harvest_method") == "Scythe" ||
             ReadString(crop, "harvest_method") == "Grab" &&
             ActionQueueCompiler.InventoryMayAcceptHarvestYield(snapshot, crop)));

        // A ripe crop has no opening hours. Quote a reachable stand and the native
        // action on this frame. The joint calendar still budgets the full return.
        var minutes = PlannedDayClose.AvailableMinutes(now, []);
        var result = new List<EventCandidate>(rows.Length);
        foreach (var row in rows)
        {
            if (row.TileX is not int x || row.TileY is not int y ||
                FindBestStandTile(snapshot, x, y) is not { } stand ||
                stand.Distance > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles) continue;
            var ticks = CollectionApproachBudget.Ticks(stand.Distance, harvest: true);
            if (GameClockBudgetPolicy.TicksToGameMinutes(ticks) > minutes) continue;
            row.EstimatedTicks = ticks;
            row.AllowedNow = row.AllowedToday = true;
            result.Add(row);
        }
        return result.ToArray();

        static (int X, int Y, string Seed, string Item, string Method) Key(JsonElement crop) =>
            (ReadInt(crop, "tile_x"), ReadInt(crop, "tile_y"), ReadString(crop, "harvest_source_seed_id"),
                ReadString(crop, "harvest_item_qualified_id"), ReadString(crop, "harvest_method"));
    }
}
