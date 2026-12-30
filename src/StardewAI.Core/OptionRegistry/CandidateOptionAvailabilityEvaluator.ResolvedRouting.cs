using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private static bool ArrivalMatches(IEnumerable<SmallModelActionParameter> parameters, int? targetX, int? targetY)
        {
            var arrivalX = ReadParameterInt(parameters, "expected_arrival_tile_x");
            var arrivalY = ReadParameterInt(parameters, "expected_arrival_tile_y");
            return targetX.HasValue && targetY.HasValue
                ? arrivalX == targetX && arrivalY == targetY
                : !arrivalX.HasValue && !arrivalY.HasValue;
        }

        private static ResolvedRoutePlan? FindResolvedRoutePlan(
            SnapshotEnvelope snapshot,
            string startLocation,
            string targetLocation,
            EventCandidate[] routeCandidates) =>
            FindResolvedRoutePlans(snapshot, startLocation, targetLocation, routeCandidates).FirstOrDefault();

        private static IEnumerable<ResolvedRoutePlan> FindResolvedRoutePlans(
            SnapshotEnvelope snapshot, string startLocation, string targetLocation, EventCandidate[] routeCandidates,
            Func<JsonElement, bool>? includeEdge = null,
            string? followupParameter = ConnectorRouteExecutionBudgetPolicy.FollowupMinutes,
            int? serviceCloseExclusive = null, (int X, int Y)? requiredLanding = null)
        {
            var graph = ReadStateFieldValue(snapshot, "locations", "route_graph");
            if (!graph.HasValue ||
                string.IsNullOrWhiteSpace(startLocation) || string.IsNullOrWhiteSpace(targetLocation))
            {
                return Array.Empty<ResolvedRoutePlan>();
            }
            // The guild sign consumes the action before the door can warp.
            // Exclude it from this snapshot's plans, not the structural graph.
            bool CanTraverse(JsonElement edge) =>
                !(edge.TryGetProperty("gate", out var gate) && gate.ValueKind == JsonValueKind.Object &&
                  ReadBool(gate, "adventure_guild_notice") == true) &&
                (includeEdge is null || includeEdge(edge));
            if (!TransparentRouteGraphResolver.TryCreateFiltered(graph.Value, CanTraverse, out var resolver))
                return Array.Empty<ResolvedRoutePlan>();

            var plans = new List<ResolvedRoutePlan>();
            var transfers = RouteTransferIndex.For(snapshot);
            var paths = requiredLanding is { } landing
                ? resolver.PathsToLanding(startLocation, targetLocation, landing, transfers)
                : resolver.FindShortestPathsByFirstEdge(startLocation, targetLocation, transfers);
            foreach (var path in paths)
            {
                if (path.Length == 0)
                    continue;
                var firstEdge = path[0];

                var firstConnectorCandidate = routeCandidates.FirstOrDefault(candidate =>
                    candidate.TileX == firstEdge.FromX && candidate.TileY == firstEdge.FromY &&
                    string.Equals(ReadParameter(candidate.Parameters, "connector_kind"), firstEdge.Kind, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(ReadParameter(candidate.Parameters, "expected_target_location"), firstEdge.TargetLocation, StringComparison.OrdinalIgnoreCase) &&
                    ArrivalMatches(candidate.Parameters, firstEdge.TargetX, firstEdge.TargetY));
                // Different destinations can reuse the very same connector instance.
                // Never attach a destination's remaining cost to the shared source.
                if (followupParameter is not null && firstConnectorCandidate is not null)
                {
                    var parameters = firstConnectorCandidate.Parameters.ToList();
                    var minutes = ProjectedRouteFollowupMinutes(path, firstConnectorCandidate, parameters, serviceCloseExclusive,
                        followupParameter == ConnectorRouteExecutionBudgetPolicy.SocialFollowupMinutes ? transfers : null);
                    if (minutes > 0)
                        parameters.Add(Parameter(followupParameter, minutes.ToString()));
                    if (minutes > 0 && path.All(e => e.TargetX.HasValue && e.TargetY.HasValue &&
                        e.UsesProjectedWalk) &&
                        path[^1].TargetX is int endX && path[^1].TargetY is int endY)
                    {
                        parameters.Add(Parameter("route.projected_end_map", path[^1].TargetLocation));
                        parameters.Add(Parameter("route.projected_end_x", endX.ToString()));
                        parameters.Add(Parameter("route.projected_end_y", endY.ToString()));
                    }
                    if (minutes > 0 && firstConnectorCandidate.ClosesAt is int close)
                        parameters.Add(Parameter(ConnectorRouteExecutionBudgetPolicy.FirstClosesAt, close.ToString()));
                    if (parameters.Count != firstConnectorCandidate.Parameters.Length)
                        firstConnectorCandidate = CloneCandidate(firstConnectorCandidate, parameters: parameters.ToArray());
                }
                plans.Add(new ResolvedRoutePlan(
                    path,
                    firstConnectorCandidate,
                    FirstRouteActionCandidate(routeCandidates, firstConnectorCandidate)));
            }

            return plans
                .OrderByDescending(plan => plan.FirstActionCandidate is not null)
                .ThenBy(plan => plan.Path.Length)
                .ThenByDescending(plan => plan.FirstActionCandidate?.Available == true)
                .ThenByDescending(plan => plan.FirstActionCandidate?.AllowedToday == true)
                .ThenByDescending(plan => plan.FirstActionCandidate is not null)
                .ThenBy(plan => plan.Path[0].TargetLocation, StringComparer.OrdinalIgnoreCase)
                .ThenBy(plan => plan.Path[0].Kind, StringComparer.Ordinal)
                .ThenBy(plan => plan.Path[0].FromY)
                .ThenBy(plan => plan.Path[0].FromX);
        }

        private static int ProjectedRouteFollowupMinutes(TransparentRouteEdge[] path,
            EventCandidate first, List<SmallModelActionParameter> parameters, int? serviceCloseExclusive,
            RouteTransferIndex? socialTransfers)
        {
            var minutes = 0;
            var earliestFirst = 0;
            var gates = new ProjectedGateWindow();
            // Current-map gates already include native exceptions. Prefer that
            // binding to nominal graph hours, even when an override clears both.
            if (first.AvailabilityClass == "windowed_route_connector")
                gates.IncludeHours(first.EffectiveOpenTime, first.ClosesAt, 0);
            else
                gates.Include(path[0], 0);
            var knownPrefix = true;
            for (var index = 1; index < path.Length; index++)
            {
                var arrival = path[index - 1];
                var next = path[index];
                if (!arrival.UsesProjectedWalk || !next.UsesProjectedWalk ||
                    arrival.TargetX is not int arrivalX || arrival.TargetY is not int arrivalY ||
                    next.FromX is not int nextX || next.FromY is not int nextY)
                {
                    knownPrefix = false;
                    gates.Include(next, null);
                    continue;
                }

                // This is only the budget on the projected itinerary. A real
                // arrival still requires a fresh route and native collision check.
                var distance = Math.Abs((long)arrivalX - nextX) + Math.Abs((long)arrivalY - nextY);
                var approachTiles = (int)Math.Min(ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles,
                    Math.Max(0, distance - 1));
                minutes += GameClockBudgetPolicy.TicksToGameMinutes(
                    ConnectorRouteExecutionBudgetPolicy.EstimatedTicks(approachTiles));
                gates.Include(next, knownPrefix ? minutes : null);
                if (knownPrefix && socialTransfers?.FestivalReopening(next) is int open &&
                    open is >= 600 and <= GameClockBudgetPolicy.DayEndTime && open % 100 < 60)
                    earliestFirst = Math.Max(earliestFirst, GameClockBudgetPolicy.ClockMinutesBetween(0, open) - minutes);
            }
            // A later warp can require waiting on an intermediate map. It
            // constrains contact time, not permission to take the first leg.
            if (knownPrefix && earliestFirst > 0)
                parameters.Add(Parameter(ConnectorRouteExecutionBudgetPolicy.SocialArrivalFloor, (earliestFirst + minutes).ToString()));
            // Reaching the destination at closing is already too late, even
            // when every connector is unrestricted. Opening waits remain separate.
            if (knownPrefix && serviceCloseExclusive is int close)
                gates.IncludeHours(null, close, minutes);
            gates.AppendTo(parameters);
            return minutes;
        }

        private static EventCandidate? FirstRouteActionCandidate(
            IEnumerable<EventCandidate> routeCandidates,
            EventCandidate? firstConnectorCandidate)
        {
            if (firstConnectorCandidate is null ||
                firstConnectorCandidate.Available ||
                firstConnectorCandidate.AllowedToday == true)
            {
                return firstConnectorCandidate;
            }

            return routeCandidates
                .Where(candidate =>
                    candidate.Available &&
                    string.Equals(candidate.Kind, "clear_obstacle_tile", StringComparison.Ordinal) &&
                    string.Equals(
                        ReadParameter(candidate.Parameters, "route_repair.candidate_id"),
                        firstConnectorCandidate.CandidateId,
                        StringComparison.Ordinal))
                .OrderBy(candidate => candidate.EstimatedTicks)
                .ThenBy(candidate => candidate.EnergyCost)
                .ThenBy(candidate => candidate.TileY)
                .ThenBy(candidate => candidate.TileX)
                .FirstOrDefault() ?? firstConnectorCandidate;
        }

        private static ResolvedRoutePlan?
            FindCommittedRelocationRoutePlan(
                SnapshotEnvelope snapshot,
                string startLocation,
                string targetLocation,
                EventCandidate[] routeCandidates,
                MachineRelocationIntent intent)
        {
            var segments = intent.RouteSegments ?? [];
            var startIndexes = segments
                .Select((segment, index) => (segment, index))
                .Where(entry => string.Equals(
                    entry.segment.FromLocationId,
                    startLocation,
                    StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.index)
                .ToArray();
            if (startIndexes.Length != 1)
            {
                return null;
            }

            var suffix = segments[startIndexes[0]..];
            if (suffix.Length == 0 ||
                !string.Equals(
                    suffix[^1].TargetLocationId,
                    targetLocation,
                    StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var graph = ReadStateFieldValue(
                snapshot,
                "locations",
                "route_graph");
            if (!graph.HasValue ||
                graph.Value.ValueKind != JsonValueKind.Object ||
                !graph.Value.TryGetProperty(
                    "edges",
                    out var graphEdges) ||
                graphEdges.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var path = new List<TransparentRouteEdge>();
            for (var index = 0; index < suffix.Length; index++)
            {
                var segment = suffix[index];
                if ((index > 0 &&
                     !string.Equals(
                         suffix[index - 1].TargetLocationId,
                         segment.FromLocationId,
                         StringComparison.OrdinalIgnoreCase)) ||
                    !graphEdges.EnumerateArray().Any(edge =>
                        edge.ValueKind == JsonValueKind.Object &&
                        ReadBool(edge, "resolved") == true &&
                        string.Equals(
                            ReadString(edge, "kind"),
                            segment.Kind,
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(
                            ReadString(edge, "from_location"),
                            segment.FromLocationId,
                            StringComparison.OrdinalIgnoreCase) &&
                        ReadNullableInt(edge, "from_x") ==
                            segment.FromTileX &&
                        ReadNullableInt(edge, "from_y") ==
                            segment.FromTileY &&
                        string.Equals(
                            ReadString(edge, "target_location"),
                            segment.TargetLocationId,
                            StringComparison.OrdinalIgnoreCase) &&
                        ReadNullableInt(edge, "target_x") ==
                            segment.ArrivalTileX &&
                        ReadNullableInt(edge, "target_y") ==
                            segment.ArrivalTileY))
                {
                    return null;
                }

                path.Add(new TransparentRouteEdge(
                    segment.Kind,
                    segment.FromLocationId,
                    segment.TargetLocationId,
                    segment.FromTileX,
                    segment.FromTileY,
                    segment.ArrivalTileX,
                    segment.ArrivalTileY));
            }

            var first = path[0];
            var firstConnectorCandidate =
                routeCandidates.FirstOrDefault(candidate =>
                    candidate.TileX == first.FromX &&
                    candidate.TileY == first.FromY &&
                    string.Equals(
                        ReadParameter(
                            candidate.Parameters,
                            "connector_kind"),
                        first.Kind,
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(
                        ReadParameter(
                            candidate.Parameters,
                            "expected_target_location"),
                        first.TargetLocation,
                        StringComparison.OrdinalIgnoreCase) &&
                    ArrivalMatches(
                        candidate.Parameters,
                        first.TargetX,
                        first.TargetY));
            return new ResolvedRoutePlan(
                path.ToArray(),
                firstConnectorCandidate,
                FirstRouteActionCandidate(routeCandidates, firstConnectorCandidate));
        }

        private sealed class ResolvedRoutePlan
        {
            public ResolvedRoutePlan(
                TransparentRouteEdge[] path,
                EventCandidate? firstConnectorCandidate,
                EventCandidate? firstActionCandidate)
            {
                Path = path;
                FirstConnectorCandidate = firstConnectorCandidate;
                FirstActionCandidate = firstActionCandidate;
            }

            public TransparentRouteEdge[] Path { get; }
            public EventCandidate? FirstConnectorCandidate { get; }
            public EventCandidate? FirstActionCandidate { get; }
        }

    }
}
