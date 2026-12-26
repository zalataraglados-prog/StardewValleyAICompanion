using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Plans;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Execution
{
    public sealed partial class ActionQueueCompiler
    {
        private static string[] ValidateExecutionTarget(string executionMode, ActionActorRef actor)
        {
            var errors = new List<string>();
            if (!ExecutionTargetProfiles.IsSupported(executionMode))
            {
                errors.Add("unsupported_execution_mode:" + executionMode);
            }

            if (string.IsNullOrWhiteSpace(actor.ActorId))
            {
                errors.Add("actor_id_required");
            }

            if (string.Equals(actor.ActorType, "human_player", StringComparison.Ordinal))
            {
                errors.Add("actor_type_human_player_forbidden");
            }

            if (string.Equals(actor.ControlSurface, "keyboard_mouse", StringComparison.Ordinal))
            {
                errors.Add("control_surface_keyboard_mouse_forbidden");
            }

            if (string.Equals(executionMode, "training_singleplayer", StringComparison.Ordinal))
            {
                if (!string.Equals(actor.ActorType, "training_farmer", StringComparison.Ordinal))
                {
                    errors.Add("training_singleplayer_requires_training_farmer");
                }

                if (!string.Equals(actor.ControlSurface, "training_sandbox", StringComparison.Ordinal))
                {
                    errors.Add("training_singleplayer_requires_training_sandbox");
                }
            }

            if (string.Equals(executionMode, "coop_companion", StringComparison.Ordinal))
            {
                if (!string.Equals(actor.ActorType, "ai_companion", StringComparison.Ordinal))
                {
                    errors.Add("coop_companion_requires_ai_companion");
                }

                if (!string.Equals(actor.ControlSurface, "companion_actor", StringComparison.Ordinal))
                {
                    errors.Add("coop_companion_requires_companion_actor");
                }
            }

            if (string.Equals(executionMode, ExecutionTargetProfiles.DedicatedHostAi, StringComparison.Ordinal))
            {
                if (!string.Equals(actor.ActorType, "ai_host", StringComparison.Ordinal))
                {
                    errors.Add("dedicated_host_ai_requires_ai_host");
                }

                if (!string.Equals(actor.ControlSurface, "dedicated_host_actor", StringComparison.Ordinal))
                {
                    errors.Add("dedicated_host_ai_requires_dedicated_host_actor");
                }
            }

            return errors.ToArray();
        }

        private ActionQueueItem CompileAction(
            SmallModelAction action,
            SnapshotEnvelope snapshot,
            string goalId,
            string executionMode,
            ActionActorRef actor,
            bool globallyBlocked,
            StrategyCommitmentLedger? commitmentLedger,
            PurchaseBudget payments,
            FarmInputSupply? farmInputs,
            MachineLoadBudget machineLoads,
            (int X, int Y)? connectorOrigin)
        {
            var blocking = new List<string>();
            SafetyResult safety;
            string[] requiredFactors;
            OptionSpec? option = null;
            try
            {
                option = optionRegistry.GetRequired(action.OptionId);
                requiredFactors = EffectiveRequiredStateFactors(action, option);
                safety = verifier.Verify(snapshot, option, requiredFactors);
                blocking.AddRange(safety.BlockingReasons);
            }
            catch (KeyNotFoundException)
            {
                safety = new SafetyResult
                {
                    Feasibility = "unknown",
                    MissingStateFactors = Array.Empty<string>(),
                    PreconditionResults = Array.Empty<PreconditionResult>(),
                    BlockingReasons = new[] { "unknown_option_id" }
                };
                requiredFactors = Array.Empty<string>();
                blocking.Add("unknown_option_id");
            }

            if (globallyBlocked)
            {
                blocking.Add("queue_global_compiler_block");
            }

            var (strategyBlocking, validatedDirection) = ValidateStrategyPlan(action, option, snapshot, executionMode);
            blocking.AddRange(strategyBlocking);

            blocking.AddRange(ValidateSocialPlan(action, snapshot));
            blocking.AddRange(ValidateSocialInteractPlan(action, snapshot));
            blocking.AddRange(ValidateQuestNpcInteractPlan(action, snapshot));
            blocking.AddRange(ValidateQuestDropBoxDonatePlan(action, snapshot));
            blocking.AddRange(ValidateRecoveryPlan(action, snapshot));
            blocking.AddRange(ValidateRouteActionBranches(action, snapshot));
            blocking.AddRange(ValidateRoutePathPreview(action, snapshot));
            blocking.AddRange(ValidateRouteGraphPreview(action, snapshot));
            blocking.AddRange(ValidateMovementPlan(action));
            if (action.OptionId != "executor.interact" &&
                ActionQueueDispatchReadinessService.RequiresMineElevatorCheck(action.OptionId, name => ReadParameter(action, name)))
                blocking.AddRange(ValidateMineElevatorBinding(action, snapshot));
            blocking.AddRange(ValidateClearObstaclePlan(action, snapshot));
            blocking.AddRange(
                ValidateMiningResourceClumpPlan(action, snapshot));
            blocking.AddRange(ValidateFarmResourceClumpPlan(action, snapshot));
            blocking.AddRange(ValidateCurrentLocationResourceClumpPlan(action, snapshot));
            blocking.AddRange(ValidateWaterCropPlan(action, snapshot));
            blocking.AddRange(ValidateApplyFertilizerPlan(action, snapshot));
            blocking.AddRange(ValidateApplyTreeTreatmentPlan(action, snapshot));
            if (PlacementExitBlockReason(action.OptionId, action.Parameters, snapshot, atDispatch: false) is { } exitReason)
                blocking.Add(exitReason);
            blocking.AddRange(ValidatePlaceCookoutKitPlan(action, snapshot));
            blocking.AddRange(ValidatePlaceTentPlan(action, snapshot));
            blocking.AddRange(ValidatePlaceCrabPotPlan(action, snapshot));
            blocking.AddRange(ValidatePlaceFencePlan(action, snapshot));
            blocking.AddRange(ValidatePlaceFlooringPlan(action, snapshot));
            blocking.AddRange(ValidatePlantGrassPlan(action, snapshot));
            blocking.AddRange(ValidatePlaceFurniturePlan(action, snapshot));
            blocking.AddRange(ValidatePlaceSignPlan(action, snapshot));
            blocking.AddRange(ValidateSetSignDisplayItemPlan(action, snapshot));
            blocking.AddRange(ValidateEditTextSignPlan(action, snapshot));
            blocking.AddRange(ValidateLoadCrabPotBaitPlan(action, snapshot));
            blocking.AddRange(ValidateTillSoilPlan(action, snapshot));
            blocking.AddRange(ValidatePlantSeedPlan(action, snapshot));
            if (action.OptionId == "executor.plant_seed" && ReadParameter(action, LocalPlantingSupply.Marker) is { } stamp &&
                (commitmentLedger is null || stamp != LocalPlantingSupply.Stamp(commitmentLedger) ||
                 !LocalPlantingSupply.CanSpend(snapshot, commitmentLedger, ReadIntParameter(action, "inventory_slot_index"),
                    ReadParameter(action, "seed_id"), ReadIntParameter(action, "seed_stack_available"))))
                blocking.Add("local_planting_seed_supply_changed");
            if (CropSeedPlantingBinding.IsPresent(action.Parameters) &&
                !CropSeedPlantingBinding.SourceMatches(action, snapshot, commitmentLedger, goalId))
                blocking.Add("crop_seed_planting_source_binding_invalid");
            if ((action.OptionId == PreparedInventoryConsumptionContract.Consumer && commitmentLedger?.PreparedInventoryConsumption is not null ||
                 PreparedCookingConsumptionBinding.IsPresent(action.Parameters)) &&
                !PreparedCookingConsumptionBinding.SourceMatches(action, snapshot, commitmentLedger, goalId))
                blocking.Add("prepared_inventory_consumption_source_binding_invalid");
            blocking.AddRange(ValidateHarvestCropPlan(action, snapshot));
            blocking.AddRange(ValidateAttachedItemHarvestQuestPlan(action, snapshot));
            blocking.AddRange(ValidateAttachedResourceCollectionQuestPlan(action, snapshot));
            blocking.AddRange(ValidateAttachedSpecialOrderCollectPlan(action, snapshot));
            blocking.AddRange(ValidateAttachedFishingQuestPlan(action, snapshot));
            blocking.AddRange(ValidateHarvestGiantCropPlan(action, snapshot));
            blocking.AddRange(ValidatePickupDebrisPlan(action, snapshot));
            blocking.AddRange(ValidateCollectSpawnedObjectPlan(action, snapshot));
            blocking.AddRange(ValidateHarvestGingerPlan(action, snapshot));
            blocking.AddRange(ValidateHarvestBushPlan(action, snapshot));
            blocking.AddRange(ValidateHarvestFruitTreePlan(action, snapshot));
            blocking.AddRange(ValidateHarvestWildTreeProductPlan(action, snapshot));
            blocking.AddRange(ValidateRummageGarbagePlan(action, snapshot));
            blocking.AddRange(ValidateMineRewardChestPlan(action, snapshot));
            blocking.AddRange(ValidateCalicoStatuePlan(action, snapshot));
            blocking.AddRange(ValidateMultiplayerWalletPlan(action, snapshot));
            blocking.AddRange(ValidateMultiplayerChatPlan(action, snapshot));
            blocking.AddRange(ValidateBobberSelectionPlan(action, snapshot));
            blocking.AddRange(ValidateJukeboxSelectionPlan(action, snapshot));
            blocking.AddRange(ValidatePlayerCustomizationPlan(action, snapshot));
            blocking.AddRange(ValidateGeodeProcessingPlan(action, snapshot));
            blocking.AddRange(ValidateQuestCancellationPlan(action, snapshot));
            blocking.AddRange(ValidateAdventureGuildRewardPlan(action, snapshot));
            blocking.AddRange(ValidatePrizeTicketRewardPlan(action, snapshot));
            blocking.AddRange(ValidateMasteryClaimPlan(action, snapshot));
            blocking.AddRange(ValidatePlayerEmotePlan(action, snapshot));
            blocking.AddRange(ValidateWatchMoviePlan(action, snapshot));
            blocking.AddRange(ValidateAdvanceStoryEventPlan(action, snapshot));
            blocking.AddRange(ValidateAdvanceStoryEventMinigamePlan(action, snapshot));
            blocking.AddRange(ValidatePotOfGoldPlan(action, snapshot));
            blocking.AddRange(ValidateStarterGiftPlan(action, snapshot));
            blocking.AddRange(ValidateDwarfKingStatuePlan(action, snapshot));
            blocking.AddRange(ValidateStatueBlessingPlan(action, snapshot));
            blocking.AddRange(ValidateHousePlantPlan(action, snapshot));
            blocking.AddRange(ValidateSingingStonePlan(action, snapshot));
            blocking.AddRange(ValidateFluteBlockPlan(action, snapshot));
            blocking.AddRange(ValidateDrumBlockPlan(action, snapshot));
            blocking.AddRange(ValidateFarmComputerPlan(action, snapshot));
            blocking.AddRange(ValidateSlimeBallPlan(action, snapshot));
            blocking.AddRange(ValidateFeedHopperPlan(action, snapshot));
            blocking.AddRange(ValidateAutoGrabberPlan(action, snapshot));
            blocking.AddRange(ValidateMiniObeliskPlan(action, snapshot));
            blocking.AddRange(ValidateCollectCrabPotPlan(action, snapshot));
            blocking.AddRange(ValidateFishPondPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateFishPondManagementPlan(action, snapshot));
            blocking.AddRange(ValidateCollectAnimalProductPlan(action, snapshot));
            blocking.AddRange(ValidatePetCarePlan(action, snapshot));
            blocking.AddRange(ValidateMuseumDonationPlan(action, snapshot, commitmentLedger, goalId));
            blocking.AddRange(ValidateFieldOfficeDonationPlan(action, snapshot));
            blocking.AddRange(ValidateFieldOfficeSurveyPlan(action, snapshot));
            blocking.AddRange(ValidateGourmandRequestPlan(action, snapshot));
            blocking.AddRange(ValidateCalicoJackPlan(action, snapshot));
            blocking.AddRange(ValidateSlotsPlan(action, snapshot));
            blocking.AddRange(ValidateCraneGamePlan(action, snapshot));
            blocking.AddRange(ValidateDartsGamePlan(action, snapshot));
            blocking.AddRange(ValidatePrairieKingPlan(action, snapshot));
            blocking.AddRange(ValidateGrangeDisplayPlan(action, snapshot));
            blocking.AddRange(ValidateFairFishingGamePlan(action, snapshot));
            blocking.AddRange(ValidateFairSlingshotGamePlan(action, snapshot));
            blocking.AddRange(ValidateFairStrengthGamePlan(action, snapshot));
            blocking.AddRange(ValidateFairWheelSpinPlan(action, snapshot));
            blocking.AddRange(ValidateCommunityCenterDonationPlan(action, snapshot));
            if (DonationMaterialSupply.IsDonation(action.OptionId, name => ReadParameter(action, name)) &&
                !DonationMaterialSupply.AllowsCommand(snapshot, commitmentLedger, action.OptionId, action.Parameters))
                blocking.Add("donation_material_reserved_or_drifted");
            blocking.AddRange(ValidateCommunityCenterRewardPlan(action, snapshot));
            blocking.AddRange(ValidateCommunityCenterMoneyPaymentPlan(action, snapshot));
            blocking.AddRange(ValidateJojaDevelopmentPlan(action, snapshot));
            blocking.AddRange(ValidateFarmhouseUpgradePlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateHomeRenovationPlan(action, snapshot));
            blocking.AddRange(ValidatePanOreSpotPlan(action, snapshot));
            if (ObjectInteractionTrap.Blocks(snapshot, action.OptionId, action.Parameters))
                blocking.Add(ObjectInteractionTrap.Reason);
            blocking.AddRange(ValidateCollectMachineOutputPlan(action, snapshot));
            blocking.AddRange(ValidateLoadMachineInputPlan(action, snapshot, commitmentLedger, machineLoads));
            blocking.AddRange(ValidateNameHatchedAnimalPlan(action, snapshot));
            blocking.AddRange(ValidateCraftMachineItemPlan(
                action,
                snapshot,
                goalId,
                commitmentLedger));
            blocking.AddRange(ValidateCraftStorageItemPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateCraftQuestItemPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateCraftCrabPotPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateCraftRainTotemPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateConstructBuildingPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateChangeBuildingSkinPlan(action, snapshot));
            blocking.AddRange(ValidatePaintBuildingRegionPlan(action, snapshot));
            blocking.AddRange(ValidatePlaceMachinePlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateRemoveMachinePlan(
                action,
                snapshot,
                commitmentLedger));
            blocking.AddRange(ValidatePlaceStoragePlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateReadBookPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateReadSecretNotePlan(action, snapshot));
            blocking.AddRange(ValidateUseFireworkPlan(action, snapshot));
            blocking.AddRange(ValidateUseHorseFlutePlan(action, snapshot));
            blocking.AddRange(ValidateUseMonsterMuskPlan(action, snapshot));
            blocking.AddRange(ValidateUseRainTotemPlan(action, snapshot));
            blocking.AddRange(ValidateUseReturnScepterPlan(action, snapshot));
            blocking.AddRange(ValidateUseTreasureTotemPlan(action, snapshot));
            blocking.AddRange(ValidateUseWarpTotemPlan(action, snapshot));
            blocking.AddRange(ValidateConnectorPlan(action, snapshot, connectorOrigin, out var connectorTiles));
            blocking.AddRange(ValidateToolUpgradePlan(action, snapshot, commitmentLedger, connectorTiles));
            blocking.AddRange(ValidateFaceDirectionPlan(action));
            blocking.AddRange(ValidateInteractPlan(action, snapshot));
            blocking.AddRange(ValidateAcceptDailyQuestPlan(action, snapshot));
            blocking.AddRange(ValidateAcceptSpecialOrderPlan(action, snapshot));
            blocking.AddRange(ValidateClaimQuestRewardPlan(action, snapshot));
            blocking.AddRange(ValidateSleepPlan(action, snapshot));
            blocking.AddRange(ValidateSleepInTentPlan(action, snapshot));
            blocking.AddRange(ValidateObjectTrapRecoveryPlan(action, snapshot));
            blocking.AddRange(ValidateWaitTicksPlan(action));
            blocking.AddRange(ValidateCatchFishPlan(action, snapshot));
            blocking.AddRange(
                ValidateFishingItemGrabRewardPlan(action, snapshot));
            blocking.AddRange(ValidateVolcanoReachCalderaPlan(action, snapshot));
            blocking.AddRange(ValidateCoolVolcanoLavaPlan(action, snapshot));
            blocking.AddRange(ValidateVolcanoNativePrimitivePlan(action, snapshot));
            blocking.AddRange(ValidateNativeMiningPrimitivePlan(action, snapshot));
            blocking.AddRange(ValidateShippingBinPrimitivePlan(action));
            blocking.AddRange(ValidateMaterialTransferPlan(action, snapshot));
            blocking.AddRange(CropSaleStockTransferPreflight.Evaluate(action.OptionId, action.Parameters, snapshot, commitmentLedger));
            if (action.Parameters.Any(p => p.Name == TeacherBundleTrade.Marker) &&
                !TeacherBundleTrade.Matches(action.OptionId, action.Parameters, snapshot.StateHash, commitmentLedger))
                blocking.Add("teacher_bundle_trade_changed");
            blocking.AddRange(CropSaleStockConsumptionPreflight.Evaluate(action.OptionId, action.Parameters, snapshot, commitmentLedger));
            blocking.AddRange(ValidateSelectSafeItemSlotPlan(action, snapshot));
            blocking.AddRange(ValidateCloseMenuPlan(action, snapshot));
            blocking.AddRange(ValidateBuyShopItemPlan(action, snapshot, payments));
            var paymentBlock = action.OptionId switch
            {
                "executor.purchase_animal" => payments.Check(NativeShopCurrencies.Money,
                    AnimalPurchaseIntParameter(action, "expected_price"), true, AnimalPurchaseIntParameter(action, "expected_money_before")),
                "executor.construct_building" => payments.Check(NativeShopCurrencies.Money,
                    ReadIntParameter(action, "construction_build_cost"), true, ReadIntParameter(action, "expected_money_before")),
                "executor.submit_tool_upgrade" => payments.Check(NativeShopCurrencies.Money,
                    ReadIntParameter(action, "tool_upgrade_price_gold"), true, ReadIntParameter(action, "tool_upgrade_money_before")),
                "executor.purchase_farmhouse_upgrade" => payments.Check(NativeShopCurrencies.Money,
                    ReadIntParameter(action, "price"), true, ReadIntParameter(action, "expected_money_before")),
                "executor.choose_animal_purchase_response" when AnimalPurchaseIntParameter(action, "expected_price") is int price =>
                    payments.Check(NativeShopCurrencies.Money, price, quotedBalance: AnimalPurchaseIntParameter(action, "expected_money_before")),
                "executor.traverse_connector" or "executor.interact" => payments.Approach(action.Parameters),
                _ => null
            };
            if (paymentBlock is not null) blocking.Add(paymentBlock);
            blocking.AddRange(ValidateSellShopItemPlan(action, snapshot));
            blocking.AddRange(ValidateChooseDialogueResponsePlan(action, snapshot));
            blocking.AddRange(ValidateAnimalPurchasePlan(action, snapshot));
            blocking.AddRange(ValidateAnimalManagementPlan(action, snapshot));
            blocking.AddRange(ValidateCookRecipeWithSaleStock(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateForgeItemPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateTailorItemPlan(action, snapshot, commitmentLedger));
            blocking.AddRange(ValidateQuestAdvancePlan(action, snapshot));
            blocking.AddRange(ValidateActiveMenuBracket(action, snapshot, option));

            var compiledSteps = CompileSteps(action, snapshot, option);
            if (option?.CompilerResponsibility == CompilerResponsibilities.FullActionExpansion &&
                compiledSteps.Length == 0)
            {
                blocking.Add("full_action_step_compilation_empty");
            }

            var parameters = connectorOrigin.HasValue
                ? ConnectorParameters(action, connectorTiles)
                : BuildNormalizedParameters(action, snapshot, commitmentLedger, blocking);
            if (commitmentLedger?.MaterialReservations.Length > 0 &&
                !ReservedSlotConsumption.Allows(snapshot, commitmentLedger, action.OptionId, parameters))
                blocking.Add(ReservedSlotConsumption.Conflict);

            if (action.OptionId == "executor.plant_seed" &&
                (AcquisitionSeedInput is not null || FarmInputSupply.IsAcquisitionSeed(parameters)))
            {
                // Only the portfolio compiler can supply the verified claim.
                if (AcquisitionSeedInput is not { Quantity: 1 } claim || farmInputs is null ||
                    !farmInputs.MatchesAcquisitionSeed(parameters, goalId, claim.Reservation))
                    blocking.Add("acquisition_seed_claim_invalid");
            }
            else if (farmInputs is not null && FarmInputSupply.Applies(action.OptionId) &&
                !CropSeedPlantingBinding.IsPresent(parameters) && !farmInputs.TrySpend(action.OptionId, parameters))
                blocking.Add(ReservedSlotConsumption.Conflict);

            var status = blocking.Count == 0 && safety.Feasibility == "feasible"
                ? "pending"
                : "blocked";

            var strategyPlan = status == "pending" && validatedDirection is not null
                ? CompileStrategyPlan(validatedDirection)
                : Array.Empty<StrategyPlanStep>();

            var item = new ActionQueueItem
            {
                QueueItemId = "queue_item." + Guid.NewGuid().ToString("N"),
                SourceActionId = action.ActionId,
                OptionId = action.OptionId,
                Status = status,
                BehaviorCategory = option?.BehaviorCategory ?? OptionBehaviorCategories.Unknown,
                CompilerResponsibility = option?.CompilerResponsibility ?? CompilerResponsibilities.Unknown,
                TrainingRole = option?.TrainingRole ?? TrainingRoles.Unknown,
                RequiredStateFactors = requiredFactors,
                MissingStateFactors = safety.MissingStateFactors,
                PreconditionResults = safety.PreconditionResults
                    .Select(result => new ActionQueuePrecondition
                    {
                        StateFactor = result.StateFactor,
                        Status = result.Status,
                        Message = result.Message
                    })
                    .ToArray(),
                BlockingReasons = blocking.Distinct(StringComparer.Ordinal).ToArray(),
                NormalizedCommand = new NormalizedCommand
                {
                    CommandType = option?.CompilerResponsibility == CompilerResponsibilities.FullActionExpansion
                        ? "compiled_action_steps"
                        : IsStrategyPlanOption(option, action)
                            ? "strategy_plan"
                        : "option_request",
                    OptionId = action.OptionId,
                    GoalId = (action.OptionId == "executor.donate_museum_item" &&
                        action.Parameters.Any(parameter => parameter.Name == "museum_output_custody_reservation_id") ||
                        action.OptionId == "executor.plant_seed" && CropSeedPlantingBinding.IsPresent(action.Parameters) ||
                        action.OptionId == "executor.cook_recipe" && PreparedCookingConsumptionBinding.IsPresent(action.Parameters) ||
                        (action.OptionId is "executor.transfer_material" or "inventory.transfer_item") &&
                        action.Parameters.Any(parameter => parameter.Name == PreparedMaterialTransferContract.BindingParameter))
                            ? goalId : null,
                    BehaviorCategory = option?.BehaviorCategory ?? OptionBehaviorCategories.Unknown,
                    CompilerResponsibility = option?.CompilerResponsibility ?? CompilerResponsibilities.Unknown,
                    TrainingRole = option?.TrainingRole ?? TrainingRoles.Unknown,
                    StateHash = snapshot.StateHash,
                    ExecutionMode = executionMode,
                    Actor = actor,
                    Parameters = parameters,
                    Steps = compiledSteps,
                    StrategyPlan = strategyPlan,
                    SocialPlan = CompileSocialPlan(action, snapshot),
                    QuestPlan = CompileQuestPlan(action, snapshot)
                }
            };
            if (action.OptionId is "executor.transfer_material" or "inventory.transfer_item" ||
                CropSeedPlantingBinding.IsPresent(action.Parameters) || PreparedCookingConsumptionBinding.IsPresent(action.Parameters))
            {
                var readiness = new ActionQueueDispatchReadinessService().Evaluate(new ActionQueueEnvelope(), item,
                    commitmentLedger ?? new StrategyCommitmentLedger(), snapshot.StateHash);
                if (!readiness.Ready)
                {
                    item.Status = "blocked";
                    item.BlockingReasons = item.BlockingReasons.Concat(readiness.BlockingReasons)
                        .Distinct(StringComparer.Ordinal).ToArray();
                }
            }
            return item;
        }

    }
}
