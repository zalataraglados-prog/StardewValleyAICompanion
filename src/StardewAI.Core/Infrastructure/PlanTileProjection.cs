using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class PlanTileProjection
{
    internal static (int X, int Y)? RouteOrigin(SnapshotEnvelope snapshot,
        IReadOnlyList<SmallModelPlanStep> accepted, string destination)
    {
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_x")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_y")) ||
            string.IsNullOrWhiteSpace(map) ||
            !string.IsNullOrWhiteSpace(destination) &&
            !string.Equals(destination, map, StringComparison.OrdinalIgnoreCase))
            return null;
        return EndTile(snapshot, accepted, accepted.Count);
    }

    internal static JsonElement? RouteGrid(SnapshotEnvelope snapshot)
    {
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "collision_grid")) ||
            ReadStateFieldValue(snapshot, "locations", "collision_grid") is not { ValueKind: JsonValueKind.Object } grid ||
            ReadString(grid, "location_id") is { Length: > 0 } gridMap &&
            !string.Equals(gridMap, ReadStateFieldString(snapshot, "player", "location_id"), StringComparison.OrdinalIgnoreCase))
            return null;
        return grid;
    }

    // A target object is not a stand tile. Do not look through an action whose
    // native outcome can move the player to an unspecified position or map.
    internal static (int X, int Y)? EndTile(SnapshotEnvelope snapshot,
        IReadOnlyList<SmallModelPlanStep> steps, int count)
    {
        var location = ReadStateFieldString(snapshot, "player", "location_id");
        for (var i = count - 1; i >= 0; i--)
        {
            var step = steps[i];
            if (step.Kind is "wait_ticks" or "close_menu" or "select_safe_item_slot" or
                "buy_shop_item" or "sell_inventory_item" or "catch_fish" or "ship_inventory_item_to_bin")
                continue;
            if (MovesOnMap(step, location))
                return (step.TargetTileX!.Value, step.TargetTileY!.Value);
            if (step.Kind == "traverse_connector" || string.IsNullOrWhiteSpace(location) ||
                !string.Equals(step.TargetLocation, location, StringComparison.OrdinalIgnoreCase))
                return null;
            // The personal menu consumes material in place. A workbench has its
            // own approach and must still prove a stand below.
            if (step.Kind == "craft_storage_item" &&
                step.Parameters.Where(p => p.Name == "crafting_source").ToArray()
                    is [{ Value: "native_personal_crafting_menu" }])
                continue;
            if (AdjacentWorkApproach.Applies(step))
                return AdjacentWorkApproach.Read(step)?.End;
            if (step.Kind == "clear_obstacle")
            {
                // A swing does not walk onto the removed obstacle. Only carry
                // forward a proven adjacent approach, never the target itself.
                if (!step.SafetyConstraints.Contains("executor_requires_adjacent_target") ||
                    step.TargetTileX is not int tx || step.TargetTileY is not int ty ||
                    EndTile(snapshot, steps, i) is not { } prior ||
                    !Adjacent(prior.X, prior.Y, tx, ty)) return null;
                return prior;
            }
            int? Stand(string axis) =>
                step.Parameters.Where(p => p.Name == "stand_tile_" + axis).ToArray() is [var p] &&
                int.TryParse(p.Value, out var value) ? value : null;
            return Stand("x") is int x && Stand("y") is int y ? (x, y) : null;
        }
        return PlayerTile(snapshot);
    }

    internal static (int X, int Y)? PlayerTile(SnapshotEnvelope snapshot) =>
        ReadStateFieldIntOptional(snapshot, "player", "tile_x") is int x &&
        ReadStateFieldIntOptional(snapshot, "player", "tile_y") is int y ? (x, y) : null;

    internal static bool MovesOnMap(SmallModelPlanStep step, string location) =>
        step.Kind == "move_to_tile" && step.TargetTileX.HasValue && step.TargetTileY.HasValue &&
        (string.IsNullOrWhiteSpace(step.TargetLocation) ||
         string.Equals(step.TargetLocation, location, StringComparison.OrdinalIgnoreCase));

    internal static bool Adjacent(int? x, int? y, int targetX, int targetY) =>
        x.HasValue && y.HasValue && Math.Abs(x.Value - targetX) + Math.Abs(y.Value - targetY) == 1;

    // Only disprove a direct interaction. A candidate carrying its own approach
    // is validated from that approach, not from the previous errand's end tile.
    internal static bool DisplacesInteraction(
        IReadOnlyList<SmallModelPlanStep> accepted, SmallModelPlanStep[] next)
    {
        if (next is not [{ Kind: "interact", TargetTileX: int x, TargetTileY: int y } action, ..] ||
            string.IsNullOrWhiteSpace(action.TargetLocation) ||
            action.Parameters.Any(p => p.Name == "interaction_kind" && p.Value == "community_center_note"))
            return false;

        for (var i = accepted.Count - 1; i >= 0; i--)
        {
            var step = accepted[i];
            if (step.Kind == "traverse_connector")
                break;
            if (MovesOnMap(step, action.TargetLocation))
                return !Adjacent(step.TargetTileX, step.TargetTileY, x, y);
        }
        return false;
    }
}
