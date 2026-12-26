using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;

namespace StardewAI.Core.Training
{
    public sealed partial class DailyPlanCompiler
    {
        private static IEnumerable<SmallModelPlanStep> CollectMachineOutputSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var steps = new List<SmallModelPlanStep>();
            var standTile = ParseCoordinate(candidate.ExpectedEffect, "move_to_adjacent=");
            if (standTile.HasValue)
            {
                steps.Add(new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "move_to_machine_adjacent", 0),
                    Kind = "move_to_tile",
                    TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                    TargetTileX = standTile.Value.X,
                    TargetTileY = standTile.Value.Y,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId },
                    ExpectedEffects = new[] { "player.tile=" + standTile.Value.X + "," + standTile.Value.Y },
                    SafetyConstraints = new[] { "collision_checked_by_action_queue_compiler" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" }
                });
            }

            var parameters = new List<SmallModelActionParameter>();
            parameters.Add(Parameter("machine_location_id", string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId));
            var qualifiedItemId = !string.IsNullOrWhiteSpace(candidate.QualifiedItemId)
                ? candidate.QualifiedItemId
                : ParseValue(candidate.ExpectedEffect, "qualified_item_id=");
            var itemId = !string.IsNullOrWhiteSpace(candidate.ItemId)
                ? candidate.ItemId
                : ParseValue(candidate.ExpectedEffect, "item_id=");
            if (!string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                parameters.Add(Parameter("qualified_item_id", qualifiedItemId));
            }
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                parameters.Add(Parameter("item_id", itemId));
            }
            if (candidate.Quantity > 0)
            {
                parameters.Add(Parameter("quantity", candidate.Quantity.ToString()));
            }
            AddParsedParameter(parameters, candidate.ExpectedEffect, "output_stack");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "output_sale_price");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "output_total_value");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "output_store_price");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_value_basis");
            parameters.Add(Parameter("machine_harvest_experience_raw", CandidateParameter(candidate, "machine_harvest_experience_raw")));
            parameters.Add(Parameter("expected_skill_experience_deltas_json", CandidateParameter(candidate, "expected_skill_experience_deltas_json")));
            parameters.Add(Parameter("expected_mastery_experience_delta", CandidateParameter(candidate, "expected_mastery_experience_delta")));
            parameters.Add(Parameter("skill_experience_projection_status", CandidateParameter(candidate, "skill_experience_projection_status")));
            parameters.Add(Parameter("skill_experience_condition", CandidateParameter(candidate, "skill_experience_condition")));
            foreach (var name in new[] { "skill_experience_skill_id", "skill_experience_on_success_min", "skill_experience_on_success_max" })
            {
                var value = CandidateParameter(candidate, name);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    parameters.Add(Parameter(name, value));
                }
            }
            parameters.AddRange(candidate.Parameters.Where(parameter =>
                parameter.Name.StartsWith("quest_", StringComparison.Ordinal)));

            steps.Add(new SmallModelPlanStep
            {
                StepId = StepId(candidate, "collect_machine_output", 1),
                Kind = "collect_machine_output",
                TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = 1,
                Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "farm.machines.target_ready=true", "player.inventory_can_accept=true" },
                ExpectedEffects = new[] { candidate.ExpectedEffect },
                SafetyConstraints = new[] { "target_machine_from_transparent_farm_state", "runtime_verified_machine_output_collect" },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = parameters.ToArray()
            });

            return steps;
        }

        private static int? MachineInputSlot(PolicyEventCandidatePrediction candidate) =>
            candidate.SlotIndex is >= 0 ? candidate.SlotIndex :
                int.TryParse(ParseValue(candidate.ExpectedEffect, "input_slot_index="), out var index) ? index : null;

        private static int? MachineInputCount(PolicyEventCandidatePrediction candidate)
        {
            var count = CandidateInt(candidate, "machine_input_required_count");
            if (!int.TryParse(ParseValue(candidate.ExpectedEffect, "machine_input_required_count="), out var projected))
                return count;
            // Inconsistent projections cannot be used to authorize a smaller load.
            return count.HasValue && count != projected ? 0 : projected;
        }

        private static IEnumerable<SmallModelPlanStep> LoadMachineInputSteps(PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var steps = new List<SmallModelPlanStep>();
            var standTile = ParseCoordinate(candidate.ExpectedEffect, "move_to_adjacent=");
            if (standTile.HasValue)
            {
                steps.Add(new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "move_to_machine_adjacent", 0),
                    Kind = "move_to_tile",
                    TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                    TargetTileX = standTile.Value.X,
                    TargetTileY = standTile.Value.Y,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId },
                    ExpectedEffects = new[] { "player.tile=" + standTile.Value.X + "," + standTile.Value.Y },
                    SafetyConstraints = new[] { "collision_checked_by_action_queue_compiler" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" }
                });
            }

            var slotIndex = MachineInputSlot(candidate);
            var parameters = new List<SmallModelActionParameter>();
            parameters.Add(Parameter("machine_location_id", string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId));
            if (slotIndex.HasValue)
            {
                parameters.Add(Parameter("input_slot_index", slotIndex.Value.ToString()));
            }

            var qualifiedItemId = !string.IsNullOrWhiteSpace(candidate.QualifiedItemId)
                ? candidate.QualifiedItemId
                : ParseValue(candidate.ExpectedEffect, "qualified_item_id=");
            var itemId = !string.IsNullOrWhiteSpace(candidate.ItemId)
                ? candidate.ItemId
                : ParseValue(candidate.ExpectedEffect, "item_id=");
            if (!string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                parameters.Add(Parameter("qualified_item_id", qualifiedItemId));
            }
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                parameters.Add(Parameter("item_id", itemId));
            }
            if (candidate.Quantity > 0)
            {
                parameters.Add(Parameter("input_stack_available", candidate.Quantity.ToString()));
            }
            AddParsedParameter(parameters, candidate.ExpectedEffect, "input_sale_price");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_input_opportunity_cost");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_input_value_basis");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_output_rule_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_has_output_rule");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_output_prediction_status");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_qualified_item_id");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_item_id");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_context_tags_json");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_additional_consumed_item_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_stack");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_sale_price");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_price_source");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_total_value");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_additional_consumed_total_value");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_additional_consumed_items");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_additional_consumed_available");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_net_value");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_input_store_net_value");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_rule_required_item_id");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_rule_id");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_preserve_type");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_output_preserved_item_id");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_minutes_until_ready");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_days_until_ready");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_days_to_next_quality");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_special_prediction_model_id");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_prediction_training_status");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_prediction_training_kind");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_prediction_contract_fingerprint");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_output_distribution_outcome_kind");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_utility_status");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_utility_metric");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_utility_ordering");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_current_utility");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_expected_utility");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_expected_utility_delta");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_improvement_probability");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_equal_probability");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_degradation_probability");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_decision_class");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_loadout_status");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_capability_class");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_kill_credit_policy");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_loot_policy");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_unlocked_slot_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_occupied_slot_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_empty_unlocked_slot_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_same_type_equipped_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_other_type_equipped_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_loadout_relation");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_goal_demand_status");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_goal_family");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_goal_capability_affinity");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_loadout_adjustment");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_effective_demand_score");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "anvil_reforge_goal_demand_reason");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "incubator_hatch_animal_type_id");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "incubator_suggested_hatch_name");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "incubator_unreserved_hatch_slot_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "incubator_animal_house_occupant_count");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "incubator_animal_house_occupant_limit");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "incubator_animal_purchase_equivalent_value");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_initial_quality");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_final_quality");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "predicted_aging_rate_per_day");
            AddParsedParameter(parameters, candidate.ExpectedEffect, "machine_input_probe_source");
            if (MachineInputCount(candidate) is int required)
                parameters.Add(Parameter("machine_input_required_count", required.ToString()));
            foreach (var name in new[]
            {
                "commitment_ledger_id",
                "commitment_ledger_revision",
                "material_reservation_guard_status",
                "material_reservation_ledger_id",
                "material_reservation_ledger_revision",
                "material_reservation_ids_json"
            })
            {
                AddParsedParameter(parameters, candidate.ExpectedEffect, name);
            }
            foreach (var name in MachineSupportContinuationParameterNames)
            {
                parameters.Add(
                    Parameter(
                        name,
                        CandidateParameter(candidate, name)));
            }
            parameters.AddRange(candidate.Parameters.Where(parameter =>
                parameter.Name.StartsWith("quest_", StringComparison.Ordinal)));

            steps.Add(new SmallModelPlanStep
            {
                StepId = StepId(candidate, "load_machine_input", 1),
                Kind = "load_machine_input",
                TargetLocation = string.IsNullOrWhiteSpace(candidate.LocationId) ? "Farm" : candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = 1,
                Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "farm.machines.target_accepts_input_probe=true", "player.inventory_slot_contains_input=true" },
                ExpectedEffects = new[] { candidate.ExpectedEffect },
                SafetyConstraints = new[] { "target_machine_input_from_transparent_probe", "runtime_verified_machine_input_load" },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = parameters.ToArray()
            });

            return steps;
        }

        private static IEnumerable<SmallModelPlanStep> PlaceMachineItemSteps(
            PolicyEventCandidatePrediction candidate)
        {
            if (!candidate.TileX.HasValue ||
                !candidate.TileY.HasValue ||
                candidate.SlotIndex is null ||
                string.IsNullOrWhiteSpace(candidate.QualifiedItemId))
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var stand = ParseCoordinate(candidate.ExpectedEffect, "move_to_adjacent=");
            if (!stand.HasValue)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var locationId = string.IsNullOrWhiteSpace(candidate.LocationId)
                ? "Farm"
                : candidate.LocationId;
            var parameters = new List<SmallModelActionParameter>
            {
                Parameter("inventory_slot_index", candidate.SlotIndex.Value.ToString()),
                Parameter("qualified_item_id", candidate.QualifiedItemId),
                Parameter("item_id", candidate.ItemId),
                Parameter("location_id", locationId),
                Parameter("stand_tile_x", stand.Value.X.ToString()),
                Parameter("stand_tile_y", stand.Value.Y.ToString())
            };
            foreach (var name in new[]
            {
                "inventory_stack_before",
                "machine_placement_projection_fingerprint",
                "placement_probe_status",
                "native_contract",
                "commitment_ledger_id",
                "commitment_ledger_revision",
                "material_reservation_guard_status",
                "material_reservation_ledger_id",
                "material_reservation_ledger_revision",
                "material_reservation_ids_json",
                "material_reservation_request_priority",
                "material_reservation_request_class",
                "machine_demand_class",
                "priority_task_required",
                "priority_task_sources_json",
                "machine_task_capacity_action_required",
                "goal_support_status",
                "goal_support_kind",
                "goal_support_parent_goal_id",
                "goal_support_evidence_status",
                "goal_support_gross_benefit",
                "goal_support_opportunity_cost",
                "goal_support_net_benefit",
                "goal_support_score",
                "goal_support_reason",
                "relocation_intent_id",
                "relocation_source_state_hash",
                "relocation_original_placement_projection_fingerprint",
                "machine_support_continuation_status",
                "machine_support_continuation_kind",
                "machine_support_intent_id",
                "machine_support_intent_revision",
                "machine_support_intent_stage",
                "machine_support_intent_source_state_hash",
                "machine_support_goal_id",
                "machine_support_demand_class",
                "machine_support_sources_json",
                "machine_support_original_net_benefit",
                "machine_support_current_input_net_benefit",
                "machine_support_continuation_score",
                "machine_support_continuation_reason"
            })
            {
                var value = CandidateParameter(candidate, name);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    parameters.Add(Parameter(name, value));
                }
            }

            return new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "move_to_machine_placement_adjacent", 0),
                    Kind = "move_to_tile",
                    TargetLocation = locationId,
                    TargetTileX = stand.Value.X,
                    TargetTileY = stand.Value.Y,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId },
                    ExpectedEffects = new[] { "player.tile=" + stand.Value.X + "," + stand.Value.Y },
                    SafetyConstraints = new[] { "collision_checked_by_action_queue_compiler" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" }
                },
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "place_machine_item", 1),
                    Kind = "place_machine_item",
                    TargetLocation = locationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = 1,
                    Preconditions = new[]
                    {
                        "candidate_id:" + candidate.CandidateId,
                        "player.inventory_slot_contains_machine=true",
                        "machine_placement_exact_tile_rebound=true"
                    },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[]
                    {
                        "runtime_rechecks_Utility.playerCanPlaceItemHere",
                        "native_placement_callbacks_only"
                    },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = parameters.ToArray()
                }
            };
        }

        private static readonly string[]
            MachineSupportContinuationParameterNames =
            [
                "machine_support_continuation_status",
                "machine_support_continuation_kind",
                "machine_support_intent_id",
                "machine_support_intent_revision",
                "machine_support_intent_stage",
                "machine_support_intent_source_state_hash",
                "machine_support_goal_id",
                "machine_support_demand_class",
                "machine_support_sources_json",
                "machine_support_original_net_benefit",
                "machine_support_current_input_net_benefit",
                "machine_support_continuation_score",
                "machine_support_continuation_reason"
            ];

    }
}
