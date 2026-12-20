using System;
using System.Collections.Generic;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    // Project cost only. The source snapshot, selected destination and live
    // rebind remain authoritative; no projected position is dispatched.
    internal static bool TryBudgetContinuation(SnapshotEnvelope snapshot,
        IReadOnlyList<SmallModelPlanStep> accepted, SmallModelPlanStep travel)
    {
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_x")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_y")) ||
            PlanTileProjection.EndTile(snapshot, accepted, accepted.Count) is not { } origin ||
            string.IsNullOrWhiteSpace(map) ||
            !string.IsNullOrWhiteSpace(travel.TargetLocation) &&
            !string.Equals(travel.TargetLocation, map, StringComparison.OrdinalIgnoreCase))
            return false;
        if (origin == PlanTileProjection.PlayerTile(snapshot)) return true;
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "collision_grid")) ||
            ReadStateFieldValue(snapshot, "locations", "collision_grid") is not { ValueKind: JsonValueKind.Object } grid ||
            ReadString(grid, "location_id") is { Length: > 0 } gridMap &&
            !string.Equals(gridMap, map, StringComparison.OrdinalIgnoreCase))
            return false;

        if (travel.Kind == "traverse_connector")
        {
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_connectors"))) return false;
            var action = PlanStepToAction(travel, 0, 1, false, false, string.Empty, map, origin.X, origin.Y);
            if (ConnectorPathFrom(action, snapshot, origin) is not int path ||
                path > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles) return false;
            var parameters = new List<SmallModelActionParameter>(travel.Parameters);
            travel.EstimatedMinutes = SetConnectorBudget(parameters, path,
                ReadParameter(action, "recovery_step_kind") == ConnectorRouteExecutionBudgetPolicy.RecoveryRouteStepKind);
            travel.Parameters = parameters.ToArray();
            return true;
        }

        if (travel.TargetTileX is not int x || travel.TargetTileY is not int y ||
            PlanTileProjection.PlayerTile(snapshot) is not { } start) return false;
        var blocked = ReadBlockedCollisionTiles(grid);
        var unsupported = ReadUnsupportedRouteActionTiles(snapshot);
        int? Distance((int X, int Y) tile) => ShortestPathLength(tile.X, tile.Y, x, y,
            ReadInt(grid, "width"), ReadInt(grid, "height"), blocked, unsupported);
        if (Distance(origin) is not int next || Distance(start) is not int original) return false;
        foreach (var parameter in travel.Parameters)
            if (parameter.Name == "max_movement_tiles" &&
                (!int.TryParse(parameter.Value, out var cap) || next > cap)) return false;
        if (next > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles ||
            !travel.EstimatedMinutes.HasValue) return false;

        // Walk estimates also include action-specific overhead. Charge added
        // travel without discounting that overhead or claiming an unproven saving.
        if (next > original)
            travel.EstimatedMinutes +=
                GameClockBudgetPolicy.TicksToGameMinutes((next - original) * 60);
        return true;
    }
}
