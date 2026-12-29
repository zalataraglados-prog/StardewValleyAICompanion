using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Verifier;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private EventCandidate[] RouteConnectorCandidates(SnapshotEnvelope snapshot, int maxCandidates = 32)
        {
            var candidates = routeConnectorCandidatesBySnapshot.GetValue(
                snapshot,
                BuildRouteConnectorCandidates);

            return candidates
                .Take(Math.Max(1, maxCandidates))
                .ToArray();
        }

        private EventCandidate[] BuildRouteConnectorCandidates(SnapshotEnvelope snapshot)
        {
            var routeConnectors = ReadStateFieldValue(snapshot, "locations", "route_connectors");
            if (!routeConnectors.HasValue ||
                routeConnectors.Value.ValueKind != JsonValueKind.Object ||
                !routeConnectors.Value.TryGetProperty("connectors", out var connectors) ||
                connectors.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            var locationId = ReadString(routeConnectors.Value, "location_id");
            if (string.IsNullOrWhiteSpace(locationId))
            {
                locationId = ReadStateFieldString(snapshot, "player", "location_id");
            }

            var routeCandidates = connectors.EnumerateArray()
                .Where(connector => connector.ValueKind == JsonValueKind.Object && HasNumber(connector, "tile_x") && HasNumber(connector, "tile_y"))
                .Select(connector => RouteConnectorCandidate(snapshot, connector, locationId))
                .ToArray();
            return routeCandidates
                .Concat(RouteRepairClearObstacleCandidates(snapshot, routeCandidates))
                .GroupBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(candidate => candidate.TileY ?? 0)
                .ThenBy(candidate => candidate.TileX ?? 0)
                .ToArray();
        }

        private EventCandidate RouteConnectorCandidate(SnapshotEnvelope snapshot, JsonElement connector, string locationId)
        {
            var x = ReadInt(connector, "tile_x");
            var y = ReadInt(connector, "tile_y");
            var kind = ReadString(connector, "kind").ToLowerInvariant();
            var targetLocation = ReadString(connector, "target_location");
            var resolved = ReadBool(connector, "resolved") == true;
            var actionParameters = new List<SmallModelActionParameter>
            {
                Parameter("target_tile_x", x.ToString()),
                Parameter("target_tile_y", y.ToString()),
                Parameter("connector_kind", kind),
                Parameter("expected_target_location", targetLocation)
            };
            var standX = ReadNullableInt(connector, "stand_tile_x");
            var standY = ReadNullableInt(connector, "stand_tile_y");
            if (standX.HasValue && standY.HasValue)
            {
                actionParameters.Add(Parameter("stand_tile_x", standX.Value.ToString()));
                actionParameters.Add(Parameter("stand_tile_y", standY.Value.ToString()));
            }
            var targetX = ReadNullableInt(connector, "target_x");
            var targetY = ReadNullableInt(connector, "target_y");
            if (targetX.HasValue && targetY.HasValue)
            {
                actionParameters.Add(Parameter("expected_arrival_tile_x", targetX.Value.ToString()));
                actionParameters.Add(Parameter("expected_arrival_tile_y", targetY.Value.ToString()));
            }

            var routePreviewParameters = new List<SmallModelActionParameter>
            {
                Parameter("target_tile_x", x.ToString()),
                Parameter("target_tile_y", y.ToString())
            };
            if (!string.IsNullOrWhiteSpace(targetLocation))
            {
                routePreviewParameters.Add(Parameter("target_location", targetLocation));
            }

            var routePreviewBlocks = kind is "action_warp" or "locked_door_warp" or "building_door"
                ? Array.Empty<string>()
                : CompilerProbeBlockingReasons(snapshot, new OptionAvailabilityCandidate
                {
                    OptionId = "exploration.visit_location",
                    Parameters = routePreviewParameters.ToArray()
                });
            var executionProbe = CompilerProbeItem(snapshot, new OptionAvailabilityCandidate
            {
                OptionId = "executor.traverse_connector",
                Parameters = actionParameters.ToArray()
            });
            var blockReasons = routePreviewBlocks
                .Concat(CompilerProbeBlockingReasons(executionProbe))
                .Concat(!resolved
                    ? new[] { "route_connector_unresolved" }
                    : Array.Empty<string>())
                .Concat(string.IsNullOrWhiteSpace(targetLocation)
                    ? new[] { "route_connector_target_location_required" }
                    : Array.Empty<string>())
                .Concat(string.Equals(
                        locationId,
                        targetLocation,
                        StringComparison.OrdinalIgnoreCase)
                    ? new[] { "route_connector_cross_location_target_required" }
                    : Array.Empty<string>())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var normalizedParameters = executionProbe?.NormalizedCommand.Parameters ?? actionParameters.ToArray();
            var candidateParameters = new[]
                {
                    Parameter("execution_option_id", "executor.traverse_connector"),
                    Parameter("route.source_location_id", locationId),
                    Parameter("route.target_location_id", targetLocation),
                    Parameter(
                        "route.connector_resolved",
                        resolved.ToString().ToLowerInvariant()),
                    Parameter(
                        "route.snapshot_policy",
                        "one_connector_then_fresh_snapshot"),
                    Parameter(
                        "route.training_scope",
                        "exact_current_cross_location_connector")
                }
                .Concat(normalizedParameters)
                .ToArray();
            var estimatedTicks = ReadParameterInt(normalizedParameters, "estimated_ticks") ?? 0;
            var gateTimeline = ReadRouteGateTimeline(
                snapshot,
                x,
                y,
                kind,
                targetLocation);
            var unwindowedAllowed = !gateTimeline.HasValue &&
                blockReasons.Length == 0;
            var expectedEffect = "player.tile=" + x + "," + y +
                ";route_source_location=" + locationId +
                ";route_connector=" + kind +
                ";expected_target_location=" + targetLocation +
                ";route_connector_resolved=" +
                resolved.ToString().ToLowerInvariant() +
                ";route_training_scope=exact_current_cross_location_connector" +
                ";fresh_snapshot_replan_required=true";
            if (targetX.HasValue && targetY.HasValue)
            {
                expectedEffect += ";expected_arrival_tile=" + targetX.Value + "," + targetY.Value;
            }

            return new EventCandidate
            {
                CandidateId = RouteCandidateId(
                    locationId,
                    x,
                    y,
                    kind,
                    targetLocation,
                    targetX,
                    targetY),
                Kind = "route_connector_tile",
                Available = blockReasons.Length == 0,
                LocationId = locationId,
                TileX = x,
                TileY = y,
                ExpectedEffect = expectedEffect,
                EstimatedTicks = estimatedTicks,
                EnergyCost = 0,
                AvailabilityClass = gateTimeline.HasValue ? "windowed_route_connector" : "state_gated_route_connector",
                AllowedNow = gateTimeline?.AllowedNow ?? unwindowedAllowed,
                AllowedToday = gateTimeline?.AllowedToday ?? unwindowedAllowed,
                NextOpenTime = gateTimeline?.NextOpenTime,
                EffectiveOpenTime = gateTimeline?.EffectiveOpenTime,
                ClosesAt = gateTimeline?.ClosesAt,
                WaitCost = gateTimeline?.WaitCost,
                GateReasons = gateTimeline?.GateReasons ?? Array.Empty<string>(),
                BlockReasons = blockReasons,
                Parameters = candidateParameters
            };
        }

        // A wait can come from a different gate farther down a route. Only the
        // current, resolved door's own clock permits a pre-opening approach.
        internal static (int X, int Y, int Tiles)? TimedDoorStand(
            SnapshotEnvelope snapshot, string map, int x, int y, string target, int ax, int ay, int opens, int closes)
        {
            const string kind = "locked_door_warp";
            if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(map) ||
                ReadStateFieldString(snapshot, "player", "location_id") != map ||
                ReadStateFieldValue(snapshot, "locations", "route_connectors") is not { ValueKind: JsonValueKind.Object } table ||
                ReadString(table, "location_id") != map ||
                !table.TryGetProperty("connectors", out var rows) || rows.ValueKind != JsonValueKind.Array ||
                !rows.EnumerateArray().Any(row => row.ValueKind == JsonValueKind.Object &&
                    ReadString(row, "kind") == kind && ReadBool(row, "resolved") == true &&
                    ReadNullableInt(row, "tile_x") == x && ReadNullableInt(row, "tile_y") == y &&
                    ReadString(row, "target_location") == target &&
                    ReadNullableInt(row, "target_x") == ax && ReadNullableInt(row, "target_y") == ay) ||
                ReadStateFieldValue(snapshot, "locations", "route_gate_context") is not { ValueKind: JsonValueKind.Object } gates ||
                ReadString(gates, "location_id") != map ||
                ReadNullableInt(gates, "current_time") != ReadStateFieldInt(snapshot, "time", "time") ||
                ReadRouteGateTimeline(snapshot, x, y, kind, target) is not
                    { AllowedNow: false, AllowedToday: true, GateReasons: ["route_gate_not_open_yet"] } gate ||
                gate.NextOpenTime != opens || gate.ClosesAt != closes ||
                PlanTileProjection.RouteGrid(snapshot) is not { } grid ||
                ReadString(grid, "location_id") != map ||
                ReadNullableInt(grid, "width") is not int w || ReadNullableInt(grid, "height") is not int h ||
                x < 0 || y < 0 || x >= w || y >= h) return null;

            (int X, int Y, int Tiles)? best = null;
            foreach (var stand in RouteConnectorStandTileResolver.ResolveCandidates(kind, x, y, w, h, null, null))
            {
                if (CurrentRouteDistance(snapshot, stand.X, stand.Y) is not int path) continue;
                if (path == 0) return null;
                if (path > 0 && path <= ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles &&
                    (best is null || path < best.Value.Tiles)) best = (stand.X, stand.Y, path);
            }
            return best;
        }

        private static RouteGateTimeline? ReadRouteGateTimeline(
            SnapshotEnvelope snapshot,
            int tileX,
            int tileY,
            string connectorKind,
            string targetLocation)
        {
            var gateContext = ReadStateFieldValue(snapshot, "locations", "route_gate_context");
            if (!gateContext.HasValue ||
                gateContext.Value.ValueKind != JsonValueKind.Object ||
                !gateContext.Value.TryGetProperty("action_gates", out var gates) ||
                gates.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var expectedGateKind = connectorKind switch
            {
                "warp" => "ordinary_warp_active_festival",
                "locked_door_warp" => "locked_door_warp",
                "action_warp" or "touch_action_warp" => "warp_action",
                "native_bus_transport" => "native_bus_transport",
                _ => string.Empty
            };
            if (string.IsNullOrWhiteSpace(expectedGateKind))
            {
                return null;
            }

            var gate = gates.EnumerateArray().FirstOrDefault(candidate =>
                candidate.ValueKind == JsonValueKind.Object &&
                ReadNullableInt(candidate, "tile_x") == tileX &&
                ReadNullableInt(candidate, "tile_y") == tileY &&
                string.Equals(
                    ReadString(candidate, "kind"),
                    expectedGateKind,
                    StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(
                    ReadString(candidate, "target_location")) ||
                 string.Equals(
                    ReadString(candidate, "target_location"),
                    targetLocation,
                    StringComparison.OrdinalIgnoreCase)));
            var gateKind = ReadString(gate, "kind");
            if (gate.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var guildNotice = ReadBool(gate, "adventure_guild_notice") == true;
            var towerLocked = ReadBool(gate, "wizard_house_locked") == true;
            var allowedNow = guildNotice || towerLocked ? false : ReadBool(gate, "allowed_now");
            var effectiveOpenTime = ReadNullableInt(gate, "effective_open_time") ?? ReadNullableInt(gate, "open_time");
            var closeTime = ReadNullableInt(gate, "effective_close_time") ?? ReadNullableInt(gate, "close_time");
            var currentTime = ReadStateFieldInt(snapshot, "time", "time");
            var greenRainOverride = ReadBool(gate, "green_rain_override") == true;
            var hardGateOpen = RouteDatePermitsEntry(gate);
            // Published open/close values are nominal when the native gate has
            // an explicit time override. Keep those values in the snapshot only.
            if (allowedNow == true && hardGateOpen &&
                ReadBool(gate, "time_unrestricted_on_capture_date") == true)
            {
                effectiveOpenTime = null;
                closeTime = null;
            }
            var canOpenLaterToday = allowedNow == false &&
                hardGateOpen &&
                effectiveOpenTime.HasValue &&
                closeTime.HasValue &&
                currentTime < effectiveOpenTime.Value &&
                currentTime < closeTime.Value;
            var allowedToday = allowedNow == true || canOpenLaterToday;
            var reasons = new List<string>();
            if (allowedNow == false)
            {
                if (ReadBool(gate, "festival_closed") == true)
                {
                    reasons.Add("route_gate_festival_closed");
                }
                if (string.Equals(
                        gateKind,
                        "ordinary_warp_active_festival",
                        StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add(
                        "route_gate_active_festival_ordinary_transit_closed");
                }
                if (ReadBool(gate, "seed_shop_wednesday_closed") == true)
                {
                    reasons.Add("route_gate_seed_shop_wednesday_closed");
                }
                if (ReadBool(gate, "fish_shop_gone_fishing_closed") == true)
                {
                    reasons.Add("route_gate_fish_shop_gone_fishing_closed");
                }
                if (guildNotice)
                {
                    reasons.Add("route_gate_adventure_guild_notice");
                }
                if (towerLocked)
                {
                    reasons.Add("route_gate_wizard_house_locked");
                }
                if (ReadBool(gate, "friendship_allowed") == false && !greenRainOverride)
                {
                    reasons.Add("route_gate_friendship_blocked");
                }
                if (effectiveOpenTime.HasValue && currentTime < effectiveOpenTime.Value && hardGateOpen)
                {
                    reasons.Add("route_gate_not_open_yet");
                }
                else if (closeTime.HasValue && currentTime >= closeTime.Value)
                {
                    reasons.Add("route_gate_closed_for_day");
                }
            }

            return new RouteGateTimeline(
                allowedNow,
                allowedToday,
                canOpenLaterToday ? effectiveOpenTime : null,
                effectiveOpenTime,
                closeTime,
                WaitCostTicks(currentTime, effectiveOpenTime, allowedNow, allowedToday),
                reasons.ToArray());
        }

        private readonly struct RouteGateTimeline
        {
            public RouteGateTimeline(
                bool? allowedNow,
                bool? allowedToday,
                int? nextOpenTime,
                int? effectiveOpenTime,
                int? closesAt,
                int? waitCost,
                string[] gateReasons)
            {
                AllowedNow = allowedNow;
                AllowedToday = allowedToday;
                NextOpenTime = nextOpenTime;
                EffectiveOpenTime = effectiveOpenTime;
                ClosesAt = closesAt;
                WaitCost = waitCost;
                GateReasons = gateReasons;
            }

            public bool? AllowedNow { get; }
            public bool? AllowedToday { get; }
            public int? NextOpenTime { get; }
            public int? EffectiveOpenTime { get; }
            public int? ClosesAt { get; }
            public int? WaitCost { get; }
            public string[] GateReasons { get; }
        }

        private static string RouteCandidateId(
            string locationId,
            int tileX,
            int tileY,
            string kind,
            string targetLocation,
            int? targetX,
            int? targetY) =>
            "route:" + locationId + ":" + tileX + "," + tileY +
            ":" + kind + ":to=" + targetLocation +
            (targetX.HasValue && targetY.HasValue
                ? ":arrival=" + targetX.Value + "," + targetY.Value
                : string.Empty);

    }
}
