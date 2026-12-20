using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Compare against the actual batch, including its shared walk. Do not replace
    // a deadline, a required action or a shipment with an assumed future benefit.
    private static PolicyEventCandidatePrediction? StorageBeforeShipping(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, SmallModelPlanEnvelope original, ISet<string> primary)
    {
        if (original.Steps is not [{ Kind: "move_to_tile", TargetTileX: int x, TargetTileY: int y } walk, _, ..] ||
            original.Steps.Skip(1).Any(s => s.Kind != "ship_inventory_item_to_bin") ||
            rows.Where(r => r.Rank == 1).Take(2).ToArray() is not [
                { Kind: "place_storage_item", OptionId: "farm.process_machines", Available: true,
                  TimelineStatus: "ready_now", EnergyCost: 0, SlotIndex: int slot,
                  TileX: int cx, TileY: int cy, BlockReasons.Length: 0 } chest] ||
            chest.AllowedNow == false || chest.AllowedToday == false ||
            primary.Contains(chest.CandidateId) || rows.Count(r => r.CandidateId == chest.CandidateId) != 1 ||
            chest.LocationId != walk.TargetLocation || chest.LocationId != ReadStateFieldString(snapshot, "player", "location_id") ||
            CandidateParameter(chest, CandidateOptionAvailabilityEvaluator.TeacherStorage) != "placement_pending" ||
            CandidateParameter(chest, "storage_role") != "ordinary_material" ||
            CandidateInt(chest, "inventory_stack_before") != 1 || CandidateInt(chest, "route_distance_tiles") != 0 ||
            CandidateInt(chest, "stand_tile_x") is not int standX || CandidateInt(chest, "stand_tile_y") is not int standY ||
            standX != ReadStateFieldIntOptional(snapshot, "player", "tile_x") ||
            standY != ReadStateFieldIntOptional(snapshot, "player", "tile_y") ||
            ParseCoordinate(chest.ExpectedEffect, "move_to_adjacent=") != (standX, standY) ||
            (x, y) == (standX, standY))
            return null;

        var batch = original.CandidateAudit.Where(a => a.Decision == "accepted").ToArray();
        var preparation = original.CandidateAudit.FirstOrDefault(a => a.CandidateId == chest.CandidateId);
        if (preparation is not { CandidateMinutes: > 0 } ||
            !preparation.Reasons.Contains("storage_recheck_after_prior_work") ||
            batch.Length != original.Steps.Length - 1 ||
            batch[^1].RemainingMinutesAfter is not int remaining || remaining < preparation.CandidateMinutes)
            return null;

        foreach (var accepted in batch)
        {
            if (!primary.Contains(accepted.CandidateId) ||
                rows.First(r => r.CandidateId == accepted.CandidateId) is not
                    { Kind: "ship_inventory_item_to_bin", Available: true, TimelineStatus: "ready_now",
                      ClosesAt: null, SlotIndex: int source } shipment ||
                shipment.LocationId != chest.LocationId || source == slot ||
                CandidateInt(shipment, "slot_index") != source) return null;
        }
        return StoragePlacementLayoutProjection.PreservesWalk(snapshot, chest.LocationId, cx, cy, x, y)
            ? chest : null;
    }
}
