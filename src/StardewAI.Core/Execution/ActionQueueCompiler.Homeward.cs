using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    // Use the same walkability and gate checks as recovery, including for cabins.
    public static bool HasDirectHomeRoute(SnapshotEnvelope snapshot, string home) =>
        DirectHomeLeg(snapshot, home) is not null;

    public static bool HasBlockedHomeRoute(SnapshotEnvelope snapshot, string home) =>
        ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "home_context")) &&
        ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_graph")) &&
        ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_connectors")) &&
        ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "collision_grid")) &&
        ReadStateFieldValue(snapshot, "current_location", "home_context") is { ValueKind: JsonValueKind.Object } context &&
        ReadString(context, "home_location_id") == home &&
        ReadStateFieldValue(snapshot, "locations", "route_graph") is { ValueKind: JsonValueKind.Object } graph &&
        ReadResolvedRouteGraphEdges(graph).Any(edge => edge.TargetLocation == home &&
            edge.FromLocation == ReadStateFieldString(snapshot, "player", "location_id") &&
            IsRecoveryConnectorKind(edge.Kind) && FindMatchingCurrentRouteConnector(snapshot, edge).HasValue) &&
        BuildRecoveryRoutePlan(snapshot) is { Step: null } route &&
        route.BlockReasons.Contains("recovery_current_connector_start_segment_unreachable");

    // A cost estimate only: the current grid must still block the actual trip.
    public static int? HomeRepairReserve(SnapshotEnvelope snapshot, string home, int standX, int standY, int x, int y) =>
        HasBlockedHomeRoute(snapshot, home) && Distance(standX, standY, x, y) == 1
            ? HomewardMinutes(snapshot, ReadStateFieldString(snapshot, "player", "location_id"),
                standX, standY, out _, (x, y))
            : null;

    private static RecoveryRouteStep? DirectHomeLeg(SnapshotEnvelope snapshot, string home) =>
        ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "home_context")) &&
        ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_graph")) &&
        BuildRecoveryRoutePlan(snapshot).Step is { RemainingConnectorCount: 1 } leg &&
        leg.Edge.TargetLocation == home ? leg : null;

    internal static Func<int, int, bool>? AdvancesDirectHomeLeg(SnapshotEnvelope snapshot, string home,
        Func<int, int, int>? requireDirectWalk = null)
    {
        if (DirectHomeLeg(snapshot, home) is not { PathTiles: > 0 } current) return null;
        return AdvancesSameLeg(snapshot, home, current, requireDirectWalk);
    }

    // A departure can have more than one hop. Price only the current walk;
    // the original home quote still has to cover the entire remaining trip.
    internal static Func<int, int, bool>? AdvancesHomeDeparture(SnapshotEnvelope snapshot, string home,
        Func<int, int, int>? requireDirectWalk)
    {
        if (ReadStateFieldValue(snapshot, "current_location", "home_context") is not { ValueKind: JsonValueKind.Object } context ||
            ReadString(context, "home_location_id") != home ||
            BuildRecoveryRoutePlan(snapshot).Step is not { PathTiles: > 0 } current) return null;
        return AdvancesSameLeg(snapshot, home, current, requireDirectWalk);
    }

    private static Func<int, int, bool>? AdvancesSameLeg(SnapshotEnvelope snapshot, string home,
        RecoveryRouteStep current, Func<int, int, int>? requireDirectWalk)
    {
        if (requireDirectWalk is not null &&
            (PlanTileProjection.PlayerTile(snapshot) is not { } start ||
             HomewardMinutes(snapshot, current.Edge.FromLocation, start.X, start.Y, out _) is null))
            return null;
        return (x, y) => BuildReachableRoutePlan(snapshot, current.Edge.FromLocation, home, (x, y)).Step is
            { } next && next.RemainingConnectorCount == current.RemainingConnectorCount &&
            next.Edge.TargetLocation == current.Edge.TargetLocation && next.Edge.Kind == current.Edge.Kind &&
            next.Edge.FromX == current.Edge.FromX && next.Edge.FromY == current.Edge.FromY &&
            next.PathTiles < current.PathTiles &&
            (requireDirectWalk is null || next.Edge.TargetX == current.Edge.TargetX &&
                next.Edge.TargetY == current.Edge.TargetY && requireDirectWalk(x, y) == current.PathTiles - next.PathTiles);
    }

    // Estimate from the end of work, not the original player tile. Never use the
    // source map's collision grid as evidence for a different map.
    internal static int? HomewardMinutes(SnapshotEnvelope snapshot, string map, int x, int y,
        out int comparisonAdjustment, (int X, int Y)? clearForQuote = null)
    {
        comparisonAdjustment = 0;
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "home_context")) ||
            ReadStateFieldValue(snapshot, "current_location", "home_context") is not { ValueKind: JsonValueKind.Object } home ||
            !ReadBool(home, "home_available") || !ReadBool(home, "bed_tile_has_bed") ||
            ReadNullableInt(home, "bed_tile_x") is not int bedX || ReadNullableInt(home, "bed_tile_y") is not int bedY ||
            ReadString(home, "home_location_id") is not { Length: > 0 } target || string.IsNullOrWhiteSpace(map))
            return null;
        var current = ReadStateFieldString(snapshot, "player", "location_id");
        var minutes = GameClockBudgetPolicy.TicksToGameMinutes(240); // recovery_sleep_immediately
        if (map == current && map == target)
        {
            if (PlanTileProjection.RouteGrid(snapshot) is null ||
                NativeSleepTargetProjection.SelectApproachTile(snapshot, bedX, bedY, (x, y)) is not { } stand)
                return null;
            return minutes + ConnectorRouteExecutionBudgetPolicy.WalkMinutes(stand.Distance);
        }

        if (map != target)
        {
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_graph")) ||
                ReadStateFieldValue(snapshot, "locations", "route_graph") is not { ValueKind: JsonValueKind.Object } graph)
                return null;
            if (map == current)
            {
                if (PlanTileProjection.RouteGrid(snapshot) is null ||
                    BuildReachableRoutePlan(snapshot, map, target, (x, y), clearForQuote).Step is not { } first ||
                    clearForQuote.HasValue && first.RemainingConnectorCount != 1 ||
                    first.PathTiles > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles ||
                    first.Edge.TargetX is not int ax || first.Edge.TargetY is not int ay)
                    return null;
                minutes += ConnectorRouteExecutionBudgetPolicy.RecoveryTravelGameMinutes(first.PathTiles);
                // Only for marginal work comparisons. Remove the difference in
                // travel rates on this map, not the connector overhead or margin.
                comparisonAdjustment = ConnectorRouteExecutionBudgetPolicy.WalkMinutes(first.PathTiles) -
                    GameClockBudgetPolicy.MovementTilesToGameMinutes(first.PathTiles);
                (map, x, y) = (first.Edge.TargetLocation, ax, ay);
            }
            if (map != target)
            {
                // Remote service/gated transport needs new live eligibility; a
                // structural edge alone is not a promise of evening passage.
                var edges = ReadResolvedRouteGraphEdges(graph)
                    .Where(e => e.Kind is "warp" or "building_door" or "touch_action_warp").ToArray();
                var suffix = FindResolvedRouteGraphPath(edges, map, target);
                if (suffix.Length == 0) return null;
                foreach (var edge in suffix)
                {
                    if (edge.FromX is not int fx || edge.FromY is not int fy ||
                        edge.TargetX is not int tx || edge.TargetY is not int ty ||
                        Distance(x, y, fx, fy) is not int distance)
                        return null;
                    minutes += ConnectorRouteExecutionBudgetPolicy.RecoveryTravelGameMinutes(distance);
                    (x, y) = (tx, ty);
                }
            }
        }
        if (Distance(x, y, bedX, bedY) is not int toBed) return null;
        return minutes + ConnectorRouteExecutionBudgetPolicy.WalkMinutes(toBed);
    }

    private static int? Distance(int x, int y, int endX, int endY)
    {
        var distance = Math.Abs((long)x - endX) + Math.Abs((long)y - endY);
        return distance <= ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles ? (int)distance : null;
    }
}
