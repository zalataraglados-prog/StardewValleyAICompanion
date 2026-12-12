using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    private static bool ChangesCrabPotPlan(PolicyEventCandidatePrediction candidate) =>
        candidate.OptionId == CrabPotSupplyIdentity.OptionId &&
        (candidate.Kind == "place_crab_pot" ||
         candidate.Kind == "route_connector_tile" &&
         CandidateParameter(candidate, "continuation.crab_pot_route_purpose") is
             "place_for_missing_species" or "service_existing_crab_pot");

    private static IEnumerable<SmallModelPlanStep> CollectCrabPotSteps(PolicyEventCandidatePrediction candidate)
    {
        var stand = ParseCoordinate(candidate.ExpectedEffect, "crab_pot_stand_tile=");
        if (!candidate.TileX.HasValue || !candidate.TileY.HasValue || !stand.HasValue ||
            string.IsNullOrWhiteSpace(candidate.QualifiedItemId))
        {
            return Array.Empty<SmallModelPlanStep>();
        }

        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "collect_crab_pot", 0),
                Kind = "collect_crab_pot",
                TargetLocation = candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "crab_pot_projection_still_matches=true" },
                ExpectedEffects = new[] { candidate.ExpectedEffect },
                SafetyConstraints = new[] { "native_checkAction_only", "transparent_adjacent_stand_tile", "no_direct_crab_pot_or_inventory_mutation" },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
                    .Concat(new[]
                    {
                        Parameter("stand_tile_x", stand.Value.X.ToString()),
                        Parameter("stand_tile_y", stand.Value.Y.ToString())
                    })
                    .GroupBy(parameter => parameter.Name, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToArray()
            }
        };
    }

    private static IEnumerable<SmallModelPlanStep> LoadCrabPotBaitSteps(
        PolicyEventCandidatePrediction candidate)
    {
        if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            return Array.Empty<SmallModelPlanStep>();

        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "load_crab_pot_bait", 0),
                Kind = "load_crab_pot_bait",
                TargetLocation = candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                Preconditions = new[]
                {
                    "candidate_id:" + candidate.CandidateId,
                    "native_bait_probe_and_production_domain_still_match=true"
                },
                ExpectedEffects = new[] { candidate.ExpectedEffect },
                SafetyConstraints = new[]
                {
                    "native_checkAction_and_performObjectDropInAction_only",
                    "no_direct_crab_pot_bait_or_inventory_mutation"
                },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
            }
        };
    }

    private static IEnumerable<SmallModelPlanStep> PlaceCrabPotSteps(
        PolicyEventCandidatePrediction candidate)
    {
        if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            return Array.Empty<SmallModelPlanStep>();

        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "place_crab_pot", 0),
                Kind = "place_crab_pot",
                TargetLocation = candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                Preconditions = new[]
                {
                    "candidate_id:" + candidate.CandidateId,
                    "native_water_tile_and_production_signature_still_match=true"
                },
                ExpectedEffects = new[] { candidate.ExpectedEffect },
                SafetyConstraints = new[]
                {
                    "existing_executor_place_crab_pot_only",
                    "no_direct_object_or_inventory_mutation"
                },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
            }
        };
    }

    private static IEnumerable<SmallModelPlanStep> CraftCrabPotSteps(
        PolicyEventCandidatePrediction candidate)
    {
        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "craft_crab_pot", 0),
                Kind = "craft_crab_pot",
                TargetLocation = candidate.LocationId,
                EstimatedMinutes = 1,
                Preconditions = new[]
                {
                    "candidate_id:" + candidate.CandidateId,
                    "master_angler_crab_pot_capacity_deficit_rebound=true",
                    "learned_crab_pot_recipe_and_material_plan_rebound=true",
                    "menus.active_menu.is_open=false"
                },
                ExpectedEffects = new[] { candidate.ExpectedEffect },
                SafetyConstraints = new[]
                {
                    "native_CraftingPage_click_only",
                    "workbench_source_requires_native_MultipleMutexRequest",
                    "no_direct_inventory_or_progress_mutation",
                    "runtime_verify_exact_material_and_output_delta"
                },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
            }
        };
    }
}
