using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class GrandpaDirectionDailyCandidateBinding
{
    // Local pot work has a native legality probe, not a shop opening window.
    // Never infer a permission from a missing time on a route or transaction.
    private static bool IsUntimedPotWork(string directionId, PolicyEventCandidatePrediction candidate) =>
        directionId == "complete_master_angler" && candidate.OptionId == CrabPotSupplyIdentity.OptionId &&
        candidate.Kind is "place_crab_pot" or "craft_crab_pot" or "load_crab_pot_bait" or "collect_crab_pot" &&
        candidate.Available && candidate.TimelineStatus == "ready_now" && candidate.GateReasons is { Length: 0 } &&
        candidate.AllowedNow is null && candidate.AllowedToday is null;

    private static bool IsPreparationCandidate(string directionId, PolicyEventCandidatePrediction candidate) =>
        directionId == "obtain_skull_key" && candidate.Kind is "route_connector_tile" or "transfer_inventory_item" ||
        directionId == "complete_master_angler" && CrabPotSupplyIdentity.Matches(candidate) ||
        candidate.Kind != "collect_crab_pot" && IsUntimedPotWork(directionId, candidate) ||
        directionId is "earn_money" or "complete_community_center" or "complete_museum_collection" &&
        candidate.Kind is "route_connector_tile" or "interact_endpoint";

    private static bool RequiresCurrentPreparationEvidence(string directionId, PolicyEventCandidatePrediction candidate) =>
        IsPreparationCandidate(directionId, candidate) ||
        IsUntimedPotWork(directionId, candidate) ||
        directionId == "complete_community_center" &&
        (candidate.OptionId == "quest.advance" || candidate.Kind is "read_first_junimo_note" or "pay_community_center_vault_bundle" ||
         candidate.Kind == "donate_community_center_item" && candidate.AllowedToday is null);

    private static bool IsWizardVisit(PolicyEventCandidatePrediction candidate, SnapshotEnvelope snapshot) =>
        candidate is { OptionId: "quest.advance", Kind: "route_connector_tile" } &&
        TryReadUniqueParameter(candidate, "quest_id", out var id) && id == "1" &&
        TryReadUniqueParameter(candidate, "quest_runtime_type", out var type) && type == "GoSomewhereQuest" &&
        TryReadUniqueParameter(candidate, "quest_next_action", out var step) && step == "go_to_location" &&
        TryReadUniqueParameter(candidate, "quest_target_location", out var target) && target == "WizardHouse" &&
        JunimoTextUnlock.NeedsVisit(snapshot);

    private static bool HasCurrentPreparationEvidence(
        string directionId, PolicyEventCandidatePrediction candidate, SnapshotEnvelope snapshot,
        StrategyCommitmentLedger? commitmentLedger, Strategy.StrategyCommitmentRead? currentRead,
        Dictionary<string, EventCandidate[]> preparationByOption,
        out string rejectionReason)
    {
        var optionId = directionId switch
        {
            "obtain_skull_key" => candidate.OptionId,
            "complete_master_angler" => CrabPotSupplyIdentity.OptionId,
            "earn_money" when candidate.OptionId == "economy.ship_items" &&
                candidate.Kind == "route_connector_tile" => candidate.OptionId,
            "earn_money" => "economy.sell_items",
            "complete_museum_collection" => "museum.donate_items",
            "complete_community_center" when IsWizardVisit(candidate, snapshot) => "quest.advance",
            _ => "community_center.donate_bundle_items"
        };
        rejectionReason = "preparation_candidate_not_bound_to_current_native_surface";
        if (candidate.OptionId != optionId)
            return false;

        // Reuse the producer's exact guards; a route is not proof of its terminal result.
        if (!preparationByOption.TryGetValue(optionId, out var currentPreparation))
        {
            var request = directionId == "obtain_skull_key"
                ? CandidateOptionAvailabilityEvaluator.SkullKeyIngressRequest(snapshot, commitmentLedger)
                : new OptionAvailabilityCandidate { OptionId = optionId };
            if (request is null || request.OptionId != optionId)
                return false;
            currentPreparation = new CandidateOptionAvailabilityEvaluator()
                .Evaluate(snapshot, new[] { request }, commitmentLedger: commitmentLedger, commitmentRead: currentRead)
                .Options.Single().EventCandidates;
            preparationByOption.Add(optionId, currentPreparation);
        }
        if (currentPreparation.Where(row => row.CandidateId == candidate.CandidateId).Take(2).ToArray() is not [var current] ||
            current.BlockReasons.Length > 0 ||
            !(current.Available || current.AllowedNow == false && current.AllowedToday == true) ||
            current.Kind != candidate.Kind || current.LocationId != candidate.LocationId ||
            current.TileX != candidate.TileX || current.TileY != candidate.TileY ||
            current.AllowedNow != candidate.AllowedNow || current.SlotIndex != candidate.SlotIndex ||
            (IsUntimedPotWork(directionId, candidate) &&
             (current.AllowedToday is not null || current.GateReasons is not { Length: 0 })) ||
            current.ShopId != candidate.ShopId || current.UnitPrice != candidate.UnitPrice ||
            current.QualifiedItemId != candidate.QualifiedItemId || current.Quantity != candidate.Quantity ||
            (CrabPotSupplyIdentity.Matches(candidate) &&
             candidate.Parameters.Any(p => p.Name.StartsWith("visit.", StringComparison.Ordinal) &&
                 !current.Parameters.Any(proof => proof.Name == p.Name && proof.Value == p.Value))) ||
            current.Parameters.Any(parameter =>
                !MatchesPreparationParameter(candidate, parameter.Name, parameter.Value)))
            return false;
        rejectionReason = string.Empty;
        return true;
    }

    private static bool MatchesPreparationParameter(
        PolicyEventCandidatePrediction candidate, string name, string expected)
    {
        // Crafting retains empty optional workbench fields in the personal menu.
        // Ordinary quests emit an explicit empty key. It must occur exactly once.
        if (candidate.Kind == "craft_crab_pot" ||
            candidate.OptionId == "quest.advance" && name == "quest_key" && expected == string.Empty)
            return candidate.Parameters.Where(p => p.Name == name).Select(p => p.Value).SequenceEqual([expected]);
        // The native ingress keeps explicit empty optional limits. Missing,
        // duplicated and substituted limits must still fail the fresh rebind.
        if (candidate.OptionId == "mining.reach_depth" && expected == string.Empty &&
            name.StartsWith("continuation.", StringComparison.Ordinal))
            return candidate.Parameters.Where(p => p.Name == name)
                .Select(p => p.Value).SequenceEqual(new[] { expected });
        return TryReadUniqueParameter(candidate, name, out var value) && value == expected;
    }
}
