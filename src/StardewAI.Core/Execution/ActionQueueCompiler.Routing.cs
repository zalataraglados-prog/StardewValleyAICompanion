using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Plans;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution
{
    public sealed partial class ActionQueueCompiler
    {
        private static SmallModelPlanStep[] RemoveSatisfiedMovePrefix(
            SmallModelPlanStep[] steps,
            SnapshotEnvelope snapshot)
        {
            if (steps.Length < 2 || ActiveMenuOpen(snapshot))
            {
                return steps;
            }

            var currentLocation = ReadStateFieldString(
                snapshot,
                "player",
                "location_id");
            var currentX = ReadStateFieldIntOptional(
                snapshot,
                "player",
                "tile_x");
            var currentY = ReadStateFieldIntOptional(
                snapshot,
                "player",
                "tile_y");
            if (string.IsNullOrWhiteSpace(currentLocation) ||
                !currentX.HasValue ||
                !currentY.HasValue)
            {
                return steps;
            }

            var first = steps[0];
            if (!string.Equals(
                    first.Kind,
                    "move_to_tile",
                    StringComparison.Ordinal) ||
                !first.TargetTileX.HasValue ||
                !first.TargetTileY.HasValue ||
                (!string.IsNullOrWhiteSpace(first.TargetLocation) &&
                 !string.Equals(
                     first.TargetLocation,
                     currentLocation,
                     StringComparison.OrdinalIgnoreCase)) ||
                first.TargetTileX.Value != currentX.Value ||
                first.TargetTileY.Value != currentY.Value)
            {
                return steps;
            }

            return steps.Skip(1).ToArray();
        }

        private static SmallModelPlanStep[] ExpandCrossLocationMovePrefix(
            SmallModelPlanEnvelope plan,
            SnapshotEnvelope snapshot)
        {
            var steps = plan.Steps;
            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            if (string.IsNullOrWhiteSpace(currentLocation))
            {
                return steps;
            }

            var expanded = new List<SmallModelPlanStep>();
            foreach (var step in steps)
            {
                if (!string.Equals(step.Kind, "move_to_tile", StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(step.TargetLocation) ||
                    string.Equals(step.TargetLocation, currentLocation, StringComparison.OrdinalIgnoreCase))
                {
                    expanded.Add(step);
                    continue;
                }

                var connector = BuildCrossLocationConnectorStep(
                    snapshot,
                    currentLocation,
                    step.TargetLocation,
                    step);
                if (connector is { Kind: "traverse_connector" } && IsManagedHomeRecovery(plan, snapshot))
                    connector.Parameters = connector.Parameters.Append(Parameter(
                        "recovery_step_kind", ConnectorRouteExecutionBudgetPolicy.RecoveryRouteStepKind)).ToArray();
                if (connector is not null)
                {
                    expanded.Add(connector);
                    return expanded.ToArray();
                }

                expanded.Add(step);
                return expanded.ToArray();
            }

            return expanded.ToArray();
        }

        // The first hop often reaches a different map (e.g. Forest -> Farm).
        // Bind recovery to the sole move's final home, never a name prefix or a gate wait.
        private static bool IsManagedHomeRecovery(SmallModelPlanEnvelope plan, SnapshotEnvelope snapshot) =>
            plan.SourceModel == "authoritative_crop_native_route.v1" && plan.PlanType == "mechanical_plan" &&
            plan.GoalId == "daily.closed_loop" && plan.StateHash == snapshot.StateHash &&
            plan.Steps is [{ Kind: "move_to_tile", Parameters: [{ Name: "recovery_step_kind",
                Value: ConnectorRouteExecutionBudgetPolicy.RecoveryRouteStepKind }] } move] &&
            snapshot.InGameTime?.Value is int time && GameClockBudgetPolicy.RecoveryWindowStarted(time) &&
            ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "home_context")) &&
            ReadStateFieldValue(snapshot, "current_location", "home_context") is { ValueKind: JsonValueKind.Object } home &&
            ReadBool(home, "home_available") && !ReadBool(home, "current_location_is_home") &&
            ReadString(home, "home_location_id") == move.TargetLocation;

        private static SmallModelPlanStep? BuildCrossLocationConnectorStep(
            SnapshotEnvelope snapshot,
            string currentLocation,
            string targetLocation,
            SmallModelPlanStep sourceStep)
        {
            var route = BuildReachableRoutePlan(
                snapshot,
                currentLocation,
                targetLocation);
            if (route.Step is null)
            {
                return BuildCrossLocationGateWaitStep(
                    snapshot,
                    currentLocation,
                    targetLocation,
                    sourceStep,
                    route.BlockReasons);
            }

            var edge = route.Step.Edge;
            var pathTiles = route.Step.PathTiles;
            var parameters = new List<SmallModelActionParameter>
            {
                Parameter("connector_kind", edge.Kind),
                Parameter("expected_target_location", edge.TargetLocation),
                Parameter("max_movement_tiles", Math.Max(1, pathTiles).ToString(CultureInfo.InvariantCulture)),
                Parameter("cross_location_move_target", targetLocation),
                Parameter("fresh_snapshot_replan_required", "true")
            };
            if (edge.TargetX.HasValue && edge.TargetY.HasValue)
            {
                parameters.Add(Parameter("expected_arrival_tile_x", edge.TargetX.Value.ToString(CultureInfo.InvariantCulture)));
                parameters.Add(Parameter("expected_arrival_tile_y", edge.TargetY.Value.ToString(CultureInfo.InvariantCulture)));
            }

            return new SmallModelPlanStep
            {
                StepId = (string.IsNullOrWhiteSpace(sourceStep.StepId)
                    ? "cross_location_move"
                    : sourceStep.StepId) + ".connector",
                Kind = "traverse_connector",
                TargetLocation = currentLocation,
                TargetTileX = edge.FromX,
                TargetTileY = edge.FromY,
                EstimatedMinutes = GameClockBudgetPolicy.MovementTilesToGameMinutes(pathTiles + 1),
                Preconditions = sourceStep.Preconditions
                    .Where(value => value.StartsWith("candidate_id:", StringComparison.Ordinal))
                    .Append("transparent_route_connector_still_matches_snapshot=true")
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                ExpectedEffects = new[]
                {
                    "player.location_id=" + edge.TargetLocation,
                    "fresh_snapshot_replan_required=true"
                },
                SafetyConstraints = new[]
                {
                    "connector_target_from_transparent_current_map_index",
                    "no_direct_coordinate_teleport",
                    "one_connector_per_replan"
                },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = parameters.ToArray()
            };
        }

        public static SmallModelPlanStep? BuildNativeFestivalExitWait(SnapshotEnvelope snapshot)
        {
            var storyEvent = ReadStateFieldValue(snapshot, "player", "story_event");
            if (ActiveMenuOpen(snapshot) || storyEvent is { ValueKind: JsonValueKind.Object } &&
                ReadBool(storyEvent.Value, "active"))
            {
                return null;
            }

            var route = BuildRecoveryRoutePlan(snapshot);
            if (route.Step is not null)
            {
                return null;
            }

            var home = ReadStateFieldValue(snapshot, "current_location", "home_context");
            return home is { ValueKind: JsonValueKind.Object }
                ? BuildCrossLocationGateWaitStep(
                    snapshot,
                    ReadStateFieldString(snapshot, "player", "location_id"),
                    ReadString(home.Value, "home_location_id"),
                    new SmallModelPlanStep
                    {
                        StepId = "recovery.native_festival_exit",
                        Preconditions = new[] { "candidate_id:recovery:wait_for_native_festival_exit" }
                    },
                    route.BlockReasons)
                : null;
        }

        private static SmallModelPlanStep? BuildCrossLocationGateWaitStep(
            SnapshotEnvelope snapshot,
            string currentLocation,
            string targetLocation,
            SmallModelPlanStep sourceStep,
            IReadOnlyCollection<string> blockReasons)
        {
            const string festivalBlock =
                "recovery_current_connector_active_festival_transit_closed";
            if (!blockReasons.Contains(festivalBlock, StringComparer.Ordinal))
            {
                return null;
            }

            var currentTime = ReadStateFieldIntOptional(snapshot, "time", "time");
            var graph = ReadStateFieldValue(snapshot, "locations", "route_graph");
            if (!currentTime.HasValue ||
                !graph.HasValue ||
                graph.Value.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var graphEdges = ReadResolvedRouteGraphEdges(graph.Value)
                .Where(edge => IsRecoveryConnectorKind(edge.Kind))
                .ToArray();
            var candidates = new List<(RouteGraphEdge Edge, int Remaining, int OpensAt)>();
            foreach (var edge in graphEdges.Where(edge =>
                         edge.Kind == "warp" &&
                         string.Equals(
                             edge.FromLocation,
                             currentLocation,
                             StringComparison.OrdinalIgnoreCase) &&
                         edge.FromX.HasValue &&
                         edge.FromY.HasValue))
            {
                var remainingPath = string.Equals(
                        edge.TargetLocation,
                        targetLocation,
                        StringComparison.OrdinalIgnoreCase)
                    ? Array.Empty<RouteGraphEdge>()
                    : FindResolvedRouteGraphPath(
                        graphEdges,
                        edge.TargetLocation,
                        targetLocation);
                if (!string.Equals(
                        edge.TargetLocation,
                        targetLocation,
                        StringComparison.OrdinalIgnoreCase) &&
                    remainingPath.Length == 0)
                {
                    continue;
                }

                if (!FindMatchingCurrentRouteConnector(snapshot, edge).HasValue)
                {
                    continue;
                }

                var gate = FindMatchingCurrentRouteGate(snapshot, edge);
                var opensAt = gate.HasValue
                    ? ReadNullableInt(gate.Value, "effective_open_time") ??
                      ReadNullableInt(gate.Value, "open_time")
                    : null;
                var closesAt = gate.HasValue
                    ? ReadNullableInt(gate.Value, "effective_close_time") ??
                      ReadNullableInt(gate.Value, "close_time")
                    : null;
                if (!gate.HasValue ||
                    !string.Equals(
                        ReadString(gate.Value, "kind"),
                        "ordinary_warp_active_festival",
                        StringComparison.OrdinalIgnoreCase) ||
                    ReadBool(gate.Value, "allowed_now") ||
                    !ReadBool(gate.Value, "allowed_on_capture_date") ||
                    !opensAt.HasValue ||
                    !closesAt.HasValue ||
                    currentTime.Value >= opensAt.Value ||
                    opensAt.Value >= closesAt.Value)
                {
                    continue;
                }

                candidates.Add((edge, remainingPath.Length + 1, opensAt.Value));
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            var selected = candidates
                .OrderBy(candidate => candidate.Remaining)
                .ThenBy(candidate => candidate.OpensAt)
                .ThenBy(candidate => candidate.Edge.FromY)
                .ThenBy(candidate => candidate.Edge.FromX)
                .First();

            var remainingMinutes = GameClockBudgetPolicy.ClockMinutesBetween(
                currentTime.Value,
                selected.OpensAt);
            if (remainingMinutes <= 0)
            {
                return null;
            }

            var waitTicks = Math.Clamp(remainingMinutes * 60, 1, 600);
            return new SmallModelPlanStep
            {
                StepId = (string.IsNullOrWhiteSpace(sourceStep.StepId)
                    ? "cross_location_move"
                    : sourceStep.StepId) + ".festival_wait",
                Kind = "wait_ticks",
                WaitTicks = waitTicks,
                EstimatedMinutes = GameClockBudgetPolicy.TicksToGameMinutes(waitTicks),
                Preconditions = sourceStep.Preconditions
                    .Where(value => value.StartsWith(
                        "candidate_id:",
                        StringComparison.Ordinal))
                    .Append("ordinary_warp_active_festival.allowed_now=false")
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                ExpectedEffects = new[]
                {
                    "game_clock_progressed_toward=" +
                        selected.OpensAt.ToString(CultureInfo.InvariantCulture),
                    "fresh_snapshot_replan_required=true"
                },
                SafetyConstraints = new[]
                {
                    "bounded_native_wait",
                    "no_closed_festival_warp_attempt",
                    "cross_location_target_preserved"
                },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = new[]
                {
                    Parameter("route_wait_reason", festivalBlock),
                    Parameter(
                        "route_wait_until_time",
                        selected.OpensAt.ToString(CultureInfo.InvariantCulture)),
                    Parameter("route_wait_max_slices", "3"),
                    Parameter("cross_location_move_target", targetLocation),
                    Parameter("deferred_connector_kind", selected.Edge.Kind),
                    Parameter(
                        "deferred_connector_target_location",
                        selected.Edge.TargetLocation),
                    Parameter("fresh_snapshot_replan_required", "true")
                }
            };
        }

        private static string[] ValidateConnectorPlan(SmallModelAction action, SnapshotEnvelope snapshot,
            (int X, int Y)? origin, out int? pathTiles, out int? busFare)
        {
            pathTiles = null;
            busFare = null;
            if (action.OptionId != "executor.traverse_connector")
            {
                return Array.Empty<string>();
            }

            var errors = new List<string>();
            if (ReadParameter(action, "continuation.option_id") == "mining.reach_depth")
                errors.AddRange(MiningReachDepthCandidateBuilder.IngressLimits(snapshot,
                    name => ReadIntParameter(action, "continuation." + name)));
            if (!ReadIntParameter(action, "target_tile_x").HasValue || !ReadIntParameter(action, "target_tile_y").HasValue)
            {
                errors.Add("connector_target_tile_required");
            }

            if (string.IsNullOrWhiteSpace(ReadParameter(action, "expected_target_location")))
            {
                errors.Add("connector_expected_target_location_required");
            }

            var hasArrivalX = ReadIntParameter(action, "expected_arrival_tile_x").HasValue;
            var hasArrivalY = ReadIntParameter(action, "expected_arrival_tile_y").HasValue;
            if (hasArrivalX != hasArrivalY)
            {
                errors.Add("connector_expected_arrival_tile_pair_required");
            }

            var kind = (ReadParameter(action, "connector_kind") ?? string.Empty).ToLowerInvariant();
            if (!IsRecoveryConnectorKind(kind))
            {
                errors.Add("connector_kind_unsupported");
            }

            if (errors.Count > 0)
            {
                return errors.Distinct(StringComparer.Ordinal).ToArray();
            }

            var edge = new RouteGraphEdge(
                kind,
                ReadStateFieldString(snapshot, "player", "location_id"),
                ReadParameter(action, "expected_target_location") ?? string.Empty,
                ReadIntParameter(action, "target_tile_x"),
                ReadIntParameter(action, "target_tile_y"),
                ReadIntParameter(action, "expected_arrival_tile_x"),
                ReadIntParameter(action, "expected_arrival_tile_y"));
            var connector = FindMatchingCurrentRouteConnector(snapshot, edge);
            if (!connector.HasValue)
            {
                errors.Add("connector_not_transparently_confirmed");
                return errors.ToArray();
            }

            if (kind == "native_bus_transport")
            {
                // Older connector snapshots omitted the price. Only the matched bridge
                // row can supply a quote, never a downstream shop's price parameter.
                if (connector.Value.TryGetProperty("ticket_price", out var price))
                {
                    if (price.ValueKind != JsonValueKind.Number || !price.TryGetInt32(out var amount) || amount < 0)
                        errors.Add("native_bus_ticket_price_invalid");
                    else
                        busFare = amount;
                }
                if (ReadParameter(action, "native_bus_ticket_price") is not null &&
                    (!busFare.HasValue || ReadIntParameter(action, "native_bus_ticket_price") != busFare))
                    errors.Add("native_bus_ticket_price_drifted");
            }

            var gateBlock = RecoveryConnectorGateBlock(snapshot, edge);
            if (!string.IsNullOrWhiteSpace(gateBlock))
            {
                errors.Add(gateBlock.Replace("recovery_current_connector_", "connector_", StringComparison.Ordinal));
            }

            pathTiles = RecoveryConnectorPathTiles(snapshot, edge, connector.Value, origin);
            if (!pathTiles.HasValue)
            {
                errors.Add("connector_start_segment_unreachable");
            }

            return errors.ToArray();
        }

        private static string[] ValidateRouteActionBranches(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "exploration.visit_location")
            {
                return Array.Empty<string>();
            }

            var coverage = ReadStateFieldValue(snapshot, "locations", "route_action_branch_coverage");
            if (!coverage.HasValue || coverage.Value.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }

            if (!coverage.Value.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }

            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                return Array.Empty<string>();
            }

            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind == JsonValueKind.Object &&
                    ReadInt(row, "tile_x") == targetX.Value &&
                    ReadInt(row, "tile_y") == targetY.Value &&
                    row.TryGetProperty("route_training_blocked", out var blocked) &&
                    blocked.ValueKind == JsonValueKind.True)
                {
                    return new[] { "unsupported_route_action_branch_at_target" };
                }
            }

            return Array.Empty<string>();
        }

        private static string[] ValidateRoutePathPreview(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "exploration.visit_location")
            {
                return Array.Empty<string>();
            }

            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            var startX = ReadIntParameter(action, "start_tile_x") ?? ReadStateFieldIntOptional(snapshot, "player", "tile_x");
            var startY = ReadIntParameter(action, "start_tile_y") ?? ReadStateFieldIntOptional(snapshot, "player", "tile_y");
            if (!targetX.HasValue || !targetY.HasValue || !startX.HasValue || !startY.HasValue)
            {
                return Array.Empty<string>();
            }

            var grid = ReadStateFieldValue(snapshot, "locations", "collision_grid");
            if (!grid.HasValue || grid.Value.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }

            var width = ReadInt(grid.Value, "width");
            var height = ReadInt(grid.Value, "height");
            if (width <= 0 || height <= 0)
            {
                return Array.Empty<string>();
            }

            var blockedTiles = ReadBlockedCollisionTiles(grid.Value);
            var unsupportedTiles = ReadUnsupportedRouteActionTiles(snapshot);

            var pathTarget = ResolveBoundaryWarpStandTile(snapshot, targetX.Value, targetY.Value, width, height);
            if (!TileInBounds(startX.Value, startY.Value, width, height) || pathTarget is null)
            {
                return new[] { "route_path_target_out_of_collision_grid" };
            }

            if (blockedTiles.Contains(TileKey(pathTarget.X, pathTarget.Y)))
            {
                return new[] { "route_path_target_blocked_by_collision_grid" };
            }

            if (PathExists(startX.Value, startY.Value, pathTarget.X, pathTarget.Y, width, height, blockedTiles, unsupportedTiles))
            {
                return Array.Empty<string>();
            }

            if (PathExists(startX.Value, startY.Value, pathTarget.X, pathTarget.Y, width, height, blockedTiles, new HashSet<string>(StringComparer.Ordinal)))
            {
                return new[] { "unsupported_route_action_branch_on_path" };
            }

            return new[] { "route_path_blocked_by_collision_grid" };
        }

        private static string[] ValidateRouteGraphPreview(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "exploration.visit_location")
            {
                return Array.Empty<string>();
            }

            var targetLocation = ReadParameter(action, "target_location");
            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            if (string.IsNullOrWhiteSpace(targetLocation) || string.IsNullOrWhiteSpace(currentLocation) || string.Equals(targetLocation, currentLocation, StringComparison.OrdinalIgnoreCase))
            {
                return Array.Empty<string>();
            }

            var graph = ReadStateFieldValue(snapshot, "locations", "route_graph");
            if (!graph.HasValue || graph.Value.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }

            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (targetX.HasValue && targetY.HasValue)
            {
                var selectedEdge = ReadResolvedRouteGraphEdges(graph.Value)
                    .FirstOrDefault(edge =>
                        string.Equals(
                            edge.FromLocation,
                            currentLocation,
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(
                            edge.TargetLocation,
                            targetLocation,
                            StringComparison.OrdinalIgnoreCase) &&
                        edge.FromX == targetX &&
                        edge.FromY == targetY);
                if (selectedEdge is not null)
                {
                    return ValidateRouteGraphStartSegment(
                        action,
                        snapshot,
                        selectedEdge);
                }
            }

            var path = FindResolvedRouteGraphPath(graph.Value, currentLocation, targetLocation);
            if (path.Length == 0)
            {
                return new[] { "route_graph_no_resolved_path" };
            }

            return ValidateRouteGraphStartSegment(action, snapshot, path[0]);
        }

        private static string[] ValidateRouteGraphStartSegment(SmallModelAction action, SnapshotEnvelope snapshot, RouteGraphEdge firstEdge)
        {
            if (!firstEdge.FromX.HasValue || !firstEdge.FromY.HasValue)
            {
                return Array.Empty<string>();
            }

            var startX = ReadIntParameter(action, "start_tile_x") ?? ReadStateFieldIntOptional(snapshot, "player", "tile_x");
            var startY = ReadIntParameter(action, "start_tile_y") ?? ReadStateFieldIntOptional(snapshot, "player", "tile_y");
            var grid = ReadStateFieldValue(snapshot, "locations", "collision_grid");
            if (!startX.HasValue || !startY.HasValue || !grid.HasValue || grid.Value.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }

            var width = ReadInt(grid.Value, "width");
            var height = ReadInt(grid.Value, "height");
            if (width <= 0 || height <= 0)
            {
                return Array.Empty<string>();
            }

            var startConnectorTile = ResolveBoundaryWarpStandTile(
                snapshot,
                firstEdge.FromX.Value,
                firstEdge.FromY.Value,
                width,
                height,
                firstEdge.Kind);
            if (startConnectorTile is null)
            {
                return new[] { "route_graph_start_connector_out_of_collision_grid" };
            }

            var blockedTiles = ReadBlockedCollisionTiles(grid.Value);
            if (blockedTiles.Contains(TileKey(startConnectorTile.X, startConnectorTile.Y)))
            {
                return new[] { "route_graph_start_connector_blocked_by_collision_grid" };
            }

            var unsupportedTiles = ReadUnsupportedRouteActionTiles(snapshot);
            if (PathExists(startX.Value, startY.Value, startConnectorTile.X, startConnectorTile.Y, width, height, blockedTiles, unsupportedTiles))
            {
                return Array.Empty<string>();
            }

            if (PathExists(startX.Value, startY.Value, startConnectorTile.X, startConnectorTile.Y, width, height, blockedTiles, new HashSet<string>(StringComparer.Ordinal)))
            {
                return new[] { "unsupported_route_action_branch_on_start_segment" };
            }

            return new[] { "route_graph_start_segment_blocked_by_collision_grid" };
        }

        private static SleepStandTile? ResolveBoundaryWarpStandTile(
            SnapshotEnvelope snapshot,
            int targetX,
            int targetY,
            int width,
            int height,
            string? knownKind = null)
        {
            if (TileInBounds(targetX, targetY, width, height))
            {
                return new SleepStandTile(targetX, targetY);
            }

            var kind = knownKind;
            if (string.IsNullOrWhiteSpace(kind))
            {
                var connectors = ReadStateFieldValue(snapshot, "locations", "route_connectors");
                if (connectors.HasValue &&
                    connectors.Value.ValueKind == JsonValueKind.Object &&
                    connectors.Value.TryGetProperty("connectors", out var rows) &&
                    rows.ValueKind == JsonValueKind.Array)
                {
                    kind = rows.EnumerateArray()
                        .Where(row => row.ValueKind == JsonValueKind.Object &&
                            ReadNullableInt(row, "tile_x") == targetX &&
                            ReadNullableInt(row, "tile_y") == targetY)
                        .Select(row => ReadString(row, "kind"))
                        .FirstOrDefault();
                }
            }

            if (!string.Equals(kind, "warp", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (targetX < 0 && targetY >= 0 && targetY < height)
            {
                return new SleepStandTile(0, targetY);
            }
            if (targetX >= width && targetY >= 0 && targetY < height)
            {
                return new SleepStandTile(width - 1, targetY);
            }
            if (targetY < 0 && targetX >= 0 && targetX < width)
            {
                return new SleepStandTile(targetX, 0);
            }
            if (targetY >= height && targetX >= 0 && targetX < width)
            {
                return new SleepStandTile(targetX, height - 1);
            }

            return null;
        }

        private sealed class RouteGraphEdge
        {
            public RouteGraphEdge(string kind, string fromLocation, string targetLocation, int? fromX, int? fromY, int? targetX, int? targetY)
            {
                Kind = kind;
                FromLocation = fromLocation;
                TargetLocation = targetLocation;
                FromX = fromX;
                FromY = fromY;
                TargetX = targetX;
                TargetY = targetY;
            }

            public string Kind { get; }
            public string FromLocation { get; }
            public string TargetLocation { get; }
            public int? FromX { get; }
            public int? FromY { get; }
            public int? TargetX { get; }
            public int? TargetY { get; }
        }

        private sealed class SleepStandTile
        {
            public SleepStandTile(int x, int y)
            {
                X = x;
                Y = y;
            }

            public int X { get; }
            public int Y { get; }
        }

        private sealed class SleepMacroTarget
        {
            public string HomeLocation { get; set; } = "FarmHouse";
            public int BedX { get; set; }
            public int BedY { get; set; }
            public int StandX { get; set; }
            public int StandY { get; set; }
            public int FaceDirection { get; set; }
            public int EstimatedTicks { get; set; }
        }

        private sealed class RecoveryRouteStep
        {
            public RouteGraphEdge Edge { get; set; } = null!;
            public int PathTiles { get; set; }
            public int EstimatedTicks { get; set; }
            public int RemainingConnectorCount { get; set; }
        }

        private sealed class RecoveryRoutePlanResult
        {
            public RecoveryRouteStep? Step { get; set; }
            public string[] BlockReasons { get; set; } = Array.Empty<string>();
        }

        private static RecoveryRoutePlanResult BuildRecoveryRoutePlan(SnapshotEnvelope snapshot)
        {
            var homeContext = ReadStateFieldValue(snapshot, "current_location", "home_context");
            if (!homeContext.HasValue || homeContext.Value.ValueKind != JsonValueKind.Object)
            {
                return BlockedRecoveryRoute("recovery_home_context_unavailable");
            }

            var homeLocation = ReadString(homeContext.Value, "home_location_id");
            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            if (!ReadBool(homeContext.Value, "home_available") ||
                string.IsNullOrWhiteSpace(homeLocation) ||
                string.IsNullOrWhiteSpace(currentLocation))
            {
                return BlockedRecoveryRoute("recovery_home_route_target_unavailable");
            }

            if (ReadBool(homeContext.Value, "current_location_is_home") ||
                string.Equals(currentLocation, homeLocation, StringComparison.OrdinalIgnoreCase))
            {
                return BlockedRecoveryRoute("sleep_target_unavailable");
            }

            return BuildReachableRoutePlan(
                snapshot,
                currentLocation,
                homeLocation);
        }

        private static RecoveryRoutePlanResult BuildReachableRoutePlan(
            SnapshotEnvelope snapshot,
            string currentLocation,
            string targetLocation,
            (int X, int Y)? origin = null,
            (int X, int Y)? clearForQuote = null)
        {

            var graph = ReadStateFieldValue(snapshot, "locations", "route_graph");
            if (!graph.HasValue || graph.Value.ValueKind != JsonValueKind.Object)
            {
                return BlockedRecoveryRoute("recovery_route_graph_unavailable");
            }

            var graphEdges = ReadResolvedRouteGraphEdges(graph.Value)
                .Where(edge => IsRecoveryConnectorKind(edge.Kind))
                .ToArray();
            var outgoing = graphEdges
                .Where(edge =>
                    string.Equals(edge.FromLocation, currentLocation, StringComparison.OrdinalIgnoreCase) &&
                    edge.FromX.HasValue &&
                    edge.FromY.HasValue)
                .ToArray();
            if (outgoing.Length == 0)
            {
                return BlockedRecoveryRoute("recovery_route_graph_no_executable_outgoing_connector");
            }

            var candidates = new List<RecoveryRouteStep>();
            var observedBlocks = new List<string>();
            foreach (var edge in outgoing)
            {
                var remainingPath = string.Equals(edge.TargetLocation, targetLocation, StringComparison.OrdinalIgnoreCase)
                    ? Array.Empty<RouteGraphEdge>()
                    : FindResolvedRouteGraphPath(graphEdges, edge.TargetLocation, targetLocation);
                if (!string.Equals(edge.TargetLocation, targetLocation, StringComparison.OrdinalIgnoreCase) && remainingPath.Length == 0)
                {
                    observedBlocks.Add("recovery_route_graph_no_path_home");
                    continue;
                }
                if (remainingPath.Length > 0 &&
                    string.Equals(
                        remainingPath[0].TargetLocation,
                        currentLocation,
                        StringComparison.OrdinalIgnoreCase))
                {
                    observedBlocks.Add(
                        "recovery_route_graph_immediate_reverse_cycle");
                    continue;
                }

                var connector = FindMatchingCurrentRouteConnector(snapshot, edge);
                if (!connector.HasValue)
                {
                    observedBlocks.Add("recovery_current_connector_not_transparently_confirmed");
                    continue;
                }

                var gateBlock = RecoveryConnectorGateBlock(snapshot, edge);
                if (!string.IsNullOrWhiteSpace(gateBlock))
                {
                    observedBlocks.Add(gateBlock);
                    continue;
                }

                var pathTiles = RecoveryConnectorPathTiles(snapshot, edge, connector.Value, origin, clearForQuote);
                if (!pathTiles.HasValue)
                {
                    observedBlocks.Add("recovery_current_connector_start_segment_unreachable");
                    continue;
                }

                candidates.Add(new RecoveryRouteStep
                {
                    Edge = edge,
                    PathTiles = pathTiles.Value,
                    EstimatedTicks = Math.Max(60, (pathTiles.Value + 1) * 60),
                    RemainingConnectorCount = remainingPath.Length + 1
                });
            }

            var selected = candidates
                .OrderBy(candidate => candidate.RemainingConnectorCount)
                .ThenBy(candidate => candidate.PathTiles)
                .ThenBy(candidate => candidate.Edge.FromY)
                .ThenBy(candidate => candidate.Edge.FromX)
                .FirstOrDefault();
            return selected is null
                ? new RecoveryRoutePlanResult
                {
                    BlockReasons = observedBlocks
                        .DefaultIfEmpty("recovery_route_home_step_unavailable")
                        .Distinct(StringComparer.Ordinal)
                        .ToArray()
                }
                : new RecoveryRoutePlanResult { Step = selected };
        }

        private static RecoveryRoutePlanResult BlockedRecoveryRoute(string reason)
        {
            return new RecoveryRoutePlanResult { BlockReasons = new[] { reason } };
        }

        private static bool RecoveryRouteClearancePending(
            RecoveryRoutePlanResult routePlan)
        {
            return routePlan.BlockReasons.Contains(
                "recovery_current_connector_start_segment_unreachable",
                StringComparer.Ordinal);
        }

        private static bool IsRecoveryConnectorKind(string kind)
        {
            return kind is "warp" or "touch_action_warp" or "magic_warp" or "action_warp" or "locked_door_warp" or "building_door" or "native_bus_transport";
        }

        private static JsonElement? FindMatchingCurrentRouteConnector(SnapshotEnvelope snapshot, RouteGraphEdge edge)
        {
            var routeConnectors = ReadStateFieldValue(snapshot, "locations", "route_connectors");
            if (!routeConnectors.HasValue ||
                routeConnectors.Value.ValueKind != JsonValueKind.Object ||
                !routeConnectors.Value.TryGetProperty("connectors", out var connectors) ||
                connectors.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var connectorLocation = ReadString(routeConnectors.Value, "location_id");
            if (string.IsNullOrWhiteSpace(connectorLocation) ||
                !string.Equals(connectorLocation, edge.FromLocation, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            foreach (var connector in connectors.EnumerateArray())
            {
                if (connector.ValueKind != JsonValueKind.Object ||
                    ReadBool(connector, "resolved") != true ||
                    !string.Equals(ReadString(connector, "kind"), edge.Kind, StringComparison.OrdinalIgnoreCase) ||
                    ReadNullableInt(connector, "tile_x") != edge.FromX ||
                    ReadNullableInt(connector, "tile_y") != edge.FromY ||
                    !string.Equals(ReadString(connector, "target_location"), edge.TargetLocation, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var sourceProperty = ReadString(connector, "source_property");
                if ((edge.Kind is "action_warp" or "locked_door_warp") &&
                    !string.Equals(sourceProperty, "Buildings.Action", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (edge.Kind is "touch_action_warp" or "magic_warp" &&
                    !string.Equals(sourceProperty, "Back.TouchAction", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (edge.Kind == "native_bus_transport" &&
                    !string.Equals(sourceProperty, "Back.TouchAction", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(
                        sourceProperty,
                        "BusStop.checkAction Buildings/outdoors tile index 1057",
                        StringComparison.Ordinal))
                {
                    continue;
                }

                var connectorTargetX = ReadNullableInt(connector, "target_x");
                var connectorTargetY = ReadNullableInt(connector, "target_y");
                if (edge.TargetX.HasValue && edge.TargetY.HasValue &&
                    (connectorTargetX != edge.TargetX || connectorTargetY != edge.TargetY))
                {
                    continue;
                }

                return connector;
            }

            return null;
        }

        private static string? RecoveryConnectorGateBlock(SnapshotEnvelope snapshot, RouteGraphEdge edge)
        {
            if (edge.Kind is "building_door" or "magic_warp")
            {
                return null;
            }

            var gateContext = ReadStateFieldValue(
                snapshot,
                "locations",
                "route_gate_context");
            if (!gateContext.HasValue ||
                gateContext.Value.ValueKind != JsonValueKind.Object ||
                !gateContext.Value.TryGetProperty("action_gates", out var gates) ||
                gates.ValueKind != JsonValueKind.Array)
            {
                return edge.Kind == "warp"
                    ? null
                    : "recovery_current_connector_gate_context_unavailable";
            }

            var gate = FindMatchingCurrentRouteGate(snapshot, edge);
            if (!gate.HasValue)
            {
                return edge.Kind == "warp"
                    ? null
                    : "recovery_current_connector_gate_unresolved";
            }

            if (!gate.Value.TryGetProperty("allowed_now", out var allowed) ||
                allowed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return "recovery_current_connector_gate_unresolved";
            }

            if (allowed.ValueKind == JsonValueKind.True)
            {
                return null;
            }
            return edge.Kind == "warp"
                ? "recovery_current_connector_active_festival_transit_closed"
                : "recovery_current_connector_gate_closed";
        }

        private static JsonElement? FindMatchingCurrentRouteGate(
            SnapshotEnvelope snapshot,
            RouteGraphEdge edge)
        {
            var gateContext = ReadStateFieldValue(
                snapshot,
                "locations",
                "route_gate_context");
            if (!gateContext.HasValue ||
                gateContext.Value.ValueKind != JsonValueKind.Object ||
                !gateContext.Value.TryGetProperty("action_gates", out var gates) ||
                gates.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var gate in gates.EnumerateArray())
            {
                if (gate.ValueKind != JsonValueKind.Object ||
                    ReadNullableInt(gate, "tile_x") != edge.FromX ||
                    ReadNullableInt(gate, "tile_y") != edge.FromY ||
                    edge.Kind == "warp" &&
                    (!string.Equals(
                        ReadString(gate, "kind"),
                        "ordinary_warp_active_festival",
                        StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(
                        ReadString(gate, "target_location"),
                        edge.TargetLocation,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                return gate;
            }

            return null;
        }

        private static int? RecoveryConnectorPathTiles(SnapshotEnvelope snapshot, RouteGraphEdge edge, JsonElement connector,
            (int X, int Y)? origin = null, (int X, int Y)? clearForQuote = null)
        {
            var startX = origin?.X ?? ReadStateFieldIntOptional(snapshot, "player", "tile_x");
            var startY = origin?.Y ?? ReadStateFieldIntOptional(snapshot, "player", "tile_y");
            var grid = ReadStateFieldValue(snapshot, "locations", "collision_grid");
            if (!startX.HasValue || !startY.HasValue || !grid.HasValue || grid.Value.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var width = ReadInt(grid.Value, "width");
            var height = ReadInt(grid.Value, "height");
            if (width <= 0 || height <= 0 || !TileInBounds(startX.Value, startY.Value, width, height))
            {
                return null;
            }

            var blocked = ReadBlockedCollisionTiles(grid.Value);
            var unsupported = ReadUnsupportedRouteActionTiles(snapshot);
            var connectorTiles =
                ReadCurrentRouteConnectorTileKeys(snapshot);
            if (clearForQuote is { } tile)
            {
                var key = TileKey(tile.X, tile.Y);
                if (unsupported.Contains(key) || connectorTiles.Contains(key) || !blocked.Remove(key)) return null;
            }
            var standX = ReadNullableInt(connector, "stand_tile_x");
            var standY = ReadNullableInt(connector, "stand_tile_y");
            var standTiles = RouteConnectorStandTileResolver.ResolveCandidates(
                edge.Kind,
                edge.FromX!.Value,
                edge.FromY!.Value,
                width,
                height,
                standX,
                standY);

            var passable = new HashSet<string>(blocked, StringComparer.Ordinal);
            InteriorDoorTransit.AllowPassage(snapshot, grid.Value, passable);
            return standTiles
                .Where(tile =>
                     TileInBounds(tile.X, tile.Y, width, height) &&
                     !blocked.Contains(TileKey(tile.X, tile.Y)) &&
                     !unsupported.Contains(TileKey(tile.X, tile.Y)) &&
                     !connectorTiles.Contains(
                         TileKey(tile.X, tile.Y)))
                .Select(tile => ShortestPathLength(startX.Value, startY.Value, tile.X, tile.Y, width, height, passable, unsupported))
                .Where(length => length.HasValue)
                .OrderBy(length => length)
                .FirstOrDefault();
        }

        private static HashSet<string>
            ReadCurrentRouteConnectorTileKeys(
                SnapshotEnvelope snapshot)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            var routeConnectors = ReadStateFieldValue(
                snapshot,
                "locations",
                "route_connectors");
            if (!routeConnectors.HasValue ||
                routeConnectors.Value.ValueKind !=
                    JsonValueKind.Object ||
                !routeConnectors.Value.TryGetProperty(
                    "connectors",
                    out var connectors) ||
                connectors.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var connector in connectors.EnumerateArray()
                .Where(connector =>
                    connector.ValueKind == JsonValueKind.Object &&
                    ReadBool(connector, "resolved") == true))
            {
                var x = ReadNullableInt(connector, "tile_x");
                var y = ReadNullableInt(connector, "tile_y");
                if (x.HasValue && y.HasValue)
                {
                    result.Add(TileKey(x.Value, y.Value));
                }
            }
            return result;
        }

        private static RouteGraphEdge[] FindResolvedRouteGraphPath(JsonElement graph, string startLocation, string targetLocation)
        {
            return FindResolvedRouteGraphPath(ReadResolvedRouteGraphEdges(graph), startLocation, targetLocation);
        }

        private static RouteGraphEdge[] ReadResolvedRouteGraphEdges(JsonElement graph)
        {
            if (!graph.TryGetProperty("edges", out var edges) || edges.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<RouteGraphEdge>();
            }

            var resolvedEdges = new List<RouteGraphEdge>();
            foreach (var edge in edges.EnumerateArray())
            {
                if (edge.ValueKind != JsonValueKind.Object ||
                    !edge.TryGetProperty("resolved", out var resolved) ||
                    resolved.ValueKind != JsonValueKind.True)
                {
                    continue;
                }

                var kind = ReadString(edge, "kind");
                var from = ReadString(edge, "from_location");
                var target = ReadString(edge, "target_location");
                if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(target))
                {
                    continue;
                }

                resolvedEdges.Add(new RouteGraphEdge(
                    string.IsNullOrWhiteSpace(kind) ? "unknown" : kind,
                    from,
                    target,
                    ReadNullableInt(edge, "from_x"),
                    ReadNullableInt(edge, "from_y"),
                    ReadNullableInt(edge, "target_x"),
                    ReadNullableInt(edge, "target_y")));
            }

            return resolvedEdges.ToArray();
        }

        private static RouteGraphEdge[] FindResolvedRouteGraphPath(RouteGraphEdge[] edges, string startLocation, string targetLocation)
        {
            var adjacency = new Dictionary<string, List<RouteGraphEdge>>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in edges)
            {
                if (!adjacency.TryGetValue(edge.FromLocation, out var targets))
                {
                    targets = new List<RouteGraphEdge>();
                    adjacency[edge.FromLocation] = targets;
                }

                targets.Add(edge);
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { startLocation };
            var queue = new Queue<(string Location, RouteGraphEdge[] Path)>();
            queue.Enqueue((startLocation, Array.Empty<RouteGraphEdge>()));
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (string.Equals(current.Location, targetLocation, StringComparison.OrdinalIgnoreCase))
                {
                    return current.Path;
                }

                if (!adjacency.TryGetValue(current.Location, out var nextEdges))
                {
                    continue;
                }

                foreach (var next in nextEdges)
                {
                    if (visited.Add(next.TargetLocation))
                    {
                        queue.Enqueue((next.TargetLocation, current.Path.Concat(new[] { next }).ToArray()));
                    }
                }
            }

            return Array.Empty<RouteGraphEdge>();
        }

        private static HashSet<string> ReadBlockedCollisionTiles(JsonElement collisionGrid)
            => RouteGridPathfinder.ReadBlockedTiles(collisionGrid);

        private static HashSet<string> ReadUnsupportedRouteActionTiles(SnapshotEnvelope snapshot)
            => RouteGridPathfinder.ReadUnsupportedActionTiles(snapshot);

        private static bool PathExists(int startX, int startY, int targetX, int targetY, int width, int height, HashSet<string> blockedTiles, HashSet<string> extraBlockedTiles)
            => ShortestPathLength(
                startX,
                startY,
                targetX,
                targetY,
                width,
                height,
                blockedTiles,
                extraBlockedTiles).HasValue;

        private static int? ShortestPathLength(int startX, int startY, int targetX, int targetY, int width, int height, HashSet<string> blockedTiles, HashSet<string> extraBlockedTiles)
            => RouteGridPathfinder.ShortestPathLength(
                startX,
                startY,
                targetX,
                targetY,
                width,
                height,
                blockedTiles,
                extraBlockedTiles);

        private static IEnumerable<(int X, int Y)> Neighbors(int x, int y)
            => RouteGridPathfinder.Neighbors(x, y);

        private static bool TileInBounds(int x, int y, int width, int height)
            => RouteGridPathfinder.InBounds(x, y, width, height);

        private static string TileKey(int x, int y)
            => RouteGridPathfinder.Key(x, y);

    }
}
