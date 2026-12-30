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
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution
{
    public sealed partial class ActionQueueCompiler
    {
        private static CompiledActionStep[] CompileSelectSafeItemSlotStep(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            var safeSlot = ReadIntParameter(action, "safe_slot_index") ?? SafeSlotIndex(snapshot);
            if (!safeSlot.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step("select_safe_item_slot", safeSlot.Value.ToString(), "player.current_tool_index=" + safeSlot.Value + ";player.active_object_qualified_id=null", 10)
            };
        }

        private static CompiledActionStep[] CompileMoveToTileStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var location = ReadParameter(action, "target_location") ?? "current_location";
            var estimatedTicks = Math.Max(1, ReadIntParameter(action, "estimated_minutes") ?? 1) * 60;
            return new[]
            {
                Step("move_to_tile", location + "(" + x.Value + "," + y.Value + ")", "player_reaches_target_tile_or_blocked", estimatedTicks)
            };
        }

        private static CompiledActionStep[] CompileClearObstacleStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var maxSwings = Math.Clamp(ReadIntParameter(action, "max_tool_swings") ?? 8, 1, 64);
            var completionMode = ReadParameter(action, "clear_completion_mode");
            var expectedEffect = string.Equals(completionMode, "tree_moss_removed", StringComparison.Ordinal)
                ? "current_location.terrain_features[" + x.Value + "," + y.Value + "].has_moss=false;tree_present=true"
                : string.Equals(completionMode, "wild_tree_removed", StringComparison.Ordinal)
                    ? "current_location.terrain_features[" + x.Value + "," + y.Value + "].present=false;native_tree_fall_settled=true"
                : "current_location.obstacle[" + x.Value + "," + y.Value + "]=clear_or_blocked";
            return new[]
            {
                Step(
                    "clear_obstacle",
                    "current_location(" + x.Value + "," + y.Value + ")",
                    expectedEffect,
                    maxSwings * 60)
            };
        }

        private static CompiledActionStep[] CompileFarmResourceClumpStep(SmallModelAction action)
        {
            var anchorX = ReadIntParameter(action, "resource_clump_tile_x");
            var anchorY = ReadIntParameter(action, "resource_clump_tile_y");
            var maximumSwings = ReadIntParameter(action, "max_tool_swings");
            if (!anchorX.HasValue || !anchorY.HasValue || !maximumSwings.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "break_resource_clump",
                    "Farm(" + anchorX.Value + "," + anchorY.Value + ")",
                    "farm.resource_clumps[" + anchorX.Value + "," + anchorY.Value + "].present=false_or_blocked",
                    Math.Clamp(maximumSwings.Value, 1, 64) * 60)
            };
        }

        private static CompiledActionStep[] CompileCurrentLocationResourceClumpStep(SmallModelAction action)
        {
            var anchorX = ReadIntParameter(action, "resource_clump_tile_x");
            var anchorY = ReadIntParameter(action, "resource_clump_tile_y");
            var maximumSwings = ReadIntParameter(action, "max_tool_swings");
            if (!anchorX.HasValue || !anchorY.HasValue || !maximumSwings.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "break_resource_clump",
                    (ReadParameter(action, "target_location") ?? "current_location") + "(" + anchorX.Value + "," + anchorY.Value + ")",
                    "current_location.resource_clumps[" + anchorX.Value + "," + anchorY.Value + "].present=false_or_blocked",
                    Math.Clamp(maximumSwings.Value, 1, 64) * 60)
            };
        }

        private static CompiledActionStep[] CompileTillSoilStep(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var targetLocation = ReadParameter(action, "target_location") ??
                "Farm";
            var isMineBuriedItem = string.Equals(
                ReadParameter(action, "mining_step_kind"),
                MiningFloorStepKinds.DigBuriedItem,
                StringComparison.Ordinal);
            var expectedEffect = "current_location.terrain_features[" +
                x.Value + "," + y.Value + "].type=HoeDirt;native_tool=Hoe" +
                (isMineBuriedItem
                    ? ";MineShaft.checkForBuriedItem_invoked=true;outcome_not_guaranteed=true"
                    : string.Empty);
            return new[]
            {
                Step(
                    "till_soil",
                    targetLocation + "(" + x.Value + "," + y.Value + ")",
                    expectedEffect,
                    EstimateToolActionTicks(snapshot, x.Value, y.Value))
            };
        }

        private static CompiledActionStep[] CompilePlantSeedStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var seedId = ReadParameter(action, "seed_id") ?? ReadParameter(action, "shop_item_id") ?? string.Empty;
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(seedId))
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "plant_seed",
                    "current_location(" + x.Value + "," + y.Value + "):" + seedId,
                    "current_location.planting_context[" + x.Value + "," + y.Value + "].has_crop=true;player.seed_inventory[" + seedId + "].stack_decreases",
                    CropMaintenanceBudgetPolicy.PlantTicksPerTile)
            };
        }

        private static CompiledActionStep[] CompileHarvestCropStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var harvestMethod = ReadParameter(action, "harvest_method") ?? "unknown";
            var location = ReadParameter(action, "target_location") ?? "current_location";
            return new[]
            {
                Step(
                    "harvest_crop",
                    location + "(" + x.Value + "," + y.Value + "):" + harvestMethod,
                    "current_location.crops[" + x.Value + "," + y.Value + "].ready_for_harvest=false_or_blocked",
                    CropHarvestBudgetPolicy.HarvestTicksPerCrop)
            };
        }

        private static CompiledActionStep[] CompileHarvestGiantCropStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var maxSwings = Math.Clamp(ReadIntParameter(action, "max_tool_swings") ?? 16, 1, 64);
            var location = ReadParameter(action, "target_location") ?? "current_location";
            return new[]
            {
                Step(
                    "harvest_giant_crop",
                    location + "(" + x.Value + "," + y.Value + "):axe",
                    "current_location.resource_clumps[" + x.Value + "," + y.Value + "].is_giant_crop=false_or_blocked",
                    maxSwings * 60)
            };
        }

        internal static string IndexedDebrisTarget(string location, int x, int y, int index) =>
            $"{location}({x},{y}):debris_index={index}";

        private static CompiledActionStep[] CompilePickupDebrisStep(
            SmallModelAction action,
            SnapshotEnvelope snapshot)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var debrisIndex = ReadIntParameter(action, "debris_index");
            var qualifiedItemId = ReadParameter(action, "qualified_item_id") ?? string.Empty;
            var targetLocation = ReadParameter(action, "target_location");
            if (string.IsNullOrWhiteSpace(targetLocation))
            {
                targetLocation = ReadStateFieldString(snapshot, "player", "location_id");
            }
            if (string.IsNullOrWhiteSpace(targetLocation))
            {
                targetLocation = "current_location";
            }
            var ticks = 30;
            if (ReadParameter(action, CandidateOptionAvailabilityEvaluator.DropReviewState) is { } source)
            {
                if (source != snapshot.StateHash || debrisIndex is not >= 0 ||
                    CandidateOptionAvailabilityEvaluator.ReviewedDropTicks(
                        snapshot, debrisIndex.Value, x.Value, y.Value, qualifiedItemId,
                        ReadParameter(action, CandidateOptionAvailabilityEvaluator.DropReviewHome)) is not int measured)
                    return Array.Empty<CompiledActionStep>();
                ticks = measured;
            }
            return new[]
            {
                Step(
                    "pickup_debris",
                    debrisIndex.HasValue ? IndexedDebrisTarget(targetLocation, x.Value, y.Value, debrisIndex.Value)
                        : $"{targetLocation}({x.Value},{y.Value}):{qualifiedItemId}",
                    "current_location.debris[" + (debrisIndex.HasValue ? debrisIndex.Value.ToString() : x.Value + "," + y.Value) + "].chunk_count_decreases_or_removed=true;player.inventory.updated",
                    ticks)
            };
        }

        private static CompiledActionStep[] CompileWaterCropStep(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var location = ReadParameter(action, "target_location") ??
                ReadStateFieldString(snapshot, "player", "location_id");
            return new[]
            {
                Step(
                    "water_crop",
                    location + "(" + x.Value + "," + y.Value + ")",
                    "current_location.crops[" + x.Value + "," + y.Value + "].needs_watering=false;native_tool=WateringCan",
                    EstimateToolActionTicks(snapshot, x.Value, y.Value))
            };
        }

        private static CompiledActionStep[] CompileApplyFertilizerStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var qualifiedItemId = ReadParameter(action, "qualified_item_id");
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "apply_fertilizer",
                    (ReadParameter(action, "target_location") ?? "current_location") + "(" + x.Value + "," + y.Value + "):" + qualifiedItemId,
                    "current_location.planting_context[" + x.Value + "," + y.Value + "].fertilizer_id=" + qualifiedItemId,
                    60)
            };
        }

        private static CompiledActionStep[] CompileApplyTreeTreatmentStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var qualifiedItemId = ReadParameter(action, "qualified_item_id");
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "apply_tree_treatment",
                    (ReadParameter(action, "target_location") ?? "current_location") + "(" + x.Value + "," + y.Value + "):" + qualifiedItemId,
                    "current_location.terrain_features[" + x.Value + "," + y.Value + "].has_moss=false;current_location.terrain_features[" + x.Value + "," + y.Value + "].stop_growing_moss=true;player.inventory[" + (ReadIntParameter(action, "slot_index")?.ToString() ?? "unknown") + "].stack_decreases=1",
                    60)
            };
        }

        private static CompiledActionStep[] CompileCollectSpawnedObjectStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var qualifiedItemId = ReadParameter(action, "qualified_item_id");
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                return Array.Empty<CompiledActionStep>();
            }
            var estimatedTicks = Math.Max(1, ReadIntParameter(action, "estimated_minutes") ?? 2) * 60;

            return new[]
            {
                Step(
                    "collect_spawned_object",
                    "current_location(" + x.Value + "," + y.Value + "):" + qualifiedItemId,
                    "current_location.objects[" + x.Value + "," + y.Value + "].present=false_or_blocked",
                    estimatedTicks)
            };
        }

        private static CompiledActionStep[] CompileHarvestGingerStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var estimatedTicks = Math.Max(1, ReadIntParameter(action, "estimated_minutes") ?? 2) * 60;
            return new[]
            {
                Step(
                    "harvest_ginger",
                    "current_location(" + x.Value + "," + y.Value + "):native_hoe",
                    "current_location.terrain_features[" + x.Value + "," + y.Value + "].crop=none;current_location.debris[(O)829].count_increases=1;player.skills.foraging.experience_delta=7",
                    estimatedTicks)
            };
        }

        private static CompiledActionStep[] CompileHarvestBushStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var itemId = ReadParameter(action, "qualified_item_id");
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(itemId))
            {
                return Array.Empty<CompiledActionStep>();
            }

            var estimatedTicks = Math.Max(1, ReadIntParameter(action, "estimated_minutes") ?? 1) * 60;
            return new[]
            {
                Step(
                    "harvest_bush",
                    "current_location(" + x.Value + "," + y.Value + "):native_bush_shake",
                    "current_location.large_terrain_features[" + x.Value + "," + y.Value + "].tile_sheet_offset=0;output=" + itemId,
                    estimatedTicks)
            };
        }

        private static CompiledActionStep[] CompileClaimMineRewardChestStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "claim_mine_reward_chest",
                    "mining.reward_chests[" + x.Value + "," + y.Value + "]:native_single_open",
                    "mining.reward_chests[" + x.Value + "," + y.Value + "].removed=true;player.inventory_or_stardrop_progress.updated;player.skills.luck.experience.unchanged",
                    Math.Max(120, (ReadIntParameter(action, "estimated_minutes") ?? 2) * 60))
            };
        }

        private static CompiledActionStep[] CompileCollectAnimalProductStep(SmallModelAction action)
        {
            var animalId = ReadParameter(action, "target_runtime_identity");
            var tool = ReadParameter(action, "required_tool_kind");
            var output = ReadParameter(action, "qualified_item_id");
            if (string.IsNullOrWhiteSpace(animalId) || string.IsNullOrWhiteSpace(tool) || string.IsNullOrWhiteSpace(output))
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "collect_animal_product",
                    "animal:" + animalId + ":" + tool,
                    "farm.animals[" + animalId + "].current_produce=null;player.inventory[" + output + "].stack_increases;player.skills.farming.experience_increases",
                    120)
            };
        }

        private static CompiledActionStep[] CompilePanOreSpotStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(ReadParameter(action, "expected_output_items_json")))
            {
                return Array.Empty<CompiledActionStep>();
            }
            return new[]
            {
                Step(
                    "pan_ore_spot",
                    "current_location(" + x.Value + "," + y.Value + "):Pan",
                    "current_location.panning.ore_pan_point_consumed=true;player.inventory.updated;player.stats.TimesPanned.increases;player.skills.mining.experience.increases;player.skills.foraging.experience.increases",
                    180)
            };
        }

        private static CompiledActionStep[] CompileCollectMachineOutputStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var qualifiedItemId = ReadParameter(action, "qualified_item_id") ?? string.Empty;
            var locationId = ReadParameter(action, "machine_location_id") ?? ReadParameter(action, "target_location") ?? string.Empty;
            var expectedEffect = "farm.machines[" + locationId + ":" + x.Value + "," + y.Value + "].held_item=null;player.inventory.updated";
            expectedEffect += OptionalEffect(action, "qualified_item_id");
            expectedEffect += OptionalEffect(action, "item_id");
            expectedEffect += OptionalEffect(action, "output_stack");
            expectedEffect += OptionalEffect(action, "output_sale_price");
            expectedEffect += OptionalEffect(action, "output_total_value");
            expectedEffect += OptionalEffect(action, "machine_value_basis");
            return new[]
            {
                Step(
                    "collect_machine_output",
                    locationId + "(" + x.Value + "," + y.Value + "):" + qualifiedItemId,
                    expectedEffect,
                    MachineInteractionBudgetPolicy.CollectOutputTicks)
            };
        }

        private static CompiledActionStep[] CompileCollectCrabPotStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var outputId = ReadParameter(action, "qualified_item_id");
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(outputId))
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "collect_crab_pot",
                    "current_location(" + x.Value + "," + y.Value + "):" + outputId,
                    "current_location.objects[" + x.Value + "," + y.Value + "].crab_pot_ready_for_harvest=false;player.inventory.updated;player.skills.fishing.experience_increases",
                    Math.Max(30, (ReadIntParameter(action, "estimated_minutes") ?? 2) * 60))
            };
        }

        private static CompiledActionStep[] CompileCollectFishPondOutputStep(SmallModelAction action)
        {
            return CompileFishPondStep(action, "collect_fish_pond_output", "fish_pond.output=null;player.inventory.updated;player.skills.fishing.experience_increases");
        }

        private static CompiledActionStep[] CompileCompleteFishPondRequestStep(SmallModelAction action)
        {
            return CompileFishPondStep(action, "complete_fish_pond_request", "fish_pond.has_completed_request=true;fish_pond.population_gate_increases;player.inventory.updated;player.skills.fishing.experience_increases");
        }

        private static CompiledActionStep[] CompileFishPondStep(SmallModelAction action, string primitive, string effect)
        {
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            var buildingX = ReadIntParameter(action, "building_tile_x");
            var buildingY = ReadIntParameter(action, "building_tile_y");
            if (!targetX.HasValue || !targetY.HasValue || !buildingX.HasValue || !buildingY.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }
            return new[]
            {
                Step(
                    primitive,
                    "FarmPond(" + buildingX.Value + "," + buildingY.Value + "):target(" + targetX.Value + "," + targetY.Value + ")",
                    effect,
                    Math.Max(30, (ReadIntParameter(action, "estimated_minutes") ?? 2) * 60))
            };
        }

        private static CompiledActionStep[] CompileLoadMachineInputStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var inputSlot = ReadIntParameter(action, "input_slot_index");
            if (!x.HasValue || !y.HasValue || !inputSlot.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            var qualifiedItemId = ReadParameter(action, "qualified_item_id") ?? string.Empty;
            var locationId = ReadParameter(action, "machine_location_id") ?? ReadParameter(action, "target_location") ?? string.Empty;
            var expectedEffect = "farm.machines[" + locationId + ":" + x.Value + "," + y.Value + "].minutes_until_ready>0_or_ready=true;player.inventory[" + inputSlot.Value + "].stack_decreases";
            expectedEffect += OptionalEffect(action, "input_slot_index");
            expectedEffect += OptionalEffect(action, "qualified_item_id");
            expectedEffect += OptionalEffect(action, "item_id");
            expectedEffect += OptionalEffect(action, "input_stack_available");
            expectedEffect += OptionalEffect(action, "machine_input_required_count");
            expectedEffect += OptionalEffect(action, "input_sale_price");
            expectedEffect += OptionalEffect(action, "machine_input_opportunity_cost");
            expectedEffect += OptionalEffect(action, "predicted_output_qualified_item_id");
            expectedEffect += OptionalEffect(action, "predicted_output_item_id");
            expectedEffect += OptionalEffect(action, "predicted_output_context_tags_json");
            expectedEffect += OptionalEffect(action, "predicted_output_additional_consumed_item_count");
            expectedEffect += OptionalEffect(action, "predicted_output_stack");
            expectedEffect += OptionalEffect(action, "predicted_output_sale_price");
            expectedEffect += OptionalEffect(action, "predicted_output_total_value");
            expectedEffect += OptionalEffect(action, "predicted_output_net_value");
            expectedEffect += OptionalEffect(action, "machine_additional_consumed_total_value");
            expectedEffect += OptionalEffect(action, "machine_additional_consumed_items");
            expectedEffect += OptionalEffect(action, "machine_additional_consumed_available");
            expectedEffect += OptionalEffect(action, "predicted_minutes_until_ready");
            expectedEffect += OptionalEffect(action, "predicted_days_until_ready");
            expectedEffect += OptionalEffect(action, "predicted_days_to_next_quality");
            expectedEffect += OptionalEffect(action, "machine_special_prediction_model_id");
            expectedEffect += OptionalEffect(action, "machine_prediction_training_status");
            expectedEffect += OptionalEffect(action, "machine_prediction_training_kind");
            expectedEffect += OptionalEffect(action, "machine_prediction_contract_fingerprint");
            expectedEffect += OptionalEffect(action, "machine_output_distribution_outcome_kind");
            expectedEffect += OptionalEffect(action, "anvil_reforge_utility_status");
            expectedEffect += OptionalEffect(action, "anvil_reforge_utility_metric");
            expectedEffect += OptionalEffect(action, "anvil_reforge_utility_ordering");
            expectedEffect += OptionalEffect(action, "anvil_reforge_current_utility");
            expectedEffect += OptionalEffect(action, "anvil_reforge_expected_utility");
            expectedEffect += OptionalEffect(action, "anvil_reforge_expected_utility_delta");
            expectedEffect += OptionalEffect(action, "anvil_reforge_improvement_probability");
            expectedEffect += OptionalEffect(action, "anvil_reforge_equal_probability");
            expectedEffect += OptionalEffect(action, "anvil_reforge_degradation_probability");
            expectedEffect += OptionalEffect(action, "anvil_reforge_decision_class");
            expectedEffect += OptionalEffect(action, "anvil_reforge_loadout_status");
            expectedEffect += OptionalEffect(action, "anvil_reforge_capability_class");
            expectedEffect += OptionalEffect(action, "anvil_reforge_kill_credit_policy");
            expectedEffect += OptionalEffect(action, "anvil_reforge_loot_policy");
            expectedEffect += OptionalEffect(action, "anvil_reforge_unlocked_slot_count");
            expectedEffect += OptionalEffect(action, "anvil_reforge_occupied_slot_count");
            expectedEffect += OptionalEffect(action, "anvil_reforge_empty_unlocked_slot_count");
            expectedEffect += OptionalEffect(action, "anvil_reforge_same_type_equipped_count");
            expectedEffect += OptionalEffect(action, "anvil_reforge_other_type_equipped_count");
            expectedEffect += OptionalEffect(action, "anvil_reforge_loadout_relation");
            expectedEffect += OptionalEffect(action, "anvil_reforge_goal_demand_status");
            expectedEffect += OptionalEffect(action, "anvil_reforge_goal_family");
            expectedEffect += OptionalEffect(action, "anvil_reforge_goal_capability_affinity");
            expectedEffect += OptionalEffect(action, "anvil_reforge_loadout_adjustment");
            expectedEffect += OptionalEffect(action, "anvil_reforge_effective_demand_score");
            expectedEffect += OptionalEffect(action, "anvil_reforge_goal_demand_reason");
            expectedEffect += OptionalEffect(action, "incubator_hatch_animal_type_id");
            expectedEffect += OptionalEffect(action, "incubator_suggested_hatch_name");
            expectedEffect += OptionalEffect(action, "incubator_unreserved_hatch_slot_count");
            expectedEffect += OptionalEffect(action, "incubator_animal_house_occupant_count");
            expectedEffect += OptionalEffect(action, "incubator_animal_house_occupant_limit");
            expectedEffect += OptionalEffect(action, "incubator_animal_purchase_equivalent_value");
            expectedEffect += OptionalEffect(action, "predicted_initial_quality");
            expectedEffect += OptionalEffect(action, "predicted_final_quality");
            expectedEffect += OptionalEffect(action, "predicted_aging_rate_per_day");
            return new[]
            {
                Step(
                    "load_machine_input",
                    locationId + "(" + x.Value + "," + y.Value + "):slot" + inputSlot.Value + ":" + qualifiedItemId,
                    expectedEffect,
                    MachineInteractionBudgetPolicy.LoadInputTicks)
            };
        }

        private static string OptionalEffect(SmallModelAction action, string parameterName)
        {
            var value = ReadParameter(action, parameterName);
            return string.IsNullOrWhiteSpace(value) ? string.Empty : ";" + parameterName + "=" + value;
        }

        private static CompiledActionStep[] CompileTraverseConnectorStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var targetLocation = ReadParameter(action, "expected_target_location");
            if (!x.HasValue || !y.HasValue || string.IsNullOrWhiteSpace(targetLocation))
            {
                return Array.Empty<CompiledActionStep>();
            }

            var arrivalX = ReadIntParameter(action, "expected_arrival_tile_x");
            var arrivalY = ReadIntParameter(action, "expected_arrival_tile_y");
            var expected = "location=" + targetLocation;
            if (arrivalX.HasValue && arrivalY.HasValue)
            {
                expected += ";player.tile=" + arrivalX.Value + "," + arrivalY.Value;
            }

            var estimatedTicks = Math.Max(1, ReadIntParameter(action, "estimated_minutes") ?? 1) * 60;
            return new[]
            {
                Step("traverse_connector", "current_location(" + x.Value + "," + y.Value + ")", expected, estimatedTicks)
            };
        }

        private static CompiledActionStep[] CompileFaceDirectionStep(SmallModelAction action)
        {
            var direction = ReadIntParameter(action, "direction");
            if (!direction.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step("face_direction", direction.Value.ToString(), "player_facing_direction_changed", 1)
            };
        }

        private static CompiledActionStep[] CompileWaitTicksStep(SmallModelAction action)
        {
            var waitTicks = ReadIntParameter(action, "wait_ticks");
            if (!waitTicks.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step("wait_ticks", waitTicks.Value.ToString(), "ticks_elapsed_without_mutation", waitTicks.Value)
            };
        }

        private static CompiledActionStep[] CompileSleepSteps(SnapshotEnvelope snapshot, SmallModelAction? action = null)
        {
            if (action is not null &&
                string.Equals(
                    ReadParameter(action, "sleep_resume_mode"),
                    Infrastructure.SleepPromptResumeProjection.ResumeMode,
                    StringComparison.Ordinal))
            {
                return Infrastructure.SleepPromptResumeProjection.IsAvailable(
                    snapshot)
                    ? new[]
                    {
                        Step(
                            "confirm_sleep_yes",
                            "menus.sleep_prompt_context",
                            "day_safely_ended",
                            120)
                    }
                    : Array.Empty<CompiledActionStep>();
            }

            if (action is null ? ActiveMenuOpen(snapshot) : ActionSeesActiveMenuOpen(action, snapshot))
            {
                return Array.Empty<CompiledActionStep>();
            }

            var target = SleepTarget(snapshot);
            if (target is null)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step("move_to_bed_adjacent", target.HomeLocation + "(" + target.StandX + "," + target.StandY + ")", "player.tile=" + target.StandX + "," + target.StandY, target.EstimatedTicks),
                Step("step_onto_sleep_touch_tile", target.HomeLocation + "(" + target.BedX + "," + target.BedY + ")", "TouchAction=Sleep;menus.sleep_prompt_context.prompt_open=true", 30),
                Step("confirm_sleep_yes", "menus.sleep_prompt_context", "day_safely_ended", 120)
            };
        }

        private static CompiledActionStep[] CompileInteractStep(SmallModelAction action)
        {
            var x = ReadIntParameter(action, "target_tile_x");
            var y = ReadIntParameter(action, "target_tile_y");
            var expectedActionType = ReadParameter(action, "expected_action_type") ?? "unknown";
            var interactionKind = ReadParameter(action, "interaction_kind");
            if (!x.HasValue || !y.HasValue)
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step(
                    "interact",
                    "current_location(" + x.Value + "," + y.Value + ")",
                    string.Equals(interactionKind, "animal_door", StringComparison.Ordinal)
                        ? "building.animal_door.is_open=true;fresh_snapshot_replan_required=true"
                        : "interact_map_action_" + expectedActionType,
                    30)
            };
        }

        private static CompiledActionStep[] CompileBuyShopItemStep(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            var normalized = BuildBuyShopItemParameters(action, snapshot);
            var qualifiedItemId = normalized.FirstOrDefault(item => item.Name == "qualified_item_id")?.Value ?? string.Empty;
            var quantity = normalized.FirstOrDefault(item => item.Name == "quantity")?.Value ?? "1";
            if (string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step("buy_shop_item", qualifiedItemId + "x" + quantity, "player.inventory_count_increases;player.money_decreases", 20)
            };
        }

        private static CompiledActionStep[] CompileChooseDialogueResponseStep(SmallModelAction action)
        {
            var expectedDialogueKey = ReadParameter(action, "expected_dialogue_key") ?? string.Empty;
            var responseKey = ReadParameter(action, "dialogue_response_key") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(expectedDialogueKey) || string.IsNullOrWhiteSpace(responseKey))
            {
                return Array.Empty<CompiledActionStep>();
            }

            return new[]
            {
                Step("choose_dialogue_response", expectedDialogueKey + ":" + responseKey, "expected_dialogue_response_effect", 20)
            };
        }

    }
}
