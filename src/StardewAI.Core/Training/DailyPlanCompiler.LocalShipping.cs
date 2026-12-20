using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Only reverse two already admitted errands. A shared trip, a shop/exit,
    // or another commitment needs a different comparison, not a prefix discount.
    private static PolicyEventCandidatePrediction? LocalWorkBeforeShipping(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, SmallModelPlanEnvelope original, ISet<string> primary)
    {
        if (original.Steps is not [{ Kind: "move_to_tile", TargetTileX: int x, TargetTileY: int y } trip,
                { Kind: "ship_inventory_item_to_bin" }, ..] ||
            original.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is not [var first, var second] ||
            !primary.Contains(first.CandidateId) || primary.Contains(second.CandidateId) ||
            rows.Where(r => r.CandidateId == first.CandidateId).ToArray() is not
                [{ Kind: "ship_inventory_item_to_bin", OptionId: "economy.ship_items", SlotIndex: >= 0,
                   AvailableStack: > 1, Quantity: 1, CanShip: true, UnitPrice: > 0,
                   AllowedNow: true, AllowedToday: true } ship] ||
            rows.Where(r => r.CandidateId == second.CandidateId).ToArray() is not [var local] ||
            !Untimed(ship) || !Untimed(local) || local.LocationId != trip.TargetLocation ||
            ship.LocationId != trip.TargetLocation ||
            CandidateParameter(ship, "grandpa_direction_id") != "earn_money" ||
            CandidateParameter(ship, "grandpa_source_state_hash") != snapshot.StateHash ||
            CandidateParameter(ship, "grandpa_binding_rule_id") != "grandpa.direct.earn_money" ||
            CandidateInt(ship, "route_stand_tile_x") != x || CandidateInt(ship, "route_stand_tile_y") != y ||
            !ShipmentLeavesStack(snapshot, ship))
            return null;

        if (PlanTileProjection.RouteGrid(snapshot) is null ||
            PlanTileProjection.RouteOrigin(snapshot, [], trip.TargetLocation) is null ||
            CandidateOptionAvailabilityEvaluator.CurrentRouteDistance(snapshot, x, y) is not int toBin ||
            CandidateInt(local, "stand_tile_x") is not int sx || CandidateInt(local, "stand_tile_y") is not int sy ||
            local.TileX is not int tx || local.TileY is not int ty || !PlanTileProjection.Adjacent(sx, sy, tx, ty) ||
            CandidateOptionAvailabilityEvaluator.CurrentRouteDistance(snapshot, sx, sy) is not int nearby ||
            nearby >= toBin || CandidateInt(local, "route_distance_tiles") != nearby)
            return null;

        return local.Kind switch
        {
            "clear_obstacle_tile" when original.Steps is [_, _, { Kind: "move_to_tile" } walk,
                { Kind: "clear_obstacle" }] && walk.TargetTileX == sx && walk.TargetTileY == sy => local,
            "collect_spawned_object" or "harvest_crop_tile" when original.Steps is [_, _,
                { Kind: "collect_spawned_object" or "harvest_crop" }] => local,
            _ => null
        };
    }

    private static bool ShipmentLeavesStack(SnapshotEnvelope snapshot, PolicyEventCandidatePrediction ship) =>
        CandidateInt(ship, "slot_index") == ship.SlotIndex && CandidateInt(ship, "available_stack") == ship.AvailableStack &&
        ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) &&
        ReadStateFieldValue(snapshot, "player", "inventory") is { ValueKind: JsonValueKind.Array } inventory &&
        inventory.EnumerateArray().Where(i => ReadIntOptional(i, "slot_index") == ship.SlotIndex).ToArray() is [var source] &&
        ReadIntOptional(source, "stack") == ship.AvailableStack && !string.IsNullOrWhiteSpace(ship.QualifiedItemId) &&
        ReadString(source, "qualified_item_id") == ship.QualifiedItemId;

    private static bool Untimed(PolicyEventCandidatePrediction row) =>
        row.Available && row.AllowedNow != false && row.AllowedToday != false && row.TimelineStatus == "ready_now" &&
        row.BlockReasons.Length == 0 && row.GateReasons.Length == 0 && row.ScheduledWaitCost is null or 0 &&
        !row.ClosesAt.HasValue && !row.EffectiveOpenTime.HasValue &&
        !row.Parameters.Any(p => p.Name.StartsWith("quest_", StringComparison.Ordinal));

    // An explicit adjacent swing leaves the player on the approach tile, not
    // on the obstacle. Project only this tested pair; never change a live origin.
    private static IReadOnlyList<SmallModelPlanStep> TravelPrefix(List<SmallModelPlanStep> steps,
        PolicyEventCandidatePrediction? localWork)
    {
        if (localWork?.Kind != "clear_obstacle_tile") return steps;
        return steps switch
        {
            [{ Kind: "move_to_tile" } approach, { Kind: "clear_obstacle" }] => [approach],
            [{ Kind: "clear_obstacle" }] => [],
            _ => steps
        };
    }

    private static bool PreservesPairAndSavesTime(SmallModelPlanEnvelope original, SmallModelPlanEnvelope alternative)
    {
        var before = original.CandidateAudit.Where(a => a.Decision == "accepted").ToArray();
        var after = alternative.CandidateAudit.Where(a => a.Decision == "accepted").ToArray();
        return after is [var work, var shipment] && work.CandidateId == before[1].CandidateId &&
            shipment.CandidateId == before[0].CandidateId &&
            alternative.Steps is [.., { Kind: "move_to_tile" }, { Kind: "ship_inventory_item_to_bin" }] &&
            work.CandidateMinutes + shipment.CandidateMinutes < before[0].CandidateMinutes + before[1].CandidateMinutes;
    }
}
