using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private static ResolvedRoutePlan? FindIngressDetourHop(
            SnapshotEnvelope snapshot, string current, EventCandidate[] connectors, NativeSaveIngressDetour detour) =>
            FindResolvedRoutePlans(snapshot, current, detour.Waypoint, connectors, edge =>
                    !string.Equals(ReadString(edge, "target_location"), detour.Origin, StringComparison.OrdinalIgnoreCase),
                    followupParameter: null)
                .FirstOrDefault(plan => plan.FirstActionCandidate is { Available: true, Kind: "route_connector_tile" });

        private static EventCandidate? BindIngressDetourHop(ResolvedRoutePlan? plan, NativeSaveIngressDetour detour)
        {
            var hop = plan?.FirstActionCandidate;
            if (hop is null)
                return null;

            hop.Parameters = hop.Parameters
                .Append(Parameter(NativeSaveIngressDetour.OriginParameter, detour.Origin))
                .Append(Parameter(NativeSaveIngressDetour.WaypointParameter, detour.Waypoint))
                .ToArray();
            return hop;
        }

        private static EventCandidate? FindAlternateHomeIngress(
            SnapshotEnvelope snapshot, string current, EventCandidate blockedHomeDoor, EventCandidate[] connectors)
        {
            if (blockedHomeDoor.Kind != "route_connector_tile" || !blockedHomeDoor.TileX.HasValue ||
                !blockedHomeDoor.TileY.HasValue || !blockedHomeDoor.BlockReasons.Any(RouteBlockedByCollision))
                return null;

            var graph = ReadStateFieldValue(snapshot, "locations", "route_graph");
            var grid = ReadStateFieldValue(snapshot, "locations", "collision_grid");
            if (!graph.HasValue || !TransparentRouteGraphResolver.TryCreate(graph.Value, out var resolver) ||
                grid is not { ValueKind: JsonValueKind.Object } ||
                !string.Equals(ReadString(grid.Value, "location_id"), current, StringComparison.OrdinalIgnoreCase))
                return null;

            var width = ReadInt(grid.Value, "width");
            var height = ReadInt(grid.Value, "height");
            if (width <= 0 || height <= 0)
                return null;

            var blocked = RouteGridPathfinder.ReadBlockedTiles(grid.Value);
            var unsupported = RouteGridPathfinder.ReadUnsupportedActionTiles(snapshot);
            var approaches = ResolveRouteRepairTargetTiles(blockedHomeDoor, width, height)
                .Where(tile => !unsupported.Contains(RouteGridPathfinder.Key(tile.X, tile.Y)))
                .Select(tile => RouteGridPathfinder.DistancesFrom(tile.X, tile.Y, width, height, blocked, unsupported))
                .ToArray();

            bool LandingReachesDoor(TransparentRouteEdge edge)
            {
                if (edge.TargetX is not int x || edge.TargetY is not int y ||
                    !RouteGridPathfinder.InBounds(x, y, width, height))
                    return false;
                var index = y * width + x;
                return approaches.Any(distances =>
                    distances[index] is >= 0 and <= ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles);
            }

            // The next map has not been observed yet. Pick only an entry
            // map whose resolved landings all reach the door on this grid.
            var chosen = resolver.GetIncomingEdges(current)
                .GroupBy(edge => edge.FromLocation, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.All(LandingReachesDoor))
                .Select(group => new NativeSaveIngressDetour(current, group.Key))
                .Select(detour => (Detour: detour, Plan: FindIngressDetourHop(snapshot, current, connectors, detour)))
                .Where(candidate => candidate.Plan is not null)
                .OrderBy(candidate => candidate.Plan!.Path.Length)
                .ThenBy(candidate => candidate.Plan!.FirstActionCandidate!.EstimatedTicks)
                .ThenBy(candidate => candidate.Detour.Waypoint, StringComparer.Ordinal)
                .FirstOrDefault();
            return chosen.Plan is null ? null : BindIngressDetourHop(chosen.Plan, chosen.Detour);
        }
    }
}
