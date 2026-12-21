using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // A completed transfer leaves the actor at its stand. Keep the second
    // transfer and its own budget/identity, not a second walk to that same tile.
    private static bool SharesTransferStand(SmallModelPlanStep? previous, SmallModelPlanStep[] steps)
    {
        if (previous is not { Kind: "transfer_material" } ||
            steps is not [{ Kind: "move_to_tile" } walk, { Kind: "transfer_material" } next] ||
            previous.TargetLocation != next.TargetLocation || walk.TargetLocation != next.TargetLocation ||
            previous.TargetTileX != next.TargetTileX || previous.TargetTileY != next.TargetTileY)
            return false;
        static string? Value(SmallModelPlanStep step, string name) =>
            step.Parameters.FirstOrDefault(p => p.Name == name)?.Value;
        return walk.TargetTileX.HasValue && walk.TargetTileY.HasValue &&
            Value(previous, "stand_tile_x") == walk.TargetTileX.Value.ToString() &&
            Value(previous, "stand_tile_y") == walk.TargetTileY.Value.ToString() &&
            Value(previous, "source_node_id") == Value(next, "source_node_id") &&
            Value(previous, "destination_node_id") == Value(next, "destination_node_id") &&
            !previous.Parameters.Concat(next.Parameters).Any(p =>
                CropSaleStockMaterialTransferBinding.IsControlParameter(p.Name) ||
                p.Name == PreparedMaterialTransferContract.BindingParameter);
    }

    private static IEnumerable<SmallModelPlanStep> TransferInventoryItemSteps(
        PolicyEventCandidatePrediction candidate)
    {
        var standX = CandidateInt(candidate, "stand_tile_x");
        var standY = CandidateInt(candidate, "stand_tile_y");
        var targetX = CandidateInt(candidate, "target_tile_x");
        var targetY = CandidateInt(candidate, "target_tile_y");
        foreach (var name in MaterialTransferIntentBinder.RequiredParameterNames)
        {
            if (string.IsNullOrWhiteSpace(CandidateParameter(candidate, name)))
            {
                return Array.Empty<SmallModelPlanStep>();
            }
        }
        if (!standX.HasValue || !standY.HasValue ||
            !targetX.HasValue || !targetY.HasValue)
        {
            return Array.Empty<SmallModelPlanStep>();
        }

        var locationId = string.IsNullOrWhiteSpace(candidate.LocationId)
            ? CandidateParameter(candidate, "location_id")
            : candidate.LocationId;
        if (string.IsNullOrWhiteSpace(locationId))
        {
            return Array.Empty<SmallModelPlanStep>();
        }

        var transferParameters = new List<SmallModelActionParameter>();
        foreach (var name in MaterialTransferIntentBinder.RequiredParameterNames)
        {
            transferParameters.Add(Parameter(name, CandidateParameter(candidate, name)));
        }
        transferParameters.Add(Parameter("stand_tile_x", standX.Value.ToString()));
        transferParameters.Add(Parameter("stand_tile_y", standY.Value.ToString()));
        // Carry conflicts too: fresh compilation must reject them rather than sanitize the request.
        if (candidate.Parameters.Any(row => CropSaleStockMaterialTransferBinding.IsControlParameter(row.Name)))
            transferParameters.AddRange(candidate.Parameters.Where(row =>
                CropSaleStockMaterialTransferBinding.IsControlParameter(row.Name) ||
                CropSaleStockMaterialTransferBinding.IsForeignControlParameter(row.Name) ||
                row.Name == PreparedMaterialTransferContract.BindingParameter).Select(row => Parameter(row.Name, row.Value)));
        var quantity = CandidateInt(candidate, "quantity");
        if (quantity is null or <= 0) return Array.Empty<SmallModelPlanStep>();
        var interactionTicks = MaterialTransferBudgetPolicy.InteractionTicks(quantity.Value);
        var movementTicks = Math.Max(0, candidate.EstimatedTicks - interactionTicks);

        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "move_to_transfer_chest", 0),
                Kind = "move_to_tile",
                TargetLocation = locationId,
                TargetTileX = standX,
                TargetTileY = standY,
                EstimatedMinutes = movementTicks == 0 ? 0 : TicksToMinutes(movementTicks),
                Preconditions = new[] { "candidate_id:" + candidate.CandidateId },
                ExpectedEffects = new[] { "player.tile=" + standX + "," + standY },
                SafetyConstraints = new[] { "collision_checked_by_action_queue_compiler" },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" }
            },
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "transfer_inventory_item", 1),
                Kind = "transfer_material",
                TargetLocation = locationId,
                TargetTileX = targetX,
                TargetTileY = targetY,
                EstimatedMinutes = TicksToMinutes(interactionTicks),
                Preconditions = new[]
                {
                    "candidate_id:" + candidate.CandidateId,
                    "material_transfer_projection_status=projected",
                    "player_adjacent_to_transfer_chest=true"
                },
                ExpectedEffects = new[] { candidate.ExpectedEffect },
                SafetyConstraints = new[]
                {
                    "intent_from_explicit_candidate_parameters",
                    "projection_recomputed_by_action_queue_compiler",
                    "native_chest_menu_transfer_only",
                    "no_direct_inventory_mutation"
                },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = transferParameters.ToArray()
            }
        };
    }
}
