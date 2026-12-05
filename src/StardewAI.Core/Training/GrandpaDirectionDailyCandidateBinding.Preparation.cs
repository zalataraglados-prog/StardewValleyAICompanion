using System;
using System.Linq;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class GrandpaDirectionDailyCandidateBinding
{
    private static bool IsPreparationCandidate(string directionId, PolicyEventCandidatePrediction candidate) =>
        directionId is "earn_money" or "complete_community_center" or "complete_museum_collection" &&
        candidate.Kind is "route_connector_tile" or "interact_endpoint";

    private static bool RequiresCurrentPreparationEvidence(string directionId, PolicyEventCandidatePrediction candidate) =>
        IsPreparationCandidate(directionId, candidate) ||
        directionId == "complete_community_center" &&
        candidate.Kind is "read_first_junimo_note" or "pay_community_center_vault_bundle";

    private static bool HasCurrentPreparationEvidence(
        string directionId, PolicyEventCandidatePrediction candidate, SnapshotEnvelope snapshot,
        StrategyCommitmentLedger? commitmentLedger,
        out string rejectionReason)
    {
        var optionId = directionId switch
        {
            "earn_money" => "economy.sell_items",
            "complete_museum_collection" => "museum.donate_items",
            _ => "community_center.donate_bundle_items"
        };
        rejectionReason = "preparation_candidate_not_bound_to_current_native_surface";
        if (candidate.OptionId != optionId)
            return false;

        // Reuse the producer's exact guards; a route is not proof of its terminal result.
        var current = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { optionId }, commitmentLedger: commitmentLedger).Options
            .Single().EventCandidates
            .SingleOrDefault(row => row.CandidateId == candidate.CandidateId);
        if (current is null || current.BlockReasons.Length > 0 ||
            !(current.Available || current.AllowedNow == false && current.AllowedToday == true) ||
            current.Kind != candidate.Kind || current.LocationId != candidate.LocationId ||
            current.TileX != candidate.TileX || current.TileY != candidate.TileY ||
            current.AllowedNow != candidate.AllowedNow || current.SlotIndex != candidate.SlotIndex ||
            current.ShopId != candidate.ShopId || current.UnitPrice != candidate.UnitPrice ||
            current.QualifiedItemId != candidate.QualifiedItemId || current.Quantity != candidate.Quantity ||
            current.Parameters.Any(parameter =>
                !TryReadUniqueParameter(candidate, parameter.Name, out var value) ||
                value != parameter.Value))
            return false;
        rejectionReason = string.Empty;
        return true;
    }
}
