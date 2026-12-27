using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Core.Verifier;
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
            if (intent?.OptionId != "mining.reach_depth" || MineElevatorQuery.HasMineFloor(snapshot) ||
                intent.Parameters.Any(p => ReadParameter(parameters, p.Name) != p.Value))
                return Array.Empty<EventCandidate>();
            var ingress = MiningReachDepthIngressCandidates(snapshot, parameters);
            foreach (var step in ingress)
                step.Parameters = step.Parameters.Concat(intent.Parameters).ToArray();
            return ingress;
        }

        return MineElevatorQuery.ForDepth(snapshot, parameters, commitmentLedger,
            () => MiningReachDepthIngressCandidates(snapshot, parameters));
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

    // Share admission with planning, including the compiler probe and object trap.
    // This path cannot request routes or social events, and never builds the full provider registry.
    internal static OptionAvailability RecheckLocalElevator(SnapshotEnvelope snapshot, OptionAvailabilityCandidate request)
    {
        var registry = new OptionRegistry();
        var verifier = new Verifier.Verifier();
        var option = registry.GetRequired(request.OptionId);
        var safety = verifier.Verify(snapshot, option);
        var probe = ProbeCompiler(registry, new ActionQueueCompiler(registry, verifier), snapshot, request, null);
        var policy = SafetyPolicyGate.Evaluate(option, request, snapshot);
        var events = request.OptionId switch
        {
            "mining.reach_depth" when ReadParameter(request.Parameters, SkullKeyIngress) != "true" =>
                MineElevatorQuery.ForDepth(snapshot, request.Parameters, null),
            "mining.use_elevator" when safety.MissingStateFactors.Length == 0 =>
                MineElevatorQuery.ForDestination(snapshot, request.Parameters),
            _ => Array.Empty<EventCandidate>()
        };
        ApplyInteractionTraps(snapshot, events);
        return AssessCandidates(snapshot, request, new AdmissionChecks(option, safety, probe, policy),
            events, Array.Empty<EconomicCandidate>(), Array.Empty<EventCandidate>(), new List<string>());
    }

    private EventCandidate[] MiningElevatorCandidates(SnapshotEnvelope snapshot, SmallModelActionParameter[] parameters) =>
        MineElevatorQuery.ForDestination(snapshot, parameters, origin =>
            FindResolvedRoutePlan(snapshot, origin, "Mine", RouteConnectorCandidates(snapshot))?.FirstActionCandidate);
}
