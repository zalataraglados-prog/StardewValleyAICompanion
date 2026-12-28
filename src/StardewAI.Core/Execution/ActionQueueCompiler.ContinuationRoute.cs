using System;
using System.Collections.Generic;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    // Project cost only. The source snapshot, selected destination and live
    // rebind remain authoritative; no projected position is dispatched.
    internal static bool TryBudgetTravel(SnapshotEnvelope snapshot,
        IReadOnlyList<SmallModelPlanStep> accepted, SmallModelPlanStep travel, int? quotedTiles,
        bool separateSwing = false)
    {
        var first = accepted.Count == 0;
        if (first && quotedTiles is > 0)
            return ApplyWalkFloor(travel, quotedTiles.Value);

        // An unquoted first approach may need the existing native route repair.
        // A continuation, in contrast, must prove the new origin and path.
        if (PlanTileProjection.RouteOrigin(snapshot, accepted, travel.TargetLocation) is not { } origin)
            return first;
        if (origin == PlanTileProjection.PlayerTile(snapshot))
        {
            if (travel.Kind == "traverse_connector") return true;
            if (quotedTiles is > 0) return ApplyWalkFloor(travel, quotedTiles.Value);
        }
        if (PlanTileProjection.RouteGrid(snapshot) is not { } grid)
            return first;

        if (travel.Kind == "traverse_connector")
        {
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_connectors"))) return false;
            var map = ReadStateFieldString(snapshot, "player", "location_id");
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
        if (travel.Kind == "move_to_tile" && !blocked.Contains(TileKey(x, y)))
            InteriorDoorTransit.AllowPassage(snapshot, grid, blocked);
        var unsupported = ReadUnsupportedRouteActionTiles(snapshot);
        int? Distance((int X, int Y) tile) => ShortestPathLength(tile.X, tile.Y, x, y,
            ReadInt(grid, "width"), ReadInt(grid, "height"), blocked, unsupported);
        if (Distance(origin) is not int next) return first;
        if (origin == start) return ApplyWalkFloor(travel, next);
        if (Distance(start) is not int original) return false;
        foreach (var parameter in travel.Parameters)
            if (parameter.Name == "max_movement_tiles" &&
                (!int.TryParse(parameter.Value, out var cap) || next > cap)) return false;
        if (!travel.EstimatedMinutes.HasValue ||
            next > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles) return false;

        // Preserve action overhead. A shorter continuation cannot create credit
        // for work that is still required at the destination.
        if (separateSwing && quotedTiles == original)
            travel.EstimatedMinutes = Math.Max(0, travel.EstimatedMinutes.Value -
                ConnectorRouteExecutionBudgetPolicy.WalkMinutes(original)) +
                ConnectorRouteExecutionBudgetPolicy.WalkMinutes(next);
        else if (next > original)
            travel.EstimatedMinutes += ConnectorRouteExecutionBudgetPolicy.WalkMinutes(next - original);
        return ApplyWalkFloor(travel, next);
    }

    private static bool ApplyWalkFloor(SmallModelPlanStep travel, int distance)
    {
        if (distance > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles) return false;
        if (distance == 0) return true;
        travel.EstimatedMinutes = Math.Max(travel.EstimatedMinutes ?? 0,
            ConnectorRouteExecutionBudgetPolicy.WalkMinutes(distance));
        return true;
    }
}
