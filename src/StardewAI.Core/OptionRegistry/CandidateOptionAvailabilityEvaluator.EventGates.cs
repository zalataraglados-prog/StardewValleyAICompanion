using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using StardewAI.Core.Verifier;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private static string[] SocialCandidateGateBlockingReasons(string optionId, EventCandidate[] socialCandidates, bool hasBoundParameters)
        {
            if (optionId != "social.talk_npc" &&
                optionId != "social.gift_npc" &&
                optionId != "social.advance_partnership")
            {
                return Array.Empty<string>();
            }

            if (hasBoundParameters)
            {
                return Array.Empty<string>();
            }

            return EventCandidateAvailabilityReasons(
                socialCandidates,
                "no_social_current_state_candidates",
                "no_available_social_current_state_candidates");
        }

        private static bool IsUnboundSocialCandidate(OptionAvailabilityCandidate candidate)
        {
            return candidate.Parameters.Length == 0 &&
                (candidate.OptionId == "social.talk_npc" ||
                    candidate.OptionId == "social.gift_npc" ||
                    candidate.OptionId == "social.advance_partnership");
        }

        private static bool IsSocialContinuationCandidate(OptionAvailabilityCandidate candidate)
        {
            return (candidate.OptionId == "social.talk_npc" ||
                    candidate.OptionId == "social.gift_npc" ||
                    candidate.OptionId == "social.advance_partnership") &&
                !string.IsNullOrWhiteSpace(ReadParameter(candidate.Parameters, "continuation.npc_name")) &&
                !string.IsNullOrWhiteSpace(ReadParameter(candidate.Parameters, "continuation.target_location"));
        }

        private static bool IsMasterAnglerIntentCandidate(
            OptionAvailabilityCandidate candidate)
        {
            return string.Equals(
                    candidate.OptionId,
                    "fishing.catch_fish",
                    StringComparison.Ordinal) &&
                (HasMasterAnglerIntentParameters(candidate.Parameters) ||
                 MasterAnglerWindowIntentValidator.HasRainTotemSupplyIntent(
                     candidate.Parameters) ||
                 MasterAnglerWindowIntentValidator.HasRainTotemReserveIntent(
                     candidate.Parameters));
        }

        private static string[] EventCandidateGateBlockingReasons(string optionId, EventCandidate[] eventCandidates, bool hasBoundParameters)
        {
            if (optionId == "inventory.transfer_item")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "material_transfer_intent_required",
                    "no_available_material_transfer_candidate");
            }

            if (optionId == "mining.reach_depth")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_mining_reach_depth_candidates",
                    "no_available_mining_reach_depth_candidates");
            }

            if (optionId == "mining.use_elevator")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_mine_elevator_candidates",
                    "no_available_mine_elevator_candidates");
            }

            if (optionId == "mining.acquire_golden_scythe")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_mining_acquire_golden_scythe_candidates",
                    "no_available_mining_acquire_golden_scythe_candidates");
            }

            if (optionId == "mining.obtain_skull_key")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_mining_obtain_skull_key_candidates",
                    "no_available_mining_obtain_skull_key_candidates");
            }

            if (optionId == "mining.claim_reward_chests")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_mine_reward_chest_candidates",
                    "no_available_mine_reward_chest_candidates");
            }

            if (optionId == "volcano.reach_caldera")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_volcano_reach_caldera_candidates",
                    "no_available_volcano_reach_caldera_candidates");
            }

            if (optionId == "recovery.stabilize_day")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_recovery_candidates",
                    "no_available_recovery_candidates");
            }

            if (optionId == "foraging.collect_spawned_objects")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_spawned_object_candidates",
                    "no_available_spawned_object_candidates");
            }

            if (optionId == "foraging.excavate_artifact_spots")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_artifact_spot_candidates",
                    "no_available_artifact_spot_candidates");
            }

            if (optionId == "foraging.harvest_spring_onions")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_spring_onion_harvest_candidates",
                    "no_available_spring_onion_harvest_candidates");
            }

            if (optionId == "foraging.harvest_ginger")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_ginger_harvest_candidates",
                    "no_available_ginger_harvest_candidates");
            }

            if (optionId == "foraging.harvest_bushes")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_bush_harvest_candidates",
                    "no_available_bush_harvest_candidates");
            }

            if (optionId == "foraging.pan_ore_spot")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_active_ore_pan_candidate",
                    "no_available_ore_pan_candidate");
            }

            if (optionId == "fishing.collect_crab_pots")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_crab_pot_candidates",
                    "no_available_crab_pot_candidates");
            }

            if (optionId == "fishing.service_fish_ponds")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_fish_pond_candidates",
                    "no_available_fish_pond_candidates");
            }

            if (optionId == "farm.collect_animal_products")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_animal_product_candidates",
                    "no_available_animal_product_candidates");
            }

            if (optionId == "crafting.cook_recipe")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "explicit_cooking_recipe_count_and_reason_required",
                    "no_available_native_cooking_candidate");
            }

            if (optionId == "housing.renovate")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "explicit_home_renovation_id_region_reason_and_confirmation_required",
                    "no_available_exact_home_renovation_candidate");
            }

            if (optionId == "foraging.harvest_fruit_tree")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_fruit_tree_harvest_candidates",
                    "no_available_fruit_tree_harvest_candidates");
            }

            if (optionId == "recovery.escape_object_trap")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "object_trap_not_observed",
                    "no_safe_object_trap_recovery_candidate");
            }

            if (optionId == "crafting.forge_item")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "explicit_forge_operation_inputs_and_reason_required",
                    "no_available_native_forge_candidate");
            }

            if (optionId == "tailoring.sew_item")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_live_native_tailoring_recipe_input_and_endpoint_candidates",
                    "no_available_native_tailoring_candidate");
            }

            if (optionId == "farm.process_machines")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_machine_processing_candidates",
                    "no_available_machine_processing_candidates");
            }

            if (optionId == "farm.collect_machine_outputs")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_machine_output_candidates",
                    "no_available_machine_output_candidates");
            }

            if (optionId == "farm.load_supported_machine_input")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_supported_machine_input_candidates",
                    "no_available_supported_machine_input_candidates");
            }

            if (optionId == "farm.establish_supported_machine_capacity")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_supported_machine_capacity_lifecycle_candidates",
                    "no_available_supported_machine_capacity_lifecycle_candidates");
            }

            if (optionId == "farm.fulfill_machine_task_demand")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_machine_task_demand_candidates",
                    "no_available_machine_task_demand_candidates");
            }

            if (optionId == "farm.care_for_pets")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_pet_care_candidates",
                    "no_available_pet_care_candidates");
            }

            if (optionId == "skills.read_books")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_inventory_book_candidates",
                    "no_available_inventory_book_candidates");
            }

            if (hasBoundParameters)
            {
                return Array.Empty<string>();
            }

            if (optionId == "executor.interact")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_interact_endpoint_candidates",
                    "no_available_interact_endpoint_candidates");
            }

            if (optionId == "exploration.visit_location")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_route_connector_candidates",
                    "no_available_route_connector_candidates");
            }

            if (optionId == "executor.clear_obstacle")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_clear_obstacle_candidates",
                    "no_available_clear_obstacle_candidates");
            }

            if (optionId == "executor.break_farm_resource_clump")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_farm_resource_clump_candidates",
                    "no_available_farm_resource_clump_candidates");
            }

            if (optionId == "executor.till_soil")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_till_soil_candidates",
                    "no_available_till_soil_candidates");
            }

            if (optionId == "executor.plant_seed")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_plant_seed_candidates",
                    "no_available_plant_seed_candidates");
            }

            if (optionId == "fishing.catch_fish")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_fishing_candidates",
                    "no_available_fishing_candidates");
            }
            if (optionId == "quest.advance")
            {
                return QuestCandidateGateBlockingReasons(eventCandidates);
            }
            if (optionId == "quest.accept_daily")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_daily_quest_acceptance_candidates",
                    "no_available_daily_quest_acceptance_candidates");
            }
            if (optionId == "quest.accept_special_order")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_special_order_acceptance_candidates",
                    "no_available_special_order_acceptance_candidates");
            }
            if (optionId == "quest.claim_reward")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_quest_reward_claim_candidates",
                    "no_available_quest_reward_claim_candidates");
            }
            if (optionId == "quest.cancel")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_explicit_quest_cancellation_candidate",
                    "no_available_explicit_quest_cancellation_candidate");
            }
            if (optionId == "rewards.claim_adventure_guild_reward")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_adventure_guild_reward_batch_candidate",
                    "no_available_adventure_guild_reward_batch_candidate");
            }
            if (optionId == "rewards.claim_prize_ticket")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_prize_ticket_reward_candidate",
                    "no_available_prize_ticket_reward_candidate");
            }
            if (optionId == "skills.claim_mastery")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_mastery_claim_candidate",
                    "no_available_mastery_claim_candidate");
            }
            if (optionId == "social.emote")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_explicit_player_emote_candidate",
                    "no_available_explicit_player_emote_candidate");
            }
            if (optionId == "mail.process_letter")
            {
                return EventCandidateAvailabilityReasons(
                    eventCandidates,
                    "no_mail_processing_candidates",
                    "no_available_mail_processing_candidates");
            }

            return Array.Empty<string>();
        }

        private static string[] QuestCandidateGateBlockingReasons(EventCandidate[] eventCandidates)
        {
            if (eventCandidates.Length == 0)
            {
                return new[] { "no_quest_current_state_candidates" };
            }

            if (eventCandidates.Any(candidate => candidate.Available))
            {
                return Array.Empty<string>();
            }

            return eventCandidates
                .SelectMany(candidate => candidate.BlockReasons)
                .Concat(new[] { "no_available_quest_current_state_candidates" })
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        private static string[] EventCandidateAvailabilityReasons(EventCandidate[] eventCandidates, string emptyReason, string noneAvailableReason)
        {
            if (eventCandidates.Length == 0)
            {
                return new[] { emptyReason };
            }

            if (eventCandidates.Any(candidate => candidate.Available))
            {
                return Array.Empty<string>();
            }

            return eventCandidates
                .SelectMany(candidate => candidate.BlockReasons)
                .Concat(new[] { noneAvailableReason })
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        private EventCandidate[] EventCandidates(
            SnapshotEnvelope snapshot,
            string optionId,
            string[] missingStateFactors,
            SmallModelActionParameter[] parameters,
            StrategyCommitmentLedger? commitmentLedger,
            SaleStockBudget? saleStock = null)
        {
            if (missingStateFactors.Length > 0 &&
                !string.Equals(
                    optionId,
                    "mining.reach_depth",
                    StringComparison.Ordinal) &&
                !CanEvaluateFishingRewardRecoveryWithPartialState(
                    snapshot,
                    optionId,
                    missingStateFactors))
            {
                return Array.Empty<EventCandidate>();
            }

            if (optionId == "crafting.forge_item")
                return ForgeCandidates(snapshot, parameters, commitmentLedger);
            if (optionId == "tailoring.sew_item")
                return TailoringCandidates(snapshot, parameters, commitmentLedger);
            if (optionId == "farm.maintain_crops")
                return FarmMaintenanceCandidates(snapshot, FarmInputSupply.Create(snapshot, commitmentLedger));
            if (optionId == "executor.plant_seed")
                return PlantSeedCandidates(snapshot, FarmInputSupply.Create(snapshot, commitmentLedger));
            if (optionId == "executor.pickup_debris" && parameters.Any(p => p.Name == DropReviewState))
                return RefreshLocalDrop(snapshot, parameters);

            if (optionId == "mining.reach_depth")
                return MiningReachDepthCandidates(snapshot, parameters, commitmentLedger);
            if (optionId == "mining.acquire_golden_scythe")
                return MiningGoldenScytheCandidateBuilder.Build(snapshot, parameters, commitmentLedger);
            if (optionId == "mining.obtain_skull_key")
                return MiningSkullKeyCandidateBuilder.Build(snapshot, parameters, commitmentLedger);

            if (optionId == "fishing.collect_crab_pots")
                return CrabPotCollectCandidates(snapshot, parameters, commitmentLedger);

            if (optionId == "housing.advance_farmhouse")
                return FarmhouseUpgradeCandidates(snapshot, commitmentLedger);

            if (optionId == "skills.read_books")
                return BookReadCandidates(snapshot, commitmentLedger);

            if (optionId == "fishing.service_fish_ponds")
                return FishPondServiceCandidates(snapshot, commitmentLedger);

            if (optionId == "island.field_office_donate")
                return FieldOfficeDonationCandidates(snapshot, commitmentLedger);

            if (optionId == "community_center.donate_bundle_items")
                return CommunityCenterDonationCandidates(snapshot, commitmentLedger);

            if (string.Equals(optionId, "museum.donate_items", StringComparison.Ordinal))
            {
                return MuseumDonationCandidates(snapshot, commitmentLedger);
            }

            if (string.Equals(optionId, "farm.process_machines", StringComparison.Ordinal))
            {
                return MachineProcessingCandidates(snapshot, commitmentLedger);
            }

            if (string.Equals(optionId, "farm.collect_machine_outputs", StringComparison.Ordinal))
            {
                return MachineOutputCollectionCandidates(snapshot, commitmentLedger);
            }

            if (string.Equals(optionId, "farm.load_supported_machine_input", StringComparison.Ordinal))
            {
                return SupportedMachineInputCandidates(snapshot, commitmentLedger);
            }

            if (string.Equals(optionId, "farm.establish_supported_machine_capacity", StringComparison.Ordinal))
            {
                return SupportedMachineCapacityLifecycleCandidates(
                    snapshot,
                    commitmentLedger,
                    parameters);
            }

            if (string.Equals(optionId, "farm.fulfill_machine_task_demand", StringComparison.Ordinal))
            {
                return TaskMachineDemandCandidates(snapshot, commitmentLedger);
            }

            if (string.Equals(optionId, "buildings.construct", StringComparison.Ordinal))
            {
                return BuildingConstructionCandidates(snapshot, parameters, commitmentLedger);
            }

            if (string.Equals(optionId, "buildings.change_skin", StringComparison.Ordinal))
            {
                return BuildingSkinCandidates(snapshot, parameters);
            }

            if (string.Equals(optionId, "buildings.paint", StringComparison.Ordinal))
            {
                return BuildingPaintCandidates(snapshot, parameters);
            }

            if (string.Equals(optionId, "quest.advance", StringComparison.Ordinal))
            {
                return QuestCandidates(snapshot, commitmentLedger);
            }

            if (string.Equals(optionId, "fishing.catch_fish", StringComparison.Ordinal))
            {
                return FishingCandidates(
                    snapshot,
                    parameters,
                    commitmentLedger);
            }

            if (optionId == "economy.ship_items")
                return ShipItemStageCandidates(snapshot, parameters, saleStock);
            if (optionId == "crafting.cook_recipe")
                return CookingCandidatesWithSaleStock(snapshot, parameters, commitmentLedger);
            if (optionId == "economy.sell_items")
                return SellItemStageCandidates(snapshot, parameters, saleStock);
            if (optionId == "inventory.transfer_item")
            {
                OptionAvailabilityCandidate? mineSupply = null;
                if (parameters.Any(p => p.Name == MineSupply))
                {
                    mineSupply = SkullKeyIngressRequest(snapshot, commitmentLedger);
                    if (mineSupply?.OptionId != optionId || mineSupply.Parameters.Any(expected =>
                        !parameters.Where(p => p.Name == expected.Name).Select(p => p.Value).SequenceEqual(new[] { expected.Value })))
                        return new[] { BlockedMaterialTransferCandidate(parameters, "mine_supply_intent_changed") };
                }
                var rows = MaterialTransferCandidates(snapshot, parameters);
                if (mineSupply is not null)
                    foreach (var row in rows)
                        row.Parameters = row.Parameters.Concat(mineSupply.Parameters.Where(p =>
                            !row.Parameters.Any(original => original.Name == p.Name))).ToArray();
                var reasons = CropSaleStockTransferPreflight.EvaluateCandidate(optionId, parameters, snapshot, commitmentLedger, out var bindings);
                if (bindings is not null)
                    foreach (var row in rows)
                        row.Parameters = row.Parameters.Where(parameter => !bindings.Any(binding => binding.Name == parameter.Name))
                            .Concat(bindings).ToArray();
                if (reasons.Length == 0) return rows;
                foreach (var row in rows)
                {
                    row.Available = false; row.AllowedNow = false;
                    row.BlockReasons = row.BlockReasons.Concat(reasons).Distinct(StringComparer.Ordinal).ToArray();
                }
                return rows;
            }

            return eventCandidateProviders.TryGetValue(optionId, out var provider)
                ? provider(snapshot, parameters)
                : Array.Empty<EventCandidate>();
        }

    }
}
