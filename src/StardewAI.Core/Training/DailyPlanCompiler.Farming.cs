using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;

namespace StardewAI.Core.Training
{
    public sealed partial class DailyPlanCompiler
    {
        private static IEnumerable<SmallModelPlanStep> WaterCropTileSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            return new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "water_crop", 0),
                    Kind = "water_crop",
                    TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "crop_needs_watering=true" },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[] { "target_crop_tile_from_transparent_farm_state" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = Array.Empty<SmallModelActionParameter>()
                }
            };
        }

        private static IEnumerable<SmallModelPlanStep> TillSoilTileSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
                return Array.Empty<SmallModelPlanStep>();

            return new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "till_soil", 0),
                    Kind = "till_soil",
                    TargetLocation = candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[]
                    {
                        "candidate_id:" + candidate.CandidateId,
                        "native_diggable_target=true"
                    },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[]
                    {
                        "target_tile_from_fresh_transparent_state",
                        "native_hoe_lifecycle_only"
                    },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = candidate.Parameters
                }
            };
        }

        private static IEnumerable<SmallModelPlanStep> ApplyFertilizerTileSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue ||
                string.IsNullOrWhiteSpace(candidate.QualifiedItemId) || !candidate.SlotIndex.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            return new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "apply_fertilizer", 0),
                    Kind = "apply_fertilizer",
                    TargetLocation = candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "hard_rule_allows_application=true" },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[] { "exact_live_HoeDirt_CheckApplyFertilizerRules", "single_tile_single_item_slice" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = new[]
                    {
                        Parameter("item_id", candidate.ItemId),
                        Parameter("qualified_item_id", candidate.QualifiedItemId),
                        Parameter("slot_index", candidate.SlotIndex.Value.ToString())
                    }.Concat(AdjacentItemRoute(candidate)).ToArray()
                }
            };
        }

        private static IEnumerable<SmallModelActionParameter> AdjacentItemRoute(PolicyEventCandidatePrediction candidate) =>
            candidate.Parameters.Where(p => p.Name is "stand_tile_x" or "stand_tile_y" or "max_movement_tiles");

        private static IEnumerable<SmallModelPlanStep> HarvestCropTileSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var harvestItemId = ParseValue(candidate.ExpectedEffect, "harvest_item_id=");
            var harvestMethod = ParseValue(candidate.ExpectedEffect, "harvest_method=");
            var parameters = candidate.Parameters
                .Where(parameter => parameter.Name.StartsWith("quest_", StringComparison.Ordinal))
                .ToList();
            if (!string.IsNullOrWhiteSpace(harvestItemId))
            {
                parameters.Add(Parameter("harvest_item_id", harvestItemId));
            }
            if (!string.IsNullOrWhiteSpace(harvestMethod))
            {
                parameters.Add(Parameter("harvest_method", harvestMethod));
            }
            AddExpectedEffectParameter(parameters, candidate.ExpectedEffect, "harvest_item_qualified_id");
            AddExpectedEffectParameter(parameters, candidate.ExpectedEffect, "harvest_item_projection_status");
            AddExpectedEffectParameter(parameters, candidate.ExpectedEffect, "forage_crop");
            AddExpectedEffectParameter(parameters, candidate.ExpectedEffect, "forage_crop_id");
            AddSkillExperienceParameters(parameters, candidate.ExpectedEffect);

            return new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "harvest_crop", 0),
                    Kind = "harvest_crop",
                    TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "farm.crops.ready_for_harvest=true" },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[] { "target_crop_tile_from_transparent_farm_state", "runtime_verified_single_tile_harvest" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = parameters.ToArray()
                }
            };
        }

        private static IEnumerable<SmallModelPlanStep> HarvestGiantCropTileSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var giantCropId = ParseValue(candidate.ExpectedEffect, "giant_crop_id=");
            var parameters = candidate.Parameters.ToList();
            if (!string.IsNullOrWhiteSpace(giantCropId) &&
                !parameters.Any(parameter => parameter.Name == "giant_crop_id"))
            {
                parameters.Add(Parameter("giant_crop_id", giantCropId));
            }
            if (!parameters.Any(parameter => parameter.Name == "required_tool_kind"))
            {
                parameters.Add(Parameter("required_tool_kind", "axe"));
            }
            AddSkillExperienceParameters(parameters, candidate.ExpectedEffect);

            return new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "harvest_giant_crop", 0),
                    Kind = "harvest_giant_crop",
                    TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "current_location.resource_clumps.is_giant_crop=true" },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[] { "target_giant_crop_from_transparent_resource_clumps", "runtime_verified_multi_hit_axe_harvest" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = parameters.ToArray()
                }
            };
        }

        private static void AddSkillExperienceParameters(List<SmallModelActionParameter> parameters, string expectedEffect)
        {
            var names = new[]
            {
                "skill_experience_skill_id",
                "skill_experience_on_success_min",
                "skill_experience_on_success_max",
                "skill_experience_condition",
                "skill_experience_projection_status"
            };
            foreach (var name in names)
            {
                var value = ParseValue(expectedEffect, name + "=");
                if (!string.IsNullOrWhiteSpace(value))
                {
                    parameters.Add(Parameter(name, value));
                }
            }
        }

        private static void AddExpectedEffectParameter(
            ICollection<SmallModelActionParameter> parameters,
            string expectedEffect,
            string name)
        {
            var value = ParseValue(expectedEffect, name + "=");
            if (!string.IsNullOrWhiteSpace(value) &&
                !parameters.Any(parameter => parameter.Name == name))
            {
                parameters.Add(Parameter(name, value));
            }
        }

        private static IEnumerable<SmallModelPlanStep> PickupDebrisItemSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var debrisIndex = ParseValue(candidate.ExpectedEffect, "debris_index=");
            var qualifiedItemId = !string.IsNullOrWhiteSpace(candidate.QualifiedItemId)
                ? candidate.QualifiedItemId
                : ParseValue(candidate.ExpectedEffect, "qualified_item_id=");
            var itemId = !string.IsNullOrWhiteSpace(candidate.ItemId)
                ? candidate.ItemId
                : ParseValue(candidate.ExpectedEffect, "item_id=");
            var parameters = new List<SmallModelActionParameter>();
            if (!string.IsNullOrWhiteSpace(debrisIndex))
            {
                parameters.Add(Parameter("debris_index", debrisIndex));
            }
            if (!string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                parameters.Add(Parameter("qualified_item_id", qualifiedItemId));
            }
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                parameters.Add(Parameter("item_id", itemId));
            }
            var parameterNames = new HashSet<string>(
                parameters.Select(parameter => parameter.Name),
                StringComparer.Ordinal);
            parameters.AddRange(candidate.Parameters.Where(parameter =>
                parameterNames.Add(parameter.Name)));

            var steps = new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "move_to_debris", 0),
                    Kind = "move_to_tile",
                    TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId },
                    ExpectedEffects = new[] { "player.tile=" + candidate.TileX.Value + "," + candidate.TileY.Value },
                    SafetyConstraints = new[] { "collision_checked_by_action_queue_compiler" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" }
                },
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "pickup_debris", 1),
                    Kind = "pickup_debris",
                    TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = 1,
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "current_location.debris.target_exists=true", "player.inventory_can_accept=true" },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[] { "target_debris_from_transparent_current_location_state", "runtime_verified_debris_collect" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = parameters.ToArray()
                }
            };
            // This pickup owns the walk. A separate move can magnetize the target
            // (and its neighbours) before the index-bound command even starts.
            if (candidate.OptionId != "executor.pickup_debris" ||
                !parameters.Any(p => p.Name == OptionRegistry.CandidateOptionAvailabilityEvaluator.DropReviewState))
                return steps;
            var pickup = steps[1];
            pickup.StepId = StepId(candidate, "pickup_debris", 0);
            pickup.EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks);
            pickup.Parameters = parameters.Where(p => p.Name is not ("target_location" or "target_tile_x" or "target_tile_y")).ToArray();
            return new[] { pickup };
        }

    }
}
