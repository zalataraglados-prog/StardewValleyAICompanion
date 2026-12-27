using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.NativeRules;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    private const string SkullKeyIngress = "grandpa_skull_key_ingress";

    // The lobby approach is a preparation step, not an alternative to the
    // floor-120 chest contract. Only resume a mine known to have been entered.
    internal static OptionAvailabilityCandidate? SkullKeyIngressRequest(SnapshotEnvelope snapshot,
        StrategyCommitmentLedger? ledger = null)
    {
        foreach (var field in new[] { "has_skull_key", "current_mine_level", "deepest_mine_level", "inventory", "health", "energy" })
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", field)))
                return null;
        if (ReadStateFieldValue(snapshot, "player", "has_skull_key")?.ValueKind != JsonValueKind.False ||
            ReadStateFieldIntOptional(snapshot, "player", "current_mine_level") != 0 ||
            ReadStateFieldIntOptional(snapshot, "player", "deepest_mine_level") is not > 0 ||
            ReadStateFieldIntOptional(snapshot, "player", "health") is not > OrdinaryMineReadiness.RevivalHealth ||
            ReadStateFieldDoubleOptional(snapshot, "player", "energy") is not > OrdinaryMineReadiness.UnchargedSwing ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } inventory ||
            !MaterialTransferIntentBinder.TryReadGraph(snapshot, out var graph))
            return null;

        var players = graph!.InventoryNodes.Where(n => n.InventoryKind == "player_inventory" &&
            n.ActorUseAuthorized && n.SupplyState == "available").ToArray();
        if (players.Length != 1) return null;
        var missing = MissingMineSupplies(inventory, players[0]).ToArray();
        if (missing.Length > 0)
        {
            // Each missing kind is a distinct, not already carried inventory stack.
            if (players[0].Capacity - players[0].Slots.Length < missing.Length) return null;
            return MineSupplyRequest(graph, players[0], missing, ledger);
        }

        return new OptionAvailabilityCandidate
        {
            OptionId = "mining.reach_depth",
            Parameters = new[]
            {
                Parameter(SkullKeyIngress, "true"),
                Parameter("target_depth", "120"),
                Parameter("target_location_family", "ordinary_mines")
            }
        };
    }

    private EventCandidate[] MiningReachDepthCandidates(SnapshotEnvelope snapshot, SmallModelActionParameter[] parameters,
        StrategyCommitmentLedger? commitmentLedger)
    {
        if (ReadParameter(parameters, SkullKeyIngress) == "true")
        {
            var intent = SkullKeyIngressRequest(snapshot);
            if (intent?.OptionId != "mining.reach_depth" || HasMineFloor(snapshot) ||
                intent.Parameters.Any(p => ReadParameter(parameters, p.Name) != p.Value))
                return Array.Empty<EventCandidate>();
            var ingress = MiningReachDepthIngressCandidates(snapshot, parameters);
            foreach (var step in ingress)
                step.Parameters = step.Parameters.Concat(intent.Parameters).ToArray();
            return ingress;
        }

        var currentFloorCandidates = MiningReachDepthCandidateBuilder.Build(snapshot, parameters, commitmentLedger);
        var trainCombat = string.Equals(
                ReadParameter(parameters, "skill_training_target_id"),
                "combat",
                StringComparison.Ordinal);
        if (!HasMineFloor(snapshot))
            return MiningReachDepthIngressCandidates(snapshot, parameters);
        if (!IsOrdinaryMineShaft(snapshot))
        {
            // Other loaded shafts have their own floor decisions, never the ordinary lobby or elevator.
            var mine = ReadStateFieldValue(snapshot, "mining", "current_mine");
            return mine is { ValueKind: JsonValueKind.Object } &&
                ReadBool(mine.Value, "is_loaded_current_location") == true &&
                ReadString(mine.Value, "mine_kind") is "skull_cavern" or "quarry_mine"
                ? currentFloorCandidates : Array.Empty<EventCandidate>();
        }
        if (trainCombat)
            return currentFloorCandidates;
        var buriedItemCandidates = MiningBuriedItemCandidateBuilder.Build(
            snapshot);
        EventCandidate[] WithBuriedItems(EventCandidate[] candidates) =>
            candidates.Concat(buriedItemCandidates).ToArray();
        var currentMine = ReadStateFieldValue(snapshot, "mining", "current_mine");
        var resources = ReadStateFieldValue(snapshot, "mining", "player_resources");
        if (!currentMine.HasValue || currentMine.Value.ValueKind != JsonValueKind.Object ||
            !resources.HasValue || resources.Value.ValueKind != JsonValueKind.Object)
            return WithBuriedItems(currentFloorCandidates);

        var currentDepth = ReadInt(currentMine.Value, "mine_level");
        var currentFamily = ReadString(currentMine.Value, "mine_kind");
        var targetDepth = ReadParameterInt(parameters, "target_depth");
        var requestedFamily = ReadParameter(parameters, "target_location_family");
        if (MiningReachDepthCandidateBuilder.ValidateTarget(
                currentDepth,
                currentFamily,
                targetDepth,
                requestedFamily).Length > 0)
            return WithBuriedItems(currentFloorCandidates);

        var deepest = ReadIntOptional(resources.Value, "deepest_mine_level");
        var elevatorTarget = MiningReachDepthCandidateBuilder.ElevatorStartFor(
            currentDepth,
            targetDepth,
            currentFamily,
            deepest);
        if (!targetDepth.HasValue || !elevatorTarget.HasValue || elevatorTarget.Value <= currentDepth ||
            !MineElevatorEndpointOrMenuPresent(snapshot))
            return WithBuriedItems(currentFloorCandidates);

        var elevatorMenuOpen = string.Equals(
            ActiveMenuTypeForCandidate(snapshot),
            "MineElevatorMenu",
            StringComparison.Ordinal);
        var retreat = false;
        if (!CurrentFloorStepMayYieldToElevator(currentFloorCandidates))
        {
            // The open menu changes the available exit, not the floor planner's safety decision.
            if (!elevatorMenuOpen || currentFloorCandidates.Length != 1 ||
                !currentFloorCandidates[0].Available ||
                ReadParameter(currentFloorCandidates[0].Parameters, "execution_option_id") != "executor.exit_mine")
                return WithBuriedItems(currentFloorCandidates);
            retreat = true;
            elevatorTarget = 0;
        }

        var elevatorParameters = parameters
            .Where(parameter =>
                !string.Equals(parameter.Name, "target_depth", StringComparison.Ordinal) &&
                !string.Equals(parameter.Name, "target_location_family", StringComparison.Ordinal))
            .Concat(new[]
            {
                Parameter("target_depth", elevatorTarget.Value.ToString()),
                Parameter("target_location_family", "ordinary_mines")
            })
            .ToArray();
        var candidates = MiningElevatorCandidates(snapshot, elevatorParameters);
        foreach (var candidate in candidates)
        {
            candidate.CandidateId = candidate.CandidateId.Replace(
                "mining.use_elevator:",
                "mining.reach_depth:elevator:",
                StringComparison.Ordinal);
            if (retreat)
            {
                candidate.ExpectedEffect += ";reach_depth_retreat=true;fresh_snapshot_replan_required=true";
                continue;
            }
            candidate.ExpectedEffect +=
                ";reach_depth_objective_target=" + targetDepth.Value +
                ";elevator_checkpoint=" + elevatorTarget.Value;
            candidate.Parameters = UpsertMineReachDepthContinuation(
                candidate.Parameters,
                targetDepth.Value,
                elevatorTarget.Value,
                parameters);
        }
        return WithBuriedItems(candidates);
    }

    private EventCandidate[] MiningReachDepthIngressCandidates(
        SnapshotEnvelope snapshot,
        SmallModelActionParameter[] parameters)
    {
        var targetDepth = ReadParameterInt(parameters, "target_depth");
        var trainCombat = string.Equals(
            ReadParameter(parameters, "skill_training_target_id"),
            "combat",
            StringComparison.Ordinal);
        targetDepth ??= trainCombat ? 120 : null;
        var targetFamily = ReadParameter(parameters, "target_location_family");
        var reasons = MiningReachDepthCandidateBuilder.ValidateTarget(
                0,
                "ordinary_mines",
                targetDepth,
                targetFamily)
            .ToList();
        reasons.AddRange(MiningReachDepthCandidateBuilder.IngressLimits(snapshot,
            name => ReadParameterInt(parameters, name)));
        var currentLocation = ReadStateFieldString(
            snapshot,
            "player",
            "location_id");
        if (string.IsNullOrWhiteSpace(currentLocation))
            return Array.Empty<EventCandidate>();

        var routeTarget = string.Equals(
            currentLocation,
            "Mine",
            StringComparison.OrdinalIgnoreCase)
            ? "UndergroundMine1"
            : "Mine";
        var route = FindResolvedRoutePlan(
                snapshot,
                currentLocation,
                routeTarget,
                RouteConnectorCandidates(snapshot))
            ?.FirstActionCandidate;
        if (route is null)
        {
            reasons.Add(string.Equals(routeTarget, "Mine", StringComparison.Ordinal)
                ? "ordinary_mine_lobby_route_unavailable"
                : "ordinary_mine_floor_one_entry_unavailable");
            return new[]
            {
                BlockedMineIngressCandidate(
                    currentLocation,
                    targetDepth,
                    reasons.ToArray())
            };
        }

        var continuation = new[]
        {
            Parameter("continuation.option_id", "mining.reach_depth"),
            Parameter(
                "continuation.target_depth",
                targetDepth?.ToString() ?? string.Empty),
            Parameter(
                "continuation.target_location_family",
                "ordinary_mines"),
            Parameter(
                "continuation.skill_training_target_id",
                trainCombat ? "combat" : string.Empty),
            Parameter(
                "continuation.target_skill_level",
                ReadParameter(parameters, "target_skill_level") ?? string.Empty),
            Parameter(
                "continuation.latest_exit_time",
                ReadParameter(parameters, "latest_exit_time") ?? string.Empty),
            Parameter(
                "continuation.minimum_reserve_health",
                ReadParameter(parameters, "minimum_reserve_health") ?? string.Empty),
            Parameter(
                "continuation.minimum_reserve_energy",
                ReadParameter(parameters, "minimum_reserve_energy") ?? string.Empty),
            Parameter(
                "continuation.resource_preservation_policy",
                ReadParameter(parameters, "resource_preservation_policy") ??
                    MiningResourcePreservationPolicies.PreserveStaircases)
        };
        var blocks = reasons
            .Concat(route.BlockReasons)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new[]
        {
            new EventCandidate
            {
                CandidateId =
                    "mining.reach_depth:ingress:" +
                    currentLocation + ":to=" + routeTarget + ":" +
                    (targetDepth?.ToString() ?? "missing"),
                Kind = "route_connector_tile",
                Available = route.Available && blocks.Length == 0,
                LocationId = currentLocation,
                TileX = route.TileX,
                TileY = route.TileY,
                ExpectedEffect =
                    "ordinary_mine_ingress_progress=true;" +
                    "expected_target_location=" + routeTarget + ";" +
                    "reach_depth_objective_target=" +
                    (targetDepth?.ToString() ?? "missing") + ";" +
                    "fresh_snapshot_replan_required=true",
                EstimatedTicks = route.EstimatedTicks,
                EnergyCost = 0,
                AvailabilityClass = "ordinary_mine_ingress_route_step",
                AllowedNow = route.AllowedNow,
                AllowedToday = route.AllowedToday,
                NextOpenTime = route.NextOpenTime,
                EffectiveOpenTime = route.EffectiveOpenTime,
                ClosesAt = route.ClosesAt,
                WaitCost = route.WaitCost,
                GateReasons = route.GateReasons,
                BlockReasons = blocks,
                Parameters = route.Parameters
                    .Where(parameter => !parameter.Name.StartsWith(
                        "continuation.",
                        StringComparison.Ordinal))
                    .Concat(continuation)
                    .ToArray()
            }
        };
    }

    private static EventCandidate BlockedMineIngressCandidate(
        string currentLocation,
        int? targetDepth,
        params string[] reasons) => new()
    {
        CandidateId =
            "mining.reach_depth:ingress:blocked:" +
            currentLocation + ":" + (targetDepth?.ToString() ?? "missing"),
        Kind = "route_connector_tile",
        Available = false,
        LocationId = currentLocation,
        ExpectedEffect = "ordinary_mine_ingress_not_executed",
        AvailabilityClass = "ordinary_mine_ingress_blocked",
        BlockReasons = reasons
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray(),
        Parameters = new[]
        {
            Parameter("continuation.option_id", "mining.reach_depth"),
            Parameter(
                "continuation.target_depth",
                targetDepth?.ToString() ?? string.Empty),
            Parameter(
                "continuation.target_location_family",
                "ordinary_mines")
        }
    };

    private static bool CurrentFloorStepMayYieldToElevator(EventCandidate[] candidates)
    {
        var candidate = candidates.SingleOrDefault();
        if (candidate is null || !candidate.Available)
            return false;

        var executionOptionId = ReadParameter(candidate.Parameters, "execution_option_id");
        return executionOptionId == "executor.mine_stone" ||
            executionOptionId == "executor.descend_ladder" ||
            executionOptionId == "executor.descend_shaft" ||
            executionOptionId == "executor.place_staircase";
    }

    private EventCandidate[] MiningElevatorCandidates(SnapshotEnvelope snapshot, SmallModelActionParameter[] parameters)
    {
        var target = ReadParameterInt(parameters, "target_depth");
        var deepest = ReadStateFieldIntOptional(snapshot, "player", "deepest_mine_level");
        var currentLevel = ReadStateFieldIntOptional(snapshot, "player", "current_mine_level");
        var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
        var targetFamily = ReadParameter(parameters, "target_location_family");
        var reasons = MineElevatorTargetReasons(target, deepest, currentLevel, targetFamily).ToList();
        if (currentLevel > 0 && !IsOrdinaryMineShaft(snapshot))
            reasons.Add("mine_elevator_requires_ordinary_mines_family");
        var activeMenuType = ActiveMenuTypeForCandidate(snapshot);

        if (string.Equals(activeMenuType, "MineElevatorMenu", StringComparison.Ordinal))
        {
            if (!ElevatorOriginMatches(snapshot, currentLevel, currentLocation))
                reasons.Add("mine_elevator_origin_mismatch");
            return MineElevatorMenuCandidates(snapshot, target, reasons);
        }
        if (ActiveMenuOpenForCandidate(snapshot))
            return new[] { BlockedMineElevatorCandidate(target, reasons.Append("mine_elevator_other_menu_open").ToArray()) };

        var inMineShaft = IsOrdinaryMineShaft(snapshot);
        if (target == 0 && !inMineShaft)
            reasons.Add("mine_elevator_floor_zero_requires_loaded_mineshaft");

        var endpointField = ReadStateFieldValue(snapshot, "current_location", "mine_elevator_action_tiles");
        var endpoint = endpointField.HasValue && endpointField.Value.ValueKind == JsonValueKind.Array
            ? endpointField.Value.EnumerateArray().FirstOrDefault(row =>
                row.ValueKind == JsonValueKind.Object &&
                string.Equals(ReadString(row, "action_type"), "MineElevator", StringComparison.Ordinal) &&
                ReadBool(row, "menu_available") == true)
            : default;
        if (endpoint.ValueKind != JsonValueKind.Object)
        {
            if (!inMineShaft && !string.Equals(currentLocation, "Mine", StringComparison.OrdinalIgnoreCase) && target > 0)
            {
                var route = FindResolvedRoutePlan(snapshot, currentLocation, "Mine", RouteConnectorCandidates(snapshot))?.FirstActionCandidate;
                if (route is null)
                    return new[] { BlockedMineElevatorCandidate(target, reasons.Append("mine_elevator_route_to_entrance_unavailable").ToArray()) };

                var routeReasons = reasons.Concat(route.BlockReasons).Distinct(StringComparer.Ordinal).ToArray();
                return new[]
                {
                    new EventCandidate
                    {
                        CandidateId = $"mining.use_elevator:route:{target}:{currentLocation}:{route.TileX},{route.TileY}",
                        Kind = "route_connector_tile",
                        Available = route.Available && routeReasons.Length == 0,
                        LocationId = currentLocation,
                        TileX = route.TileX,
                        TileY = route.TileY,
                        ExpectedEffect = "mine_entrance_route_progress=true;fresh_snapshot_replan_required=true",
                        EstimatedTicks = route.EstimatedTicks,
                        EnergyCost = 0,
                        AvailabilityClass = "mine_elevator_cross_map_route_step",
                        AllowedNow = route.AllowedNow,
                        AllowedToday = route.AllowedToday,
                        NextOpenTime = route.NextOpenTime,
                        EffectiveOpenTime = route.EffectiveOpenTime,
                        ClosesAt = route.ClosesAt,
                        WaitCost = route.WaitCost,
                        GateReasons = route.GateReasons,
                        BlockReasons = routeReasons,
                        Parameters = route.Parameters.Concat(MineElevatorIdentityParameters(target)).Concat(new[]
                        {
                            Parameter("continuation.option_id", "mining.use_elevator"),
                            Parameter("continuation.target_location", "Mine")
                        }).ToArray()
                    }
                };
            }

            reasons.Add(inMineShaft
                ? "mine_elevator_endpoint_not_present_on_current_mine_floor"
                : "mine_elevator_endpoint_missing_at_mine_entrance");
            return new[] { BlockedMineElevatorCandidate(target, reasons.ToArray()) };
        }

        var actionX = ReadInt(endpoint, "tile_x", -1);
        var actionY = ReadInt(endpoint, "tile_y", -1);
        if (!ElevatorOriginMatches(snapshot, currentLevel, currentLocation) ||
            !ElevatorEndpointMatches(snapshot, endpoint, actionX, actionY, currentLevel == 0, target))
            return new[] { BlockedMineElevatorCandidate(target, "mine_elevator_endpoint_mismatch") };
        var stand = FindBestStandTile(snapshot, actionX, actionY);
        if (stand is null)
            reasons.Add("mine_elevator_adjacent_stand_tile_unavailable");
        var playerX = ReadStateFieldIntOptional(snapshot, "player", "tile_x");
        var playerY = ReadStateFieldIntOptional(snapshot, "player", "tile_y");
        var identity = MineElevatorIdentityParameters(target).Concat(new[]
        {
            Parameter("elevator_origin_level", currentLevel.ToString()!),
            Parameter("elevator_origin_location", currentLocation),
            Parameter("elevator_native_dispatch", ReadString(endpoint, "native_dispatch"))
        });

        if (stand is not null && (playerX != stand.X || playerY != stand.Y))
        {
            var approachReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
            return new[]
            {
                new EventCandidate
                {
                    CandidateId = $"mining.use_elevator:approach:{target}:{actionX},{actionY}",
                    Kind = "mine_elevator_approach",
                    Available = approachReasons.Length == 0,
                    LocationId = currentLocation,
                    TileX = stand.X,
                    TileY = stand.Y,
                    ExpectedEffect = "player_adjacent_to_exact_mine_elevator_action=true;fresh_snapshot_replan_required=true",
                    EstimatedTicks = 180,
                    EnergyCost = 0,
                    AvailabilityClass = "mine_elevator_approach",
                    BlockReasons = approachReasons,
                    Parameters = identity.Concat(new[]
                    {
                        Parameter("target_tile_x", stand.X.ToString()),
                        Parameter("target_tile_y", stand.Y.ToString()),
                        Parameter("elevator_action_tile_x", actionX.ToString()),
                        Parameter("elevator_action_tile_y", actionY.ToString()),
                        Parameter("max_movement_tiles", "128")
                    }).ToArray()
                }
            };
        }

        var openReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
        return new[]
        {
            new EventCandidate
            {
                CandidateId = $"mining.use_elevator:open:{target}:{actionX},{actionY}",
                Kind = "open_mine_elevator",
                Available = openReasons.Length == 0,
                LocationId = currentLocation,
                TileX = actionX,
                TileY = actionY,
                ExpectedEffect = "menus.active_menu.type=MineElevatorMenu;fresh_snapshot_replan_required=true",
                EstimatedTicks = 30,
                EnergyCost = 0,
                AvailabilityClass = "native_mine_elevator_action_ready",
                BlockReasons = openReasons,
                Parameters = identity.Concat(new[]
                {
                    Parameter("target_tile_x", actionX.ToString()),
                    Parameter("target_tile_y", actionY.ToString()),
                    Parameter("stand_tile_x", stand?.X.ToString() ?? string.Empty),
                    Parameter("stand_tile_y", stand?.Y.ToString() ?? string.Empty),
                    Parameter("interaction_kind", "map_action"),
                    Parameter("expected_action_type", "MineElevator")
                }).ToArray()
            }
        };
    }

    private static bool ElevatorOriginMatches(SnapshotEnvelope snapshot, int? level, string location)
    {
        if (level == 0) return location == "Mine";
        return level is > 0 and <= 120 && !string.IsNullOrEmpty(location) && location != "Mine" &&
            ReadStateFieldValue(snapshot, "mining", "current_mine") is { ValueKind: JsonValueKind.Object } mine &&
            ReadBool(mine, "is_loaded_current_location") == true && ReadString(mine, "location_id") == location &&
            ReadInt(mine, "mine_level") == level && ReadString(mine, "mine_kind") == "ordinary_mines" &&
            ReadBool(mine, "is_skull_cavern") == false && ReadBool(mine, "is_quarry_mine") == false;
    }

    // Generic action coverage describes map properties, not MineShaft.checkAction tile dispatch.
    private static bool ElevatorEndpointMatches(SnapshotEnvelope snapshot, JsonElement endpoint,
        int x, int y, bool lobby, int? target)
    {
        if (x < 0 || y < 0 || !ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "mine_elevator_action_tiles")) ||
            ReadInt(endpoint, "lowest_level_reached", -1) < Math.Max(OrdinaryMineElevator.Interval, target ?? 0) ||
            ReadStateFieldValue(snapshot, "locations", "route_action_branch_coverage") is not { ValueKind: JsonValueKind.Object } coverage ||
            !coverage.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return false;
        var matches = rows.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object &&
            ReadInt(row, "tile_x", -1) == x && ReadInt(row, "tile_y", -1) == y).ToArray();
        return lobby
            ? ReadString(endpoint, "native_dispatch") == "GameLocation.performAction Action=MineElevator" &&
              ReadString(endpoint, "action") == "MineElevator" && ReadIntOptional(endpoint, "mine_tile_index") is null &&
              matches.Length == 1 && ReadString(matches[0], "branch") == "MineElevator" &&
              (!matches[0].TryGetProperty("source_property", out _) || ReadString(matches[0], "source_property") == "Buildings.Action") &&
              (!matches[0].TryGetProperty("raw_action", out _) || ReadString(matches[0], "raw_action") == "MineElevator")
            : ReadString(endpoint, "native_dispatch") == "MineShaft.checkAction Buildings/mine tile index 112" &&
              ReadInt(endpoint, "mine_tile_index") == 112 && string.IsNullOrEmpty(ReadString(endpoint, "action")) &&
              matches.Length == 0;
    }

    private static EventCandidate[] MineElevatorMenuCandidates(SnapshotEnvelope snapshot, int? target, List<string> reasons)
    {
        var state = ReadStateFieldValue(snapshot, "menus", "menu_specific_state");
        if (!state.HasValue || state.Value.ValueKind != JsonValueKind.Object ||
            !string.Equals(ReadString(state.Value, "kind"), "mine_elevator", StringComparison.Ordinal))
            return new[] { BlockedMineElevatorCandidate(target, reasons.Append("mine_elevator_transparent_menu_state_missing").ToArray()) };

        var menu = state.Value;
        var level = ReadStateFieldIntOptional(snapshot, "player", "current_mine_level");
        if (ReadInt(menu, "current_mine_level", -1) != level ||
            ReadBool(menu, "is_current_location_mineshaft") != (level > 0) ||
            ReadInt(menu, "lowest_level_reached", -1) < Math.Max(OrdinaryMineElevator.Interval, target ?? 0))
            reasons.Add("mine_elevator_menu_origin_or_unlock_mismatch");
        var entries = menu.TryGetProperty("entries", out var entriesValue) ? entriesValue : default;
        if (!target.HasValue || entries.ValueKind != JsonValueKind.Array)
            reasons.Add("mine_elevator_destination_entries_missing");
        var offered = target.HasValue && entries.ValueKind == JsonValueKind.Array && entries.EnumerateArray().Any(entry =>
            ReadInt(entry, "floor", -1) == target.Value && ReadBool(entry, "selectable") == true);
        if (!offered)
            reasons.Add("mine_elevator_target_not_selectable_in_live_menu");
        var identity = ReadString(menu, "menu_identity_sha256");
        if (string.IsNullOrWhiteSpace(identity)) reasons.Add("mine_elevator_menu_identity_missing");
        var blocks = reasons.Distinct(StringComparer.Ordinal).ToArray();
        return new[]
        {
            new EventCandidate
            {
                CandidateId = $"mining.use_elevator:select:{target}:{identity}",
                Kind = "select_mine_elevator_floor",
                Available = blocks.Length == 0,
                LocationId = ReadStateFieldString(snapshot, "player", "location_id"),
                DisplayName = target?.ToString() ?? string.Empty,
                ExpectedEffect = target == 0 ? "player.location_id=Mine;player.tile=17,4" : $"mining.current_mine.mine_level={target}",
                EstimatedTicks = 30,
                EnergyCost = 0,
                AvailabilityClass = blocks.Length == 0 ? "native_mine_elevator_destination_ready" : "mine_elevator_destination_blocked",
                BlockReasons = blocks,
                Parameters = MineElevatorIdentityParameters(target).Concat(new[]
                {
                    Parameter("target_runtime_type", "MineElevatorMenu"),
                    Parameter("target_runtime_identity", identity),
                    Parameter("mine_elevator_menu_identity_sha256", identity)
                }).ToArray()
            }
        };
    }

    private static string[] MineElevatorTargetReasons(int? target, int? deepest, int? currentLevel, string targetFamily)
    {
        var reasons = new List<string>();
        if (!target.HasValue) reasons.Add("mine_elevator_target_depth_required");
        else if (!OrdinaryMineElevator.IsCheckpoint(target.Value))
            reasons.Add("mine_elevator_target_must_be_zero_or_multiple_of_five_through_120");
        if (!deepest.HasValue) reasons.Add("player_deepest_mine_level_missing");
        else if (target > Math.Min(deepest.Value, OrdinaryMineElevator.LastFloor)) reasons.Add("mine_elevator_target_beyond_unlocked_checkpoint");
        if (target.HasValue && currentLevel == target) reasons.Add("mine_elevator_target_is_current_level");
        if (!string.IsNullOrWhiteSpace(targetFamily) && !string.Equals(targetFamily, "ordinary_mines", StringComparison.Ordinal))
            reasons.Add("mine_elevator_requires_ordinary_mines_family");
        return reasons.ToArray();
    }

    private static bool HasMineFloor(SnapshotEnvelope snapshot) =>
        ReadStateFieldValue(snapshot, "mining", "current_mine") is { ValueKind: JsonValueKind.Object } ||
        ReadStateFieldIntOptional(snapshot, "player", "current_mine_level") > 0;

    private static bool IsOrdinaryMineShaft(SnapshotEnvelope snapshot)
    {
        var mine = ReadStateFieldValue(snapshot, "mining", "current_mine");
        return mine.HasValue && mine.Value.ValueKind == JsonValueKind.Object &&
            string.Equals(ReadString(mine.Value, "mine_kind"), "ordinary_mines", StringComparison.Ordinal);
    }

    private static SmallModelActionParameter[] MineElevatorIdentityParameters(int? target) => new[]
    {
        Parameter("target_depth", target?.ToString() ?? string.Empty),
        Parameter("target_location_family", "ordinary_mines"),
        Parameter("expected_mine_level_after", target?.ToString() ?? string.Empty)
    };

    private static bool MineElevatorEndpointOrMenuPresent(SnapshotEnvelope snapshot)
    {
        if (string.Equals(ActiveMenuTypeForCandidate(snapshot), "MineElevatorMenu", StringComparison.Ordinal))
            return true;

        var endpoints = ReadStateFieldValue(snapshot, "current_location", "mine_elevator_action_tiles");
        return endpoints.HasValue && endpoints.Value.ValueKind == JsonValueKind.Array &&
            endpoints.Value.EnumerateArray().Any(row =>
                row.ValueKind == JsonValueKind.Object &&
                string.Equals(ReadString(row, "action_type"), "MineElevator", StringComparison.Ordinal) &&
                ReadBool(row, "menu_available") == true);
    }

    private static SmallModelActionParameter[] UpsertMineReachDepthContinuation(
        SmallModelActionParameter[] parameters,
        int objectiveTarget,
        int elevatorTarget,
        SmallModelActionParameter[] request)
    {
        var replacedNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "continuation.option_id",
            "continuation.target_depth",
            "reach_depth_objective_target",
            "elevator_target_depth"
        };
        return parameters
            .Where(parameter => !replacedNames.Contains(parameter.Name))
            .Concat(new[]
            {
                Parameter("continuation.option_id", "mining.reach_depth"),
                Parameter("continuation.target_depth", objectiveTarget.ToString()),
                Parameter("reach_depth_objective_target", objectiveTarget.ToString()),
                Parameter("elevator_target_depth", elevatorTarget.ToString()),
                Parameter("continuation.target_location_family", "ordinary_mines")
            })
            .Concat(request.Where(p => p.Name is "latest_exit_time" or "minimum_reserve_health" or
                "minimum_reserve_energy" or "resource_preservation_policy" or "acquisition_target_route_kind" or
                "acquisition_target_source_id" or "acquisition_target_qualified_item_id")
                .Select(p => Parameter("continuation." + p.Name, p.Value)))
            .ToArray();
    }

    private static EventCandidate BlockedMineElevatorCandidate(int? target, params string[] reasons) => new()
    {
        CandidateId = $"mining.use_elevator:blocked:{target}",
        Kind = "select_mine_elevator_floor",
        Available = false,
        ExpectedEffect = "mine_elevator_not_used",
        AvailabilityClass = "mine_elevator_blocked",
        BlockReasons = reasons.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).ToArray(),
        Parameters = MineElevatorIdentityParameters(target)
    };
}
