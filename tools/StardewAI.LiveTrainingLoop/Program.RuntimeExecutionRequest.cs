using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static TrainingExecutionRequest BuildExecutionRequest(
        LiveTrainingOptions options,
        JsonObject? item,
        string stateHash,
        string queueId,
        string sourcePlanningOptionId)
    {
        var compiledExecutionOptionId = ReadQueueParameterString(item, "execution_option_id");
        var optionId = string.IsNullOrWhiteSpace(options.ExecutorOptionId)
            ? string.IsNullOrWhiteSpace(compiledExecutionOptionId) ? ReadStringOrEmpty(item, "option_id") : compiledExecutionOptionId
            : options.ExecutorOptionId;
        CommunityCenterDonationExecutionProjection? communityCenterDonation =
            null;
        if (string.Equals(
                optionId,
                "executor.donate_community_center_item",
                StringComparison.Ordinal) &&
            !TryParseCommunityCenterDonation(item, out communityCenterDonation))
        {
            throw new InvalidOperationException(
                "Community Center donation queue parameters are not one exact typed projection.");
        }
        var queueItemId = ReadStringOrEmpty(item, "queue_item_id");
        if (string.IsNullOrWhiteSpace(queueItemId))
        {
            throw new InvalidOperationException("compiled queue did not include queue_item_id");
        }

        var executionRequest = new TrainingExecutionRequest
        {
            RunId = options.RunId,
            QueueId = queueId,
            QueueItemId = queueItemId,
            BeforeStateHash = stateHash,
            OptionId = optionId,
            SourcePlanningOptionId = sourcePlanningOptionId,
            ExecutionMode = options.TargetExecutionMode,
            Actor = options.TargetActor.ActorId,
            SaveIsolationPath = options.SaveIsolationPath,
            RequestNonce = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            MaxCrops = options.MaxCropsPerExecution
        };

        var targetTileX = options.TargetTileX ?? ReadQueueParameterInt(item, "target_tile_x");
        var targetTileY = options.TargetTileY ?? ReadQueueParameterInt(item, "target_tile_y");
        var targetRuntimeType = ReadQueueParameterString(item, "target_runtime_type");
        var targetRuntimeIdentity = ReadQueueParameterString(item, "target_runtime_identity");
        var targetName = ReadQueueParameterString(item, "target_name");
        var maxAttacks = ReadQueueParameterInt(item, "max_attacks");
        var requiredWeaponEnchantmentRuntimeType = ReadQueueParameterString(item, "required_weapon_enchantment_runtime_type");
        var combatWeaponSlotIndex = ReadQueueParameterInt(item, "combat_weapon_slot_index");
        var combatMethod = ReadQueueParameterString(item, "combat_method");
        var combatTerminalState = ReadQueueParameterString(item, "combat_terminal_state");
        var combatIntent = ReadQueueParameterString(item, "combat_intent");
        var slingshotSlotIndex = ReadQueueParameterInt(item, "slingshot_slot_index");
        var slingshotAmmoQualifiedItemId = ReadQueueParameterString(item, "slingshot_ammo_qualified_item_id");
        var direction = options.Direction ?? ReadQueueParameterInt(item, "direction");
        var waitTicks = options.WaitTicks ?? ReadQueueParameterInt(item, "wait_ticks");
        var waitUntilTime = ReadQueueParameterInt(item, TrainingExecutionParameterBindings.RouteWaitUntilTime);
        var waitMaxSlices = ReadQueueParameterInt(item, TrainingExecutionParameterBindings.RouteWaitMaxSlices);
        var sleepResumeMode = ReadQueueParameterString(
            item,
            "sleep_resume_mode");
        var maxCrops = ReadQueueParameterInt(item, "max_crops") ?? ReadQueueParameterInt(item, "max_tool_swings");
        var maxMovementTiles = ReadQueueParameterInt(item, "max_movement_tiles");
        var mining = MiningExecutionParameters.Read(item);
        var expectedHealthCost = ReadQueueParameterInt(item, "expected_health_cost");
        var expectedHealthAfter = ReadQueueParameterInt(item, "expected_health_after");
        var miningStepReason = ReadQueueParameterString(item, "mining_step_reason");
        var safeSlotIndex = ReadQueueParameterInt(item, "safe_slot_index");
        var restoreSlotIndex = ReadQueueParameterInt(item, "restore_slot_index");
        var wateringCanSlotIndex = ReadQueueParameterInt(item, "watering_can_slot_index");
        var toolSlotIndex = ReadQueueParameterInt(item, "tool_slot_index");
        var requiredToolKind = ReadQueueParameterString(item, "required_tool_kind");
        var clearCompletionMode = ReadQueueParameterString(item, "clear_completion_mode");
        var expectedTreeHasMossBefore = ReadNullableBoolQueueParameter(item, "expected_tree_has_moss_before");
        var expectedTreeHasMossAfter = ReadNullableBoolQueueParameter(item, "expected_tree_has_moss_after");
        var expectedTreeGrowthStageBefore = ReadQueueParameterInt(item, "expected_tree_growth_stage_before");
        var expectedTreeGrowthStageAfter = ReadQueueParameterInt(item, "expected_tree_growth_stage_after");
        var expectedTreeHealthBefore = ReadQueueParameterDouble(item, "expected_tree_health_before");
        var expectedTreeHealthAfter = ReadQueueParameterDouble(item, "expected_tree_health_after");
        var expectedMossHarvestedBefore = ReadQueueParameterLong(item, "expected_moss_harvested_before");
        var expectedMossHarvestedAfter = ReadQueueParameterLong(item, "expected_moss_harvested_after");
        var mossHarvestProjectionStatus = ReadQueueParameterString(item, "moss_harvest_projection_status");
        var mossHarvestNativeContract = ReadQueueParameterString(item, "moss_harvest_native_contract");
        var panUpgradeLevel = ReadQueueParameterInt(item, "pan_upgrade_level");
        var panEnchantmentsJson = ReadQueueParameterString(item, "pan_enchantments_json");
        var clickPixelX = ReadQueueParameterInt(item, "click_pixel_x");
        var clickPixelY = ReadQueueParameterInt(item, "click_pixel_y");
        var expectedTimesPannedBefore = ReadQueueParameterInt(item, "expected_times_panned_before");
        var expectedTimesPannedAfter = ReadQueueParameterInt(item, "expected_times_panned_after");
        var expectedMiningExperienceBefore = ReadQueueParameterInt(item, "expected_mining_experience_before");
        var expectedMiningExperienceDelta = ReadQueueParameterInt(item, "expected_mining_experience_delta");
        var expectedMiningExperienceAfter = ReadQueueParameterInt(item, "expected_mining_experience_after");
        var expectedForagingExperienceBefore = ReadQueueParameterInt(item, "expected_foraging_experience_before");
        var expectedForagingExperienceDelta = ReadQueueParameterInt(item, "expected_foraging_experience_delta");
        var expectedForagingExperienceAfter = ReadQueueParameterInt(item, "expected_foraging_experience_after");
        var expectedFarmingExperienceDelta = ReadQueueParameterInt(item, "expected_farming_experience_delta");
        var postUseOrePanPointStatus = ReadQueueParameterString(item, "post_use_ore_pan_point_status");
        var postUseRespawnAttempts = ReadQueueParameterInt(item, "post_use_respawn_attempts");
        var clearOutputProjectionStatus = ReadQueueParameterString(item, "clear_output_projection_status");
        var clearOutputItemsJson = ReadQueueParameterString(item, "clear_output_items_json");
        var expectedOutputItemsJson = ReadQueueParameterString(item, "expected_output_items_json");
        var fruitTreeId = ReadQueueParameterString(item, "fruit_tree_id");
        var expectedFruitCountBefore = ReadQueueParameterInt(item, "expected_fruit_count_before");
        var expectedFruitCountAfter = ReadQueueParameterInt(item, "expected_fruit_count_after");
        var fruitTreeProjectionStatus = ReadQueueParameterString(item, "fruit_tree_projection_status");
        var fruitTreeNativeContract = ReadQueueParameterString(item, "fruit_tree_native_contract");
        var treeProductTreeType = ReadQueueParameterString(item, "tree_product_tree_type");
        var expectedTreeHasSeedBefore = ReadNullableBoolQueueParameter(item, "expected_tree_has_seed_before");
        var expectedTreeHasSeedAfter = ReadNullableBoolQueueParameter(item, "expected_tree_has_seed_after");
        var expectedTreeWasShakenTodayBefore = ReadNullableBoolQueueParameter(item, "expected_tree_was_shaken_today_before");
        var expectedTreeWasShakenTodayAfter = ReadNullableBoolQueueParameter(item, "expected_tree_was_shaken_today_after");
        var treeProductOutputDomainJson = ReadQueueParameterString(item, "tree_product_output_domain_json");
        var treeProductOutputDomainContract = ReadQueueParameterString(item, "tree_product_output_domain_contract");
        var treeProductProjectionStatus = ReadQueueParameterString(item, "tree_product_projection_status");
        var treeProductNativeContract = ReadQueueParameterString(item, "tree_product_native_contract");
        var treeChopTreeType = ReadQueueParameterString(item, "tree_chop_tree_type");
        var treeChopDataContractStatus = ReadQueueParameterString(item, "tree_chop_data_contract_status");
        var treeChopProtectionStatus = ReadQueueParameterString(item, "tree_chop_protection_status");
        var treeChopProjectionStatus = ReadQueueParameterString(item, "tree_chop_projection_status");
        var treeChopOutputDomainContract = ReadQueueParameterString(item, "tree_chop_output_domain_contract");
        var treeChopGuaranteedMinimumOutputsJson = ReadQueueParameterString(item, "tree_chop_guaranteed_minimum_outputs_json");
        var treeChopOutputDomainJson = ReadQueueParameterString(item, "tree_chop_output_domain_json");
        var treeChopNativeContract = ReadQueueParameterString(item, "tree_chop_native_contract");
        var expectedTreePresentAfter = ReadNullableBoolQueueParameter(item, "expected_tree_present_after");
        var expectedTreesChoppedBefore = ReadQueueParameterLong(item, "expected_trees_chopped_before");
        var expectedTreesChoppedDelta = ReadQueueParameterLong(item, "expected_trees_chopped_delta");
        var expectedTreesChoppedAfter = ReadQueueParameterLong(item, "expected_trees_chopped_after");
        var garbageCanAction = ReadQueueParameterString(item, "garbage_can_action");
        var garbageCanId = ReadQueueParameterString(item, "garbage_can_id");
        var expectedCheckedTodayBefore = ReadNullableBoolQueueParameter(item, "expected_checked_today_before");
        var expectedCheckedTodayAfter = ReadNullableBoolQueueParameter(item, "expected_checked_today_after");
        var expectedTrashCansCheckedBefore = ReadQueueParameterInt(item, "expected_trash_cans_checked_before");
        var expectedTrashCansCheckedDelta = ReadQueueParameterInt(item, "expected_trash_cans_checked_delta");
        var expectedDailyLuck = ReadQueueParameterDouble(item, "expected_daily_luck");
        var expectedAlleywayBuffetRead = ReadNullableBoolQueueParameter(item, "expected_alleyway_buffet_read");
        var predictedItemProduced = ReadNullableBoolQueueParameter(item, "predicted_item_produced");
        var selectedEntryId = ReadQueueParameterString(item, "selected_entry_id");
        var selectedIgnoreBaseChance = ReadNullableBoolQueueParameter(item, "selected_ignore_base_chance");
        var selectedMegaSuccess = ReadNullableBoolQueueParameter(item, "selected_mega_success");
        var selectedDoubleMegaSuccess = ReadNullableBoolQueueParameter(item, "selected_double_mega_success");
        var outputDelivery = ReadQueueParameterString(item, "output_delivery");
        var expectedOutputJson = ReadQueueParameterString(item, "expected_output_json");
        var reactingNpcJson = ReadQueueParameterString(item, "reacting_npc_json");
        var garbageCanDataPayloadSha256 = ReadQueueParameterString(item, "garbage_can_data_payload_sha256");
        var garbageCanDataContractStatus = ReadQueueParameterString(item, "garbage_can_data_contract_status");
        var garbageCanPredictionStatus = ReadQueueParameterString(item, "garbage_can_prediction_status");
        var garbageCanProjectionFingerprint = ReadQueueParameterString(item, "garbage_can_projection_fingerprint");
        var garbageCanNativeContract = ReadQueueParameterString(item, "garbage_can_native_contract");
        var expectedOutputQuality = ReadQueueParameterInt(item, "expected_output_quality");
        var expectedAnimalCrackerMultiplier = ReadQueueParameterInt(item, "expected_animal_cracker_multiplier");
        var expectedEnergyDelta = ReadQueueParameterInt(item, "expected_energy_delta");
        var expectedFriendshipBefore = ReadQueueParameterInt(item, "expected_friendship_before");
        var expectedFriendshipAfter = ReadQueueParameterInt(item, "expected_friendship_after");
        var expectedLastPetDayBeforeText = ReadQueueParameterString(item, "expected_last_pet_day_before");
        var expectedLastPetDayBefore = ReadQueueParameterInt(item, "expected_last_pet_day_before");
        var expectedLastPetDayAfter = ReadQueueParameterInt(item, "expected_last_pet_day_after");
        var expectedTimesPetBefore = ReadQueueParameterInt(item, "expected_times_pet_before");
        var expectedTimesPetAfter = ReadQueueParameterInt(item, "expected_times_pet_after");
        var expectedGrantedFriendshipBefore = ReadNullableBoolQueueParameter(item, "expected_granted_friendship_before");
        var expectedGrantedFriendshipAfter = ReadNullableBoolQueueParameter(item, "expected_granted_friendship_after");
        var expectedPetLoveMailBefore = ReadNullableBoolQueueParameter(item, "expected_pet_love_mail_before");
        var expectedPetLoveMailAfter = ReadNullableBoolQueueParameter(item, "expected_pet_love_mail_after");
        var expectedMarniePetAdoptionMailBeforeOrPending = ReadNullableBoolQueueParameter(item, "expected_marnie_pet_adoption_mail_before_or_pending");
        var expectedMarniePetAdoptionMailAfterOrPending = ReadNullableBoolQueueParameter(item, "expected_marnie_pet_adoption_mail_after_or_pending");
        var petGiftTriggerExpected = ReadNullableBoolQueueParameter(item, "pet_gift_trigger_expected");
        var petGiftSelectionStatus = ReadQueueParameterString(item, "pet_gift_selection_status");
        var expectedBowlWateredBefore = ReadNullableBoolQueueParameter(item, "expected_bowl_watered_before");
        var expectedBowlWateredAfter = ReadNullableBoolQueueParameter(item, "expected_bowl_watered_after");
        var expectedWaterBefore = ReadQueueParameterInt(item, "expected_water_before");
        var expectedWaterAfter = ReadQueueParameterInt(item, "expected_water_after");
        var expectedWateringCanBottomless = ReadNullableBoolQueueParameter(item, "expected_watering_can_bottomless");
        var expectedNextDayFriendshipAfter = ReadQueueParameterInt(item, "expected_next_day_friendship_after");
        var expectedNextDayPetLoveMail = ReadNullableBoolQueueParameter(item, "expected_next_day_pet_love_mail");
        var expectedNextDayMarniePetAdoptionMail = ReadNullableBoolQueueParameter(item, "expected_next_day_marnie_pet_adoption_mail");
        var delayedSettlement = ReadQueueParameterString(item, "delayed_settlement");
        var inventorySlotIndex = ReadQueueParameterInt(item, "inventory_slot_index");
        if (optionId == "executor.plant_seed")
            inventorySlotIndex ??= ReadQueueParameterInt(item, "slot_index");
        var donationTileX = ReadQueueParameterInt(item, "donation_tile_x");
        var donationTileY = ReadQueueParameterInt(item, "donation_tile_y");
        int? itemUseDebit = optionId switch
        {
            "executor.use_horse_flute" or "executor.use_return_scepter" => 0,
            "executor.use_firework" or "executor.use_monster_musk" or "executor.use_rain_totem" or
                "executor.use_treasure_totem" or "executor.use_warp_totem" => 1,
            _ => null
        };
        var expectedStackBefore = itemUseDebit.HasValue || optionId is "executor.plant_grass" or
            "executor.place_flooring" or "executor.place_sign" or "executor.place_fence" or "executor.place_furniture"
            ? ReadBoundInventoryStack(item, after: false)
            : ReadQueueParameterInt(item, "expected_stack_before");
        var expectedStackAfter = itemUseDebit.HasValue
            ? ReadBoundInventoryStack(item, after: true)
            : ReadQueueParameterInt(item, "expected_stack_after");
        if (itemUseDebit is int debit && expectedStackBefore is int before && expectedStackAfter is int after &&
            after != before - debit)
            throw new InvalidOperationException("Item use queue has an inconsistent inventory stack transition.");
        var expectedDonatedCountBefore = ReadQueueParameterInt(item, "expected_donated_count_before");
        var expectedDonatedCountAfter = ReadQueueParameterInt(item, "expected_donated_count_after");
        var museumTotalDonatableItems = ReadQueueParameterInt(item, "museum_total_donatable_items");
        var expectedCollectionCompleteAfter = ReadNullableBoolQueueParameter(item, "expected_collection_complete_after");
        var expectedCompleteCollectionAchievementAfter = ReadNullableBoolQueueParameter(item, "expected_complete_collection_achievement_after");
        var fieldGuideQuestPresentBefore = ReadNullableBoolQueueParameter(item, "field_guide_quest_present_before");
        var fieldGuideQuestCompletedBefore = ReadNullableBoolQueueParameter(item, "field_guide_quest_completed_before");
        var expectedFieldGuideQuestCompletedAfter = ReadNullableBoolQueueParameter(item, "expected_field_guide_quest_completed_after");
        var pendingRewardIdsBeforeJson = ReadQueueParameterString(item, "pending_reward_ids_before_json");
        var pendingRewardIdsAfterJson = ReadQueueParameterString(item, "pending_reward_ids_after_json");
        var newlyPendingRewardIdsJson = ReadQueueParameterString(item, "newly_pending_reward_ids_json");
        var autoAppliedRewardIdsJson = ReadQueueParameterString(item, "auto_applied_reward_ids_json");
        var autoAppliedRewardActionsJson = ReadQueueParameterString(item, "auto_applied_reward_actions_json");
        var rewardProjectionStatus = ReadQueueParameterString(item, "reward_projection_status");
        var rustyKeyDonationThreshold = ReadQueueParameterInt(item, "rusty_key_donation_threshold");
        var reachesRustyKeyThreshold = ReadNullableBoolQueueParameter(item, "reaches_rusty_key_threshold");
        var rustyKeyRewardAction = ReadQueueParameterString(item, "rusty_key_reward_action");
        var routeState = ReadQueueParameterString(item, "route_state");
        var purchaseKind = ReadQueueParameterString(item, "purchase_kind");
        var joinActionRaw = ReadQueueParameterString(item, "join_action_raw");
        if (string.IsNullOrWhiteSpace(joinActionRaw))
        {
            joinActionRaw = ReadQueueParameterString(item, "carpenter_action_raw");
        }
        var projectId = ReadQueueParameterString(item, "project_id");
        var buttonNumber = ReadQueueParameterInt(item, "button_number");
        var ccMailId = ReadQueueParameterString(item, "cc_mail_id");
        var jojaMailId = ReadQueueParameterString(item, "joja_mail_id");
        var expectedMoneyBefore = ReadQueueParameterInt(item, "expected_money_before");
        var price = ReadQueueParameterInt(item, "price") ??
            ReadQueueParameterInt(item, "expected_price");
        var expectedMoneyAfter = ReadQueueParameterInt(item, "expected_money_after");
        var expectedMailForTomorrow = ReadQueueParameterString(item, "expected_mail_for_tomorrow");
        var expectedGreetingBefore = ReadNullableBoolQueueParameter(item, "expected_greeting_before");
        var expectedGreetingAfter = ReadNullableBoolQueueParameter(item, "expected_greeting_after");
        var requiredEventId = ReadQueueParameterString(item, "required_event_id");
        var nativeContract = ReadQueueParameterString(item, "native_contract");
        var expectedHouseUpgradeLevelBefore = ReadQueueParameterInt(item, "expected_house_upgrade_level_before");
        var expectedHouseUpgradeLevelAfterConstruction = ReadQueueParameterInt(item, "expected_house_upgrade_level_after_construction");
        var expectedDaysUntilHouseUpgradeBefore = ReadQueueParameterInt(item, "expected_days_until_house_upgrade_before");
        var expectedDaysUntilHouseUpgradeAfter = ReadQueueParameterInt(item, "expected_days_until_house_upgrade_after");
        var constructionBuildingType = ReadQueueParameterString(item, "construction_building_type");
        var constructionProjectKind = ReadQueueParameterString(item, "construction_project_kind");
        var constructionUpgradeFromBuildingType = ReadQueueParameterString(item, "construction_upgrade_from_building_type");
        var constructionBuildDays = ReadQueueParameterInt(item, "construction_build_days");
        var constructionMaterialsJson = ReadQueueParameterString(item, "construction_materials_json");
        var placementLocationId = ReadQueueParameterString(item, "placement_location_id");
        var placementVerification = ReadQueueParameterString(item, "placement_verification");
        var constructionPurpose = ReadQueueParameterString(item, "construction_purpose");
        var constructionReason = ReadQueueParameterString(item, "construction_reason");
        var constructionBuilder = ReadQueueParameterString(item, "construction_builder");
        var builderActionRaw = ReadQueueParameterString(item, "builder_action_raw");
        var expectedAnimalDoorOpenBefore = ReadNullableBoolQueueParameter(item, "expected_animal_door_open_before");
        var expectedAnimalDoorOpenAfter = ReadNullableBoolQueueParameter(item, "expected_animal_door_open_after");
        var appearanceReason = ReadQueueParameterString(item, "appearance_reason");
        var buildingIdentity = ReadQueueParameterString(item, "building_identity");
        var buildingLocationId = ReadQueueParameterString(item, "building_location_id");
        var buildingType = ReadQueueParameterString(item, "building_type");
        var currentSkinKey = ReadQueueParameterString(item, "current_skin_key");
        var currentSkinId = ReadQueueParameterString(item, "current_skin_id");
        var currentSkinIndex = ReadQueueParameterInt(item, "current_skin_index");
        var targetSkinKey = ReadQueueParameterString(item, "target_skin_key");
        var targetSkinId = ReadQueueParameterString(item, "target_skin_id");
        var targetSkinIndex = ReadQueueParameterInt(item, "target_skin_index");
        var availableSkinCount = ReadQueueParameterInt(item, "available_skin_count");
        var availableSkinKeysJson = ReadQueueParameterString(item, "available_skin_keys_json");
        var shortestClickDirection = ReadQueueParameterString(item, "shortest_click_direction");
        var shortestClickCount = ReadQueueParameterInt(item, "shortest_click_count");
        var entryRoute = ReadQueueParameterString(item, "entry_route");
        var resetsPaintColors = ReadNullableBoolQueueParameter(item, "skin_change_resets_all_paint_colors_to_default") == true;
        var paintDataKey = ReadQueueParameterString(item, "paint_data_key");
        var paintRegionCount = ReadQueueParameterInt(item, "paint_region_count");
        var paintRegionIndex = ReadQueueParameterInt(item, "paint_region_index");
        var paintRegionId = ReadQueueParameterString(item, "paint_region_id");
        var currentPaintDefault = ReadNullableBoolQueueParameter(item, "current_paint_default") == true;
        var currentPaintHue = ReadQueueParameterInt(item, "current_hue");
        var currentPaintSaturation = ReadQueueParameterInt(item, "current_saturation");
        var currentPaintLightness = ReadQueueParameterInt(item, "current_lightness");
        var paintHueMin = ReadQueueParameterInt(item, "hue_min");
        var paintHueMax = ReadQueueParameterInt(item, "hue_max");
        var paintSaturationMin = ReadQueueParameterInt(item, "saturation_min");
        var paintSaturationMax = ReadQueueParameterInt(item, "saturation_max");
        var paintLightnessMin = ReadQueueParameterInt(item, "lightness_min");
        var paintLightnessMax = ReadQueueParameterInt(item, "lightness_max");
        var nativePaintSliderLogicalWidth = ReadQueueParameterInt(item, "native_slider_logical_width");
        var paintTargetMode = ReadQueueParameterString(item, "paint_target_mode");
        var targetPaintHue = ReadQueueParameterInt(item, "target_hue");
        var targetPaintSaturation = ReadQueueParameterInt(item, "target_saturation");
        var targetPaintLightness = ReadQueueParameterInt(item, "target_lightness");
        var bundleDataKey = communityCenterDonation?.Binding.BundleDataKey ??
            ReadQueueParameterString(item, "bundle_data_key");
        var rewardClaimMode = ReadQueueParameterString(item, "reward_claim_mode");
        var communityCenterNoteTileX = ReadQueueParameterInt(item, "community_center_note_tile_x");
        var communityCenterNoteTileY = ReadQueueParameterInt(item, "community_center_note_tile_y");
        int? bundleId = communityCenterDonation?.BundleId ??
            ReadQueueParameterInt(item, "bundle_id");
        int? bundleAreaId = communityCenterDonation?.BundleAreaId ??
            ReadQueueParameterInt(item, "bundle_area_id");
        var bundleAreaName = ReadQueueParameterString(item, "bundle_area_name");
        int? bundleIngredientIndex =
            communityCenterDonation?.Binding.BundleIngredientIndex ??
            ReadQueueParameterInt(item, "bundle_ingredient_index");
        var expectedItemQuality = ReadQueueParameterInt(item, "expected_item_quality");
        int? requiredStack = communityCenterDonation?.Binding.RequiredStack ??
            ReadQueueParameterInt(item, "required_stack");
        var inventoryItemTotalBefore = ReadQueueParameterInt(item, "inventory_item_total_before");
        var inventoryItemTotalAfter = ReadQueueParameterInt(item, "inventory_item_total_after");
        var bundleRequiredSlotCount = ReadQueueParameterInt(item, "bundle_required_slot_count");
        var expectedBundleCompletedCountBefore = ReadQueueParameterInt(item, "expected_bundle_completed_count_before");
        var expectedBundleCompletedCountAfter = ReadQueueParameterInt(item, "expected_bundle_completed_count_after");
        var expectedBundleCompleteAfter = ReadNullableBoolQueueParameter(item, "expected_bundle_complete_after");
        var expectedBundleRewardAvailableAfter = ReadNullableBoolQueueParameter(item, "expected_bundle_reward_available_after");
        var expectedCompleteBundleCountAfter = ReadQueueParameterInt(item, "expected_complete_bundle_count_after");
        var completesArea = ReadNullableBoolQueueParameter(item, "completes_area");
        var expectedAreaCompleteAfter = ReadNullableBoolQueueParameter(item, "expected_area_complete_after");
        var areaCompletionMailId = ReadQueueParameterString(item, "area_completion_mail_id");
        var expectedAreaCompletionMailPendingAfter = ReadNullableBoolQueueParameter(item, "expected_area_completion_mail_pending_after");
        var expectedBulletinThankYouPendingAfter = ReadNullableBoolQueueParameter(item, "expected_bulletin_thank_you_pending_after");
        var expectedAllAreasCompleteAfter = ReadNullableBoolQueueParameter(item, "expected_all_areas_complete_after");
        var newlyAppearingNoteAreaIdsJson = ReadQueueParameterString(item, "newly_appearing_note_area_ids_json");
        var expectedStatIncrementsJson = ReadQueueParameterString(item, "expected_stat_increments_json");
        var expectedSkillId = ReadQueueParameterString(item, "expected_skill_id");
        if (string.IsNullOrWhiteSpace(expectedSkillId))
        {
            expectedSkillId = ReadQueueParameterString(
                item,
                "skill_experience_skill_id");
        }
        var expectedSkillExperienceDelta =
            ReadQueueParameterInt(item, "expected_skill_experience_delta") ??
            ReadQueueParameterInt(item, "expected_skill_experience");
        var expectedSkillExperienceDeltasJson = ReadQueueParameterString(item, "expected_skill_experience_deltas_json");
        var expectedMasteryExperienceDelta = ReadQueueParameterInt(item, "expected_mastery_experience_delta");
        var expectedStardropMaxStaminaDelta = ReadQueueParameterInt(item, "expected_stardrop_max_stamina_delta");
        var rewardBranch = ReadQueueParameterString(item, "reward_branch");
        var nativeGainExperienceCallAmount = ReadQueueParameterInt(item, "native_gain_experience_call_amount");
        var buildingTileX = ReadQueueParameterInt(item, "building_tile_x");
        var buildingTileY = ReadQueueParameterInt(item, "building_tile_y");
        var fishTypeItemId = ReadQueueParameterString(item, "fish_type_item_id");
        var expectedFishCount = ReadQueueParameterInt(item, "expected_fish_count");
        var expectedMaximumOccupantsBefore = ReadQueueParameterInt(item, "expected_maximum_occupants_before");
        var expectedMaximumOccupantsAfter = ReadQueueParameterInt(item, "expected_maximum_occupants_after");
        var expectedLastUnlockedPopulationGateBefore = ReadQueueParameterInt(item, "expected_last_unlocked_population_gate_before");
        var expectedLastUnlockedPopulationGateAfter = ReadQueueParameterInt(item, "expected_last_unlocked_population_gate_after");
        var expectedDaysSinceSpawnBefore = ReadQueueParameterInt(item, "expected_days_since_spawn_before");
        var expectedDaysSinceSpawnAfter = ReadQueueParameterInt(item, "expected_days_since_spawn_after");
        var expectedNeededItemCountAfter = ReadQueueParameterInt(item, "expected_needed_item_count_after");
        var expectedHasCompletedRequestAfter = ReadQueueParameterInt(item, "expected_has_completed_request_after");
        var requestItemRuntimeType = ReadQueueParameterString(item, "request_item_runtime_type");
        var requestItemToolbarSlotsJson = ReadQueueParameterString(item, "request_item_toolbar_slots_json");
        var nativeReceiptCallbacksStatus = ReadQueueParameterString(item, "native_receipt_callbacks_status");
        var expectedContainerBaitQualifiedItemId = ReadQueueParameterString(item, "expected_container_bait_qualified_item_id");
        var expectedContainerBaitUnitStateSha256 = ReadQueueParameterString(item, "expected_container_bait_unit_state_sha256");
        var expectedContainerOwnerPlayerIdBefore = ReadQueueParameterLong(item, "expected_container_owner_player_id_before");
        var expectedContainerOwnerPlayerIdAfter = ReadQueueParameterLong(item, "expected_container_owner_player_id_after");
        var baitRuntimeType = ReadQueueParameterString(item, "bait_runtime_type");
        var baitQuality = ReadQueueParameterInt(item, "bait_quality");
        var expectedFishCollectionEligible = ReadQueueParameterInt(item, "expected_fish_collection_eligible");
        var expectedFishCaughtCountBefore = ReadQueueParameterInt(item, "expected_fish_caught_count_before");
        var expectedFishCaughtCountAfter = ReadQueueParameterInt(item, "expected_fish_caught_count_after");
        var expectedFishCaughtMaxSizeBefore = ReadQueueParameterInt(item, "expected_fish_caught_max_size_before");
        var expectedCatchSizeMin = ReadQueueParameterInt(item, "expected_catch_size_min");
        var expectedCatchSizeMax = ReadQueueParameterInt(item, "expected_catch_size_max");
        var catchSizeProjectionStatus = ReadQueueParameterString(item, "catch_size_projection_status");
        var artifactSpotsDugBefore = ReadQueueParameterInt(item, "artifact_spots_dug_before");
        var artifactSpotsDugDelta = ReadQueueParameterInt(item, "artifact_spots_dug_delta");
        var artifactSpotsDugExpectedAfter = ReadQueueParameterInt(item, "artifact_spots_dug_expected_after");
        var clearTerrainFeatureExpectedAfter = ReadQueueParameterString(item, "clear_terrain_feature_expected_after");
        var defenseBookMailBefore = ReadQueueParameterInt(item, "defense_book_mail_before");
        var defenseBookMailExpectedAfter = ReadQueueParameterInt(item, "defense_book_mail_expected_after");
        var resourceClumpTileX = ReadQueueParameterInt(item, "resource_clump_tile_x");
        var resourceClumpTileY = ReadQueueParameterInt(item, "resource_clump_tile_y");
        var resourceClumpWidth = ReadQueueParameterInt(item, "resource_clump_width");
        var resourceClumpHeight = ReadQueueParameterInt(item, "resource_clump_height");
        var resourceClumpParentSheetIndex = ReadQueueParameterInt(item, "resource_clump_parent_sheet_index");
        var interactionKind = ReadQueueParameterString(item, "interaction_kind");
        var expectedActionType = ReadQueueParameterString(item, "expected_action_type");
        var socialContinuationDialogueRecovery = bool.TryParse(
            ReadQueueParameterString(item, "social_continuation_dialogue_recovery"),
            out var parsedSocialContinuationDialogueRecovery) && parsedSocialContinuationDialogueRecovery;
        var expectedMenuTypeAfterDialogue = ReadQueueParameterString(item, "expected_menu_type_after_dialogue");
        var professionChoiceId = ReadQueueParameterInt(item, "profession_choice_id");
        var professionChoiceSource = ReadQueueParameterString(item, "profession_choice_source");
        var dwarfStatuePowerId = ReadQueueParameterInt(item, "dwarf_statue_power_id");
        var dwarfStatuePowerSource = ReadQueueParameterString(item, "dwarf_statue_power_source");
        var dwarfStatueMenuIndex = ReadQueueParameterInt(item, "dwarf_statue_menu_index");
        var dwarfStatueBuffId = ReadQueueParameterString(item, "dwarf_statue_buff_id");
        var dwarfStatueDisplayText = ReadQueueParameterString(item, "dwarf_statue_display_text");
        var dwarfStatueEffectKind = ReadQueueParameterString(item, "dwarf_statue_effect_kind");
        var dwarfStatueExactEffect = ReadQueueParameterString(item, "dwarf_statue_exact_effect");
        var dwarfStatueOfferedPowerIdsCsv = ReadQueueParameterString(item, "dwarf_statue_offered_power_ids_csv");
        var dwarfStatueDaysPlayed = ReadQueueParameterInt(item, "dwarf_statue_days_played");
        var statueBlessingId = ReadQueueParameterInt(item, "statue_blessing_id");
        var statueBlessingBuffId = ReadQueueParameterString(item, "statue_blessing_buff_id");
        var statueBlessingEffectKind = ReadQueueParameterString(item, "statue_blessing_effect_kind");
        var statueBlessingExactEffect = ReadQueueParameterString(item, "statue_blessing_exact_effect");
        var statueBlessingDaysPlayed = ReadQueueParameterInt(item, "statue_blessing_days_played");
        var statueBlessingRandomUpperBoundExclusive = ReadQueueParameterInt(item, "statue_blessing_random_upper_bound_exclusive");
        var connectorKind = ReadQueueParameterString(item, "connector_kind");
        var expectedTargetLocation = ReadQueueParameterString(item, "expected_target_location");
        var expectedArrivalTileX = ReadQueueParameterInt(item, "expected_arrival_tile_x");
        var expectedArrivalTileY = ReadQueueParameterInt(item, "expected_arrival_tile_y");
        var shopItemId = ReadQueueParameterString(item, "shop_item_id");
        var qualifiedItemId = communityCenterDonation?.QualifiedItemId ??
            ReadQueueParameterString(item, "qualified_item_id");
        var itemId = ReadQueueParameterString(item, "item_id");
        var quantity = ReadQueueParameterInt(item, "quantity");
        var maxUnitPrice = ReadQueueParameterInt(item, "max_unit_price");
        var expectedUnitPrice = ReadQueueParameterInt(item, "expected_unit_price");
        var expectedStockId = ReadQueueParameterString(
            item,
            "expected_stock_id");
        var expectedOutputStack = ReadQueueParameterInt(
            item,
            "expected_output_stack");
        var dialogue = DialogueExecutionParameters.Read(item);
        var expectedMenuTypeAfter = ReadQueueParameterString(item, "expected_menu_type_after");
        var animalTypeId = ReadQueueParameterString(item, "animal_type_id");
        var possibleActualTypeIdsJson = ReadQueueParameterString(item, "possible_actual_type_ids_json");
        var animalPurchaseTargetLocationId = ReadQueueParameterString(item, "target_location_id");
        var animalHomeBuildingType = ReadQueueParameterString(item, "home_building_type");
        var animalHomeBuildingTileX = ReadQueueParameterInt(item, "home_building_tile_x");
        var animalHomeBuildingTileY = ReadQueueParameterInt(item, "home_building_tile_y");
        var animalHomeIndoorLocationId = ReadQueueParameterString(item, "home_indoor_location_id");
        var generatedAnimalName = ReadQueueParameterString(item, "generated_animal_name");
        var expectedAnimalHomeOccupantCountBefore = ReadQueueParameterInt(item, "expected_home_occupant_count_before");
        var expectedAnimalHomeCapacity = ReadQueueParameterInt(item, "expected_home_capacity");
        var animalPurchaseCandidateIdentitySha256 = ReadQueueParameterString(item, "candidate_identity_sha256");
        var animalManagementIntent = ReadQueueParameterString(item, "management_intent");
        var animalManagementReason = ReadQueueParameterString(item, "management_reason");
        var managedAnimalId = ReadQueueParameterLong(item, "animal_id");
        var expectedAnimalNameBefore = ReadQueueParameterString(item, "expected_name_before");
        var targetAnimalName = ReadQueueParameterString(item, "target_name");
        var animalManagementRequiresInitialPet = ReadQueueParameterBool(item, "requires_initial_pet");
        var expectedAllowReproductionBefore = ReadQueueParameterBool(item, "expected_allow_reproduction_before");
        var targetAllowReproduction = ReadQueueParameterBool(item, "target_allow_reproduction");
        var expectedAnimalSellPrice = ReadQueueParameterInt(item, "expected_sell_price");
        var confirmIrreversibleAnimalSale = ReadQueueParameterBool(item, "confirm_irreversible_sale") == true;
        var expectedAnimalHomeBuildingTypeBefore = ReadQueueParameterString(item, "expected_home_building_type_before");
        var expectedAnimalHomeBuildingTileXBefore = ReadQueueParameterInt(item, "expected_home_building_tile_x_before");
        var expectedAnimalHomeBuildingTileYBefore = ReadQueueParameterInt(item, "expected_home_building_tile_y_before");
        var targetAnimalHomeBuildingType = ReadQueueParameterString(item, "target_home_building_type");
        var targetAnimalHomeBuildingTileX = ReadQueueParameterInt(item, "target_home_building_tile_x");
        var targetAnimalHomeBuildingTileY = ReadQueueParameterInt(item, "target_home_building_tile_y");
        var targetAnimalHomeIndoorLocationId = ReadQueueParameterString(item, "target_home_indoor_location_id");
        var expectedTargetAnimalHomeOccupantCountBefore = ReadQueueParameterInt(item, "expected_target_home_occupant_count_before");
        var expectedTargetAnimalHomeCapacity = ReadQueueParameterInt(item, "expected_target_home_capacity");
        var seedId = ReadQueueParameterString(item, "seed_id");
        var harvestMethod = ReadQueueParameterString(item, "harvest_method");
        var giantCropId = ReadQueueParameterString(item, "giant_crop_id");
        var debrisIndex = ReadQueueParameterInt(item, "debris_index");
        var acquisitionRouteKind = ReadQueueParameterString(
            item,
            "acquisition_route_kind");
        var acquisitionRouteOccurrenceId = ReadQueueParameterString(
            item,
            "acquisition_route_occurrence_id");
        var acquisitionRequiredAmount = ReadQueueParameterInt(
            item,
            "acquisition_required_amount");
        var deferredPickupSourceKind = ReadQueueParameterString(
            item,
            "deferred_pickup_source_kind");
        var deferredPickupDebrisItemTotalBefore = ReadQueueParameterInt(
            item,
            "deferred_pickup_debris_item_total_before");
        var deferredPickupGuaranteedMinimumQuantity = ReadQueueParameterInt(
            item,
            "deferred_pickup_guaranteed_minimum_quantity");
        var deferredPickupMinimumQuality = ReadQueueParameterInt(
            item,
            "item_quality");
        var inputSlotIndex = ReadQueueParameterInt(item, "input_slot_index");
        var machinePredictionContractFingerprint =
            ReadQueueParameterString(
                item,
                "machine_prediction_contract_fingerprint");
        var machinePredictionTrainingKind =
            ReadQueueParameterString(
                item,
                "machine_prediction_training_kind");
        var machineOutputDistributionOutcomeKind =
            ReadQueueParameterString(
                item,
                "machine_output_distribution_outcome_kind");
        var predictedOutputQualifiedItemId =
            ReadQueueParameterString(
                item,
                "predicted_output_qualified_item_id");
        var predictedOutputContextTagsJson =
            ReadQueueParameterString(
                item,
                "predicted_output_context_tags_json");
        var predictedOutputAdditionalConsumedItemCount =
            ReadQueueParameterInt(
                item,
                "predicted_output_additional_consumed_item_count");
        var anvilReforgeUtilityMetric =
            ReadQueueParameterString(
                item,
                "anvil_reforge_utility_metric");
        var anvilReforgeCurrentUtility =
            ReadQueueParameterDouble(
                item,
                "anvil_reforge_current_utility");
        var anvilReforgeExpectedUtility =
            ReadQueueParameterDouble(
                item,
                "anvil_reforge_expected_utility");
        var anvilReforgeExpectedUtilityDelta =
            ReadQueueParameterDouble(
                item,
                "anvil_reforge_expected_utility_delta");
        var anvilReforgeImprovementProbability =
            ReadQueueParameterDouble(
                item,
                "anvil_reforge_improvement_probability");
        var relocationIntentId = ReadQueueParameterString(
            item,
            "relocation_intent_id");
        var machineRemovalProjectionFingerprint =
            ReadQueueParameterString(
                item,
                "machine_removal_projection_fingerprint");
        var toolQualifiedItemId = ReadQueueParameterString(
            item,
            "tool_qualified_item_id");
        var recipeName = ReadQueueParameterString(item, "recipe_name");
        var outputQualifiedItemId = ReadQueueParameterString(item, "output_qualified_item_id");
        var outputItemId = ReadQueueParameterString(item, "output_item_id");
        var outputCount = ReadQueueParameterInt(item, "output_count");
        var timesCraftedBefore = ReadQueueParameterInt(item, "times_crafted_before");
        var ingredientRowsJson = ReadQueueParameterString(item, "ingredient_rows_json");
        var craftingSource = ReadQueueParameterString(item, "crafting_source");
        var workbenchAccessPointId = ReadQueueParameterString(item, "workbench_access_point_id");
        var workbenchContainerNodeIdsJson = ReadQueueParameterString(item, "workbench_container_node_ids_json");
        var craftCount = ReadQueueParameterInt(item, "craft_count");
        var cookingReason = ReadQueueParameterString(item, "cooking_reason");
        var cookingSourceId = ReadQueueParameterString(item, "cooking_source_id");
        var cookingSourceKind = ReadQueueParameterString(item, "cooking_source_kind");
        var recipesCookedBefore = ReadQueueParameterInt(item, "recipes_cooked_before");
        var seasoningRowsJson = ReadQueueParameterString(item, "seasoning_rows_json");
        var materialContainerIdsJson = ReadQueueParameterString(item, "material_container_ids_json");
        var expectedOutputOrderData = ReadQueueParameterString(item, "expected_output_order_data");
        var forgeCandidateId = ReadQueueParameterString(item, "forge_candidate_id");
        var forgeOperation = ReadQueueParameterString(item, "forge_operation");
        var forgeReason = ReadQueueParameterString(item, "forge_reason");
        var forgeSourceId = ReadQueueParameterString(item, "forge_source_id");
        var forgeSourceKind = ReadQueueParameterString(item, "forge_source_kind");
        var leftSourceId = ReadQueueParameterString(item, "left_source_id");
        var leftStateJson = ReadQueueParameterString(item, "left_state_json");
        var rightSourceId = ReadQueueParameterString(item, "right_source_id");
        var rightStateJson = ReadQueueParameterString(item, "right_state_json");
        var forgeShardCost = ReadQueueParameterInt(item, "forge_shard_cost");
        var forgeShardRefund = ReadQueueParameterInt(item, "forge_shard_refund");
        var forgeShardCountBefore = ReadQueueParameterInt(item, "forge_shard_count_before");
        var timesEnchantedBefore = ReadQueueParameterInt(item, "times_enchanted_before");
        var timesEnchantedAfter = ReadQueueParameterInt(item, "times_enchanted_after");
        var forgeOutputContractKind = ReadQueueParameterString(item, "forge_output_contract_kind");
        var expectedOutputStateJson = ReadQueueParameterString(item, "expected_output_state_json");
        var randomOutcomeContractJson = ReadQueueParameterString(item, "random_outcome_contract_json");
        var slotIndex = ReadQueueParameterInt(item, "slot_index");
        var bookRuntimeType = ReadQueueParameterString(item, "book_runtime_type");
        var bookCategory = ReadQueueParameterInt(item, "book_category");
        var bookStackBefore = ReadQueueParameterInt(item, "book_stack_before");
        var bookStackAfter = ReadQueueParameterInt(item, "book_stack_after");
        var bookNativeBranch = ReadQueueParameterString(item, "book_native_branch");
        var bookNativeBranchStatus = ReadQueueParameterString(item, "book_native_branch_status");
        var bookContextTagsNativeOrderJson = ReadQueueParameterString(item, "book_context_tags_native_order_json");
        var bookMatchedExperienceTag = ReadQueueParameterString(item, "book_matched_experience_tag");
        var bookSkillLevelDeltasJson = ReadQueueParameterString(item, "book_skill_level_deltas_json");
        var bookNewLevelsBeforeJson = ReadQueueParameterString(item, "book_new_levels_before_json");
        var bookNewLevelsAfterJson = ReadQueueParameterString(item, "book_new_levels_after_json");
        var bookNativeFeedbackCallbacks = ReadQueueParameterString(item, "book_native_feedback_callbacks");
        var bookStatKey = ReadQueueParameterString(item, "book_stat_key");
        var bookStatBefore = ReadQueueParameterString(item, "book_stat_before");
        var bookStatAfter = ReadQueueParameterString(item, "book_stat_after");
        var readABookMailBefore = bool.TryParse(ReadQueueParameterString(item, "read_a_book_mail_before"), out var parsedReadABookMailBefore) ? parsedReadABookMailBefore : (bool?)null;
        var readABookMailAfter = bool.TryParse(ReadQueueParameterString(item, "read_a_book_mail_after"), out var parsedReadABookMailAfter) ? parsedReadABookMailAfter : (bool?)null;
        var wellReadAchievementBefore = bool.TryParse(ReadQueueParameterString(item, "well_read_achievement_before"), out var parsedWellReadAchievementBefore) ? parsedWellReadAchievementBefore : (bool?)null;
        var wellReadAchievementAfter = bool.TryParse(ReadQueueParameterString(item, "well_read_achievement_after"), out var parsedWellReadAchievementAfter) ? parsedWellReadAchievementAfter : (bool?)null;
        var wellReadAchievementWillUnlock = bool.TryParse(ReadQueueParameterString(item, "well_read_achievement_will_unlock"), out var parsedWellReadAchievementWillUnlock) ? parsedWellReadAchievementWillUnlock : (bool?)null;
        var wellReadHatterMailBefore = bool.TryParse(ReadQueueParameterString(item, "well_read_hatter_mail_before"), out var parsedWellReadHatterMailBefore) ? parsedWellReadHatterMailBefore : (bool?)null;
        var wellReadHatterMailAfter = bool.TryParse(ReadQueueParameterString(item, "well_read_hatter_mail_after"), out var parsedWellReadHatterMailAfter) ? parsedWellReadHatterMailAfter : (bool?)null;
        var wellReadDialogueEventSeenBefore = bool.TryParse(ReadQueueParameterString(item, "well_read_dialogue_event_seen_before"), out var parsedWellReadDialogueEventSeenBefore) ? parsedWellReadDialogueEventSeenBefore : (bool?)null;
        var wellReadDialogueEventSeenAfter = bool.TryParse(ReadQueueParameterString(item, "well_read_dialogue_event_seen_after"), out var parsedWellReadDialogueEventSeenAfter) ? parsedWellReadDialogueEventSeenAfter : (bool?)null;
        var wellReadUiSoundPlatformCallbacks = ReadQueueParameterString(item, "well_read_ui_sound_platform_callbacks");
        var cookingRecipesAddedJson = ReadQueueParameterString(item, "cooking_recipes_added_json");
        var cookingRecipesAddedCount = ReadQueueParameterInt(item, "cooking_recipes_added_count");
        var secretNoteRuntimeType = ReadQueueParameterString(item, "secret_note_runtime_type");
        var secretNoteStackBefore = ReadQueueParameterInt(item, "secret_note_stack_before");
        var secretNoteStackAfter = ReadQueueParameterInt(item, "secret_note_stack_after");
        var secretNoteIsJournal = ReadNullableBoolQueueParameter(item, "secret_note_is_journal");
        var secretNoteJournalIndex = ReadQueueParameterInt(item, "secret_note_journal_index");
        var secretNoteTotalCount = ReadQueueParameterInt(item, "secret_note_total_count");
        var secretNoteUnseenIdsNativeOrderJson = ReadQueueParameterString(item, "secret_note_unseen_ids_native_order_json");
        var secretNoteUnseenCount = ReadQueueParameterInt(item, "secret_note_unseen_count");
        var secretNoteSelectionKind = ReadQueueParameterString(item, "secret_note_selection_kind");
        var secretNoteSelectedId = ReadQueueParameterInt(item, "secret_note_selected_id");
        var secretNoteContentSha256 = ReadQueueParameterString(item, "secret_note_content_sha256");
        var secretNoteDisplayKind = ReadQueueParameterString(item, "secret_note_display_kind");
        var secretNoteExpectedImage = ReadQueueParameterInt(item, "secret_note_expected_image");
        var secretNoteExpectedWhichBackground = ReadQueueParameterInt(item, "secret_note_expected_which_bg");
        var secretNoteExpectedQuestId = ReadQueueParameterString(item, "secret_note_expected_quest_id");
        var secretNoteExpectedQuestPresentBefore = ReadNullableBoolQueueParameter(item, "secret_note_expected_quest_present_before");
        var secretNoteExpectedQuestPresentAfter = ReadNullableBoolQueueParameter(item, "secret_note_expected_quest_present_after");
        var secretNoteProjectionFingerprint = ReadQueueParameterString(item, "secret_note_projection_fingerprint");
        var secretNoteNativeContract = ReadQueueParameterString(item, "secret_note_native_contract");
        var fishingLocationId = ReadQueueParameterString(item, "location_id");
        var fishingStandTileX = ReadQueueParameterInt(item, "stand_tile_x");
        var fishingStandTileY = ReadQueueParameterInt(item, "stand_tile_y");
        var interactionTileX = ReadQueueParameterInt(item, "interaction_tile_x");
        var interactionTileY = ReadQueueParameterInt(item, "interaction_tile_y");
        var fishingBobberTileX = ReadQueueParameterInt(item, "bobber_tile_x");
        var fishingBobberTileY = ReadQueueParameterInt(item, "bobber_tile_y");
        var fishingRodSlotIndex = ReadQueueParameterInt(item, "rod_slot_index");
        var fishingRuleKey = ReadQueueParameterString(item, "rule_key");
        var fishingExpectedQualifiedItemId = ReadQueueParameterString(item, "expected_qualified_item_id");
        var fishingOutcomeDistributionComplete = bool.TryParse(ReadQueueParameterString(item, "outcome_distribution_complete"), out var parsedFishingDistributionComplete) && parsedFishingDistributionComplete;
        var fishingOutcomeDistributionJson = ReadQueueParameterString(item, "outcome_distribution_json");
        var fishingPossibleQualifiedItemIdsJson = ReadQueueParameterString(item, "possible_qualified_item_ids_json");
        var fishingOutcomeProbabilityStatus = ReadQueueParameterString(item, "outcome_probability_status");
        var fishingRewardMenuSource = ReadQueueParameterInt(item, "fishing_reward_menu_source");
        var fishingRewardMenuContextType = ReadQueueParameterString(item, "fishing_reward_menu_context_type");
        var fishingRewardMenuSlotIndex = ReadQueueParameterInt(item, "fishing_reward_menu_slot_index");
        var fishingRewardQualifiedItemId = ReadQueueParameterString(item, "fishing_reward_qualified_item_id");
        var fishingRewardStackBefore = ReadQueueParameterInt(item, "fishing_reward_stack_before");
        var fishingRewardQuality = ReadQueueParameterInt(item, "fishing_reward_quality");
        var fishingRewardPendingCountBefore = ReadQueueParameterInt(item, "fishing_reward_pending_count_before");
        var fishingRewardRequiresDiscard = ReadNullableBoolQueueParameter(item, "fishing_reward_requires_discard");
        var fishingRewardDiscardSlotIndex = ReadQueueParameterInt(item, "fishing_reward_discard_slot_index");
        var fishingRewardDiscardQualifiedItemId = ReadQueueParameterString(item, "fishing_reward_discard_qualified_item_id");
        var fishingRewardDiscardStackBefore = ReadQueueParameterInt(item, "fishing_reward_discard_stack_before");
        var fishingRewardDiscardQuality = ReadQueueParameterInt(item, "fishing_reward_discard_quality");
        var fishingRewardDiscardAuthorization = ReadQueueParameterString(item, "fishing_reward_discard_authorization");
        if (targetTileX.HasValue && targetTileY.HasValue)
        {
            executionRequest.TargetTileX = targetTileX.Value;
            executionRequest.TargetTileY = targetTileY.Value;
        }
        if (!string.IsNullOrWhiteSpace(targetRuntimeType))
        {
            executionRequest.TargetRuntimeType = targetRuntimeType;
        }
        if (!string.IsNullOrWhiteSpace(targetRuntimeIdentity))
        {
            executionRequest.TargetRuntimeIdentity = targetRuntimeIdentity;
        }
        if (!string.IsNullOrWhiteSpace(targetName))
        {
            executionRequest.TargetName = targetName;
        }
        if (maxAttacks.HasValue)
        {
            executionRequest.MaxAttacks = maxAttacks.Value;
        }
        if (!string.IsNullOrWhiteSpace(requiredWeaponEnchantmentRuntimeType))
        {
            executionRequest.RequiredWeaponEnchantmentRuntimeType = requiredWeaponEnchantmentRuntimeType;
        }
        if (combatWeaponSlotIndex.HasValue)
        {
            executionRequest.CombatWeaponSlotIndex = combatWeaponSlotIndex.Value;
        }
        executionRequest.CombatMethod = combatMethod;
        executionRequest.CombatTerminalState = combatTerminalState;
        if (!string.IsNullOrWhiteSpace(combatIntent))
        {
            executionRequest.CombatIntent = combatIntent;
        }
        executionRequest.SlingshotSlotIndex = slingshotSlotIndex;
        executionRequest.SlingshotAmmoQualifiedItemId = slingshotAmmoQualifiedItemId;
        if (direction.HasValue)
        {
            executionRequest.Direction = direction.Value;
        }
        if (waitTicks.HasValue)
        {
            executionRequest.WaitTicks = waitTicks.Value;
        }
        executionRequest.WaitUntilTime = waitUntilTime;
        executionRequest.WaitMaxSlices = waitMaxSlices;
        executionRequest.SleepResumeMode = sleepResumeMode;
        if (maxCrops.HasValue)
        {
            executionRequest.MaxCrops = maxCrops.Value;
        }
        if (maxMovementTiles.HasValue)
        {
            executionRequest.MaxMovementTiles = maxMovementTiles.Value;
        }
        mining.ApplyTo(executionRequest);
        executionRequest.ExpectedHealthCost = expectedHealthCost;
        executionRequest.ExpectedHealthAfter = expectedHealthAfter;
        executionRequest.RetreatReason = miningStepReason;
        if (safeSlotIndex.HasValue)
        {
            executionRequest.SafeSlotIndex = safeSlotIndex.Value;
        }
        if (restoreSlotIndex.HasValue)
        {
            executionRequest.RestoreSlotIndex = restoreSlotIndex.Value;
        }
        if (wateringCanSlotIndex.HasValue)
        {
            executionRequest.WateringCanSlotIndex = wateringCanSlotIndex.Value;
        }
        if (toolSlotIndex.HasValue)
        {
            executionRequest.ToolSlotIndex = toolSlotIndex.Value;
        }
        executionRequest.RequiredToolKind = requiredToolKind;
        executionRequest.ClearCompletionMode = clearCompletionMode;
        executionRequest.ExpectedTreeHasMossBefore = expectedTreeHasMossBefore;
        executionRequest.ExpectedTreeHasMossAfter = expectedTreeHasMossAfter;
        executionRequest.ExpectedTreeGrowthStageBefore = expectedTreeGrowthStageBefore;
        executionRequest.ExpectedTreeGrowthStageAfter = expectedTreeGrowthStageAfter;
        executionRequest.ExpectedTreeHealthBefore = expectedTreeHealthBefore;
        executionRequest.ExpectedTreeHealthAfter = expectedTreeHealthAfter;
        executionRequest.ExpectedMossHarvestedBefore = expectedMossHarvestedBefore;
        executionRequest.ExpectedMossHarvestedAfter = expectedMossHarvestedAfter;
        executionRequest.MossHarvestProjectionStatus = mossHarvestProjectionStatus;
        executionRequest.MossHarvestNativeContract = mossHarvestNativeContract;
        executionRequest.PanUpgradeLevel = panUpgradeLevel;
        executionRequest.PanEnchantmentsJson = panEnchantmentsJson;
        executionRequest.ClickPixelX = clickPixelX;
        executionRequest.ClickPixelY = clickPixelY;
        executionRequest.ExpectedTimesPannedBefore = expectedTimesPannedBefore;
        executionRequest.ExpectedTimesPannedAfter = expectedTimesPannedAfter;
        executionRequest.ExpectedMiningExperienceBefore = expectedMiningExperienceBefore;
        executionRequest.ExpectedMiningExperienceDelta = expectedMiningExperienceDelta;
        executionRequest.ExpectedMiningExperienceAfter = expectedMiningExperienceAfter;
        executionRequest.ExpectedForagingExperienceBefore = expectedForagingExperienceBefore;
        executionRequest.ExpectedForagingExperienceDelta = expectedForagingExperienceDelta;
        executionRequest.ExpectedForagingExperienceAfter = expectedForagingExperienceAfter;
        executionRequest.ExpectedFarmingExperienceDelta = expectedFarmingExperienceDelta;
        executionRequest.PostUseOrePanPointStatus = postUseOrePanPointStatus;
        executionRequest.PostUseRespawnAttempts = postUseRespawnAttempts;
        executionRequest.ClearOutputProjectionStatus = clearOutputProjectionStatus;
        executionRequest.ClearOutputItemsJson = clearOutputItemsJson;
        executionRequest.ExpectedOutputItemsJson = expectedOutputItemsJson;
        executionRequest.FruitTreeId = fruitTreeId;
        executionRequest.ExpectedFruitCountBefore = expectedFruitCountBefore;
        executionRequest.ExpectedFruitCountAfter = expectedFruitCountAfter;
        executionRequest.FruitTreeProjectionStatus = fruitTreeProjectionStatus;
        executionRequest.FruitTreeNativeContract = fruitTreeNativeContract;
        executionRequest.TreeProductTreeType = treeProductTreeType;
        executionRequest.ExpectedTreeHasSeedBefore = expectedTreeHasSeedBefore;
        executionRequest.ExpectedTreeHasSeedAfter = expectedTreeHasSeedAfter;
        executionRequest.ExpectedTreeWasShakenTodayBefore = expectedTreeWasShakenTodayBefore;
        executionRequest.ExpectedTreeWasShakenTodayAfter = expectedTreeWasShakenTodayAfter;
        executionRequest.TreeProductOutputDomainJson = treeProductOutputDomainJson;
        executionRequest.TreeProductOutputDomainContract = treeProductOutputDomainContract;
        executionRequest.TreeProductProjectionStatus = treeProductProjectionStatus;
        executionRequest.TreeProductNativeContract = treeProductNativeContract;
        executionRequest.TreeChopTreeType = treeChopTreeType;
        executionRequest.TreeChopDataContractStatus = treeChopDataContractStatus;
        executionRequest.TreeChopProtectionStatus = treeChopProtectionStatus;
        executionRequest.TreeChopProjectionStatus = treeChopProjectionStatus;
        executionRequest.TreeChopOutputDomainContract = treeChopOutputDomainContract;
        executionRequest.TreeChopGuaranteedMinimumOutputsJson = treeChopGuaranteedMinimumOutputsJson;
        executionRequest.TreeChopOutputDomainJson = treeChopOutputDomainJson;
        executionRequest.TreeChopNativeContract = treeChopNativeContract;
        executionRequest.ExpectedTreePresentAfter = expectedTreePresentAfter;
        executionRequest.ExpectedTreesChoppedBefore = expectedTreesChoppedBefore;
        executionRequest.ExpectedTreesChoppedDelta = expectedTreesChoppedDelta;
        executionRequest.ExpectedTreesChoppedAfter = expectedTreesChoppedAfter;
        executionRequest.GarbageCanAction = garbageCanAction;
        executionRequest.GarbageCanId = garbageCanId;
        executionRequest.ExpectedCheckedTodayBefore = expectedCheckedTodayBefore;
        executionRequest.ExpectedCheckedTodayAfter = expectedCheckedTodayAfter;
        executionRequest.ExpectedTrashCansCheckedBefore = expectedTrashCansCheckedBefore;
        executionRequest.ExpectedTrashCansCheckedDelta = expectedTrashCansCheckedDelta;
        executionRequest.ExpectedDailyLuck = expectedDailyLuck;
        executionRequest.ExpectedAlleywayBuffetRead = expectedAlleywayBuffetRead;
        executionRequest.PredictedItemProduced = predictedItemProduced;
        executionRequest.SelectedEntryId = selectedEntryId;
        executionRequest.SelectedIgnoreBaseChance = selectedIgnoreBaseChance;
        executionRequest.SelectedMegaSuccess = selectedMegaSuccess;
        executionRequest.SelectedDoubleMegaSuccess = selectedDoubleMegaSuccess;
        executionRequest.OutputDelivery = outputDelivery;
        executionRequest.ExpectedOutputJson = expectedOutputJson;
        executionRequest.ReactingNpcJson = reactingNpcJson;
        executionRequest.GarbageCanDataPayloadSha256 = garbageCanDataPayloadSha256;
        executionRequest.GarbageCanDataContractStatus = garbageCanDataContractStatus;
        executionRequest.GarbageCanPredictionStatus = garbageCanPredictionStatus;
        executionRequest.GarbageCanProjectionFingerprint = garbageCanProjectionFingerprint;
        executionRequest.GarbageCanNativeContract = garbageCanNativeContract;
        executionRequest.ExpectedOutputQuality = expectedOutputQuality;
        executionRequest.ExpectedAnimalCrackerMultiplier = expectedAnimalCrackerMultiplier;
        executionRequest.ExpectedEnergyDelta = expectedEnergyDelta;
        executionRequest.ExpectedFriendshipBefore = expectedFriendshipBefore;
        executionRequest.ExpectedFriendshipAfter = expectedFriendshipAfter;
        executionRequest.ExpectedLastPetDayBefore = expectedLastPetDayBefore;
        executionRequest.ExpectedLastPetDayBeforeMissing = expectedLastPetDayBeforeText == "missing";
        executionRequest.ExpectedLastPetDayAfter = expectedLastPetDayAfter;
        executionRequest.ExpectedTimesPetBefore = expectedTimesPetBefore;
        executionRequest.ExpectedTimesPetAfter = expectedTimesPetAfter;
        executionRequest.ExpectedGrantedFriendshipBefore = expectedGrantedFriendshipBefore;
        executionRequest.ExpectedGrantedFriendshipAfter = expectedGrantedFriendshipAfter;
        executionRequest.ExpectedPetLoveMailBefore = expectedPetLoveMailBefore;
        executionRequest.ExpectedPetLoveMailAfter = expectedPetLoveMailAfter;
        executionRequest.ExpectedMarniePetAdoptionMailBeforeOrPending = expectedMarniePetAdoptionMailBeforeOrPending;
        executionRequest.ExpectedMarniePetAdoptionMailAfterOrPending = expectedMarniePetAdoptionMailAfterOrPending;
        executionRequest.PetGiftTriggerExpected = petGiftTriggerExpected;
        executionRequest.PetGiftSelectionStatus = petGiftSelectionStatus;
        executionRequest.ExpectedBowlWateredBefore = expectedBowlWateredBefore;
        executionRequest.ExpectedBowlWateredAfter = expectedBowlWateredAfter;
        executionRequest.ExpectedWaterBefore = expectedWaterBefore;
        executionRequest.ExpectedWaterAfter = expectedWaterAfter;
        executionRequest.ExpectedWateringCanBottomless = expectedWateringCanBottomless;
        executionRequest.ExpectedNextDayFriendshipAfter = expectedNextDayFriendshipAfter;
        executionRequest.ExpectedNextDayPetLoveMail = expectedNextDayPetLoveMail;
        executionRequest.ExpectedNextDayMarniePetAdoptionMail = expectedNextDayMarniePetAdoptionMail;
        executionRequest.DelayedSettlement = delayedSettlement;
        executionRequest.InventorySlotIndex = inventorySlotIndex;
        executionRequest.CropSeedPlantingVersion = ReadQueueParameterInt(item, "crop_seed_planting_version");
        executionRequest.SeedInventoryQuality = ReadQueueParameterInt(item, "seed_inventory_quality");
        executionRequest.DonationTileX = donationTileX;
        executionRequest.DonationTileY = donationTileY;
        executionRequest.ExpectedStackBefore = expectedStackBefore;
        executionRequest.ExpectedStackAfter = expectedStackAfter;
        executionRequest.ExpectedDonatedCountBefore = expectedDonatedCountBefore;
        executionRequest.ExpectedDonatedCountAfter = expectedDonatedCountAfter;
        executionRequest.MuseumTotalDonatableItems = museumTotalDonatableItems;
        executionRequest.ExpectedCollectionCompleteAfter = expectedCollectionCompleteAfter;
        executionRequest.ExpectedCompleteCollectionAchievementAfter = expectedCompleteCollectionAchievementAfter;
        executionRequest.FieldGuideQuestPresentBefore = fieldGuideQuestPresentBefore;
        executionRequest.FieldGuideQuestCompletedBefore = fieldGuideQuestCompletedBefore;
        executionRequest.ExpectedFieldGuideQuestCompletedAfter = expectedFieldGuideQuestCompletedAfter;
        executionRequest.PendingRewardIdsBeforeJson = pendingRewardIdsBeforeJson;
        executionRequest.PendingRewardIdsAfterJson = pendingRewardIdsAfterJson;
        executionRequest.NewlyPendingRewardIdsJson = newlyPendingRewardIdsJson;
        executionRequest.AutoAppliedRewardIdsJson = autoAppliedRewardIdsJson;
        executionRequest.AutoAppliedRewardActionsJson = autoAppliedRewardActionsJson;
        executionRequest.RewardProjectionStatus = rewardProjectionStatus;
        executionRequest.RustyKeyDonationThreshold = rustyKeyDonationThreshold;
        executionRequest.ReachesRustyKeyThreshold = reachesRustyKeyThreshold;
        executionRequest.RustyKeyRewardAction = rustyKeyRewardAction;
        executionRequest.RouteState = routeState;
        executionRequest.PurchaseKind = purchaseKind;
        executionRequest.JoinActionRaw = joinActionRaw;
        executionRequest.ProjectId = projectId;
        executionRequest.ButtonNumber = buttonNumber;
        executionRequest.CcMailId = ccMailId;
        executionRequest.JojaMailId = jojaMailId;
        executionRequest.ExpectedMoneyBefore = expectedMoneyBefore;
        executionRequest.Price = optionId == "executor.traverse_connector" &&
            string.Equals(connectorKind, "native_bus_transport", StringComparison.OrdinalIgnoreCase)
            ? ReadQueueParameterInt(item, "native_bus_ticket_price")
            : price;
        executionRequest.ExpectedMoneyAfter = expectedMoneyAfter;
        executionRequest.ExpectedMailForTomorrow = expectedMailForTomorrow;
        executionRequest.ExpectedGreetingBefore = expectedGreetingBefore;
        executionRequest.ExpectedGreetingAfter = expectedGreetingAfter;
        executionRequest.RequiredEventId = requiredEventId;
        executionRequest.NativeContract = nativeContract;
        executionRequest.ExpectedHouseUpgradeLevelBefore = expectedHouseUpgradeLevelBefore;
        executionRequest.ExpectedHouseUpgradeLevelAfterConstruction = expectedHouseUpgradeLevelAfterConstruction;
        executionRequest.ExpectedDaysUntilHouseUpgradeBefore = expectedDaysUntilHouseUpgradeBefore;
        executionRequest.ExpectedDaysUntilHouseUpgradeAfter = expectedDaysUntilHouseUpgradeAfter;
        if (optionId == "executor.purchase_farmhouse_upgrade" &&
            ReadQueueParameterString(item, "farmhouse_upgrade_material_stacks_json") is { Length: > 0 } houseStacks)
            executionRequest.FarmhouseUpgradeMaterialStacksJson = houseStacks;
        executionRequest.ConstructionBuildingType = constructionBuildingType;
        executionRequest.ConstructionProjectKind = constructionProjectKind;
        executionRequest.ConstructionUpgradeFromBuildingType = constructionUpgradeFromBuildingType;
        executionRequest.ConstructionBuildDays = constructionBuildDays;
        executionRequest.ConstructionMaterialsJson = constructionMaterialsJson;
        executionRequest.PlacementLocationId = placementLocationId;
        executionRequest.PlacementVerification = placementVerification;
        executionRequest.ConstructionPurpose = constructionPurpose;
        executionRequest.ConstructionReason = constructionReason;
        executionRequest.ConstructionBuilder = constructionBuilder;
        executionRequest.BuilderActionRaw = builderActionRaw;
        executionRequest.ExpectedAnimalDoorOpenBefore = expectedAnimalDoorOpenBefore;
        executionRequest.ExpectedAnimalDoorOpenAfter = expectedAnimalDoorOpenAfter;
        executionRequest.AppearanceReason = appearanceReason;
        executionRequest.BuildingIdentity = buildingIdentity;
        executionRequest.BuildingLocationId = buildingLocationId;
        executionRequest.BuildingType = buildingType;
        executionRequest.CurrentSkinKey = currentSkinKey;
        executionRequest.CurrentSkinId = currentSkinId;
        executionRequest.CurrentSkinIndex = currentSkinIndex;
        executionRequest.TargetSkinKey = targetSkinKey;
        executionRequest.TargetSkinId = targetSkinId;
        executionRequest.TargetSkinIndex = targetSkinIndex;
        executionRequest.AvailableSkinCount = availableSkinCount;
        executionRequest.AvailableSkinKeysJson = availableSkinKeysJson;
        executionRequest.ShortestClickDirection = shortestClickDirection;
        executionRequest.ShortestClickCount = shortestClickCount;
        executionRequest.EntryRoute = entryRoute;
        executionRequest.SkinChangeResetsAllPaintColorsToDefault = resetsPaintColors;
        executionRequest.PaintDataKey = paintDataKey;
        executionRequest.PaintRegionCount = paintRegionCount;
        executionRequest.PaintRegionIndex = paintRegionIndex;
        executionRequest.PaintRegionId = paintRegionId;
        executionRequest.CurrentPaintDefault = currentPaintDefault;
        executionRequest.CurrentPaintHue = currentPaintHue;
        executionRequest.CurrentPaintSaturation = currentPaintSaturation;
        executionRequest.CurrentPaintLightness = currentPaintLightness;
        executionRequest.PaintHueMin = paintHueMin;
        executionRequest.PaintHueMax = paintHueMax;
        executionRequest.PaintSaturationMin = paintSaturationMin;
        executionRequest.PaintSaturationMax = paintSaturationMax;
        executionRequest.PaintLightnessMin = paintLightnessMin;
        executionRequest.PaintLightnessMax = paintLightnessMax;
        executionRequest.NativePaintSliderLogicalWidth = nativePaintSliderLogicalWidth;
        executionRequest.PaintTargetMode = paintTargetMode;
        executionRequest.TargetPaintHue = targetPaintHue;
        executionRequest.TargetPaintSaturation = targetPaintSaturation;
        executionRequest.TargetPaintLightness = targetPaintLightness;
        executionRequest.BundleDataKey = bundleDataKey;
        executionRequest.RewardClaimMode = rewardClaimMode;
        executionRequest.CommunityCenterNoteTileX = communityCenterNoteTileX;
        executionRequest.CommunityCenterNoteTileY = communityCenterNoteTileY;
        executionRequest.BundleId = bundleId;
        executionRequest.BundleAreaId = bundleAreaId;
        executionRequest.BundleAreaName = bundleAreaName;
        executionRequest.BundleIngredientIndex = bundleIngredientIndex;
        executionRequest.ExpectedItemQuality = expectedItemQuality;
        executionRequest.RequiredStack = requiredStack;
        executionRequest.InventoryItemTotalBefore = inventoryItemTotalBefore;
        executionRequest.InventoryItemTotalAfter = inventoryItemTotalAfter;
        executionRequest.BundleRequiredSlotCount = bundleRequiredSlotCount;
        executionRequest.ExpectedBundleCompletedCountBefore = expectedBundleCompletedCountBefore;
        executionRequest.ExpectedBundleCompletedCountAfter = expectedBundleCompletedCountAfter;
        executionRequest.ExpectedBundleCompleteAfter = expectedBundleCompleteAfter;
        executionRequest.ExpectedBundleRewardAvailableAfter = expectedBundleRewardAvailableAfter;
        executionRequest.ExpectedCompleteBundleCountAfter = expectedCompleteBundleCountAfter;
        executionRequest.CompletesArea = completesArea;
        executionRequest.ExpectedAreaCompleteAfter = expectedAreaCompleteAfter;
        executionRequest.AreaCompletionMailId = areaCompletionMailId;
        executionRequest.ExpectedAreaCompletionMailPendingAfter = expectedAreaCompletionMailPendingAfter;
        executionRequest.ExpectedBulletinThankYouPendingAfter = expectedBulletinThankYouPendingAfter;
        executionRequest.ExpectedAllAreasCompleteAfter = expectedAllAreasCompleteAfter;
        executionRequest.NewlyAppearingNoteAreaIdsJson = newlyAppearingNoteAreaIdsJson;
        executionRequest.ExpectedStatIncrementsJson = expectedStatIncrementsJson;
        executionRequest.ExpectedSkillId = expectedSkillId;
        executionRequest.ExpectedSkillExperienceDelta = expectedSkillExperienceDelta;
        executionRequest.ExpectedSkillExperienceDeltasJson = expectedSkillExperienceDeltasJson;
        executionRequest.ExpectedMasteryExperienceDelta = expectedMasteryExperienceDelta;
        executionRequest.ExpectedStardropMaxStaminaDelta = expectedStardropMaxStaminaDelta;
        executionRequest.RewardBranch = rewardBranch;
        executionRequest.NativeGainExperienceCallAmount = nativeGainExperienceCallAmount;
        executionRequest.BuildingTileX = buildingTileX;
        executionRequest.BuildingTileY = buildingTileY;
        executionRequest.FishTypeItemId = fishTypeItemId;
        executionRequest.ExpectedFishCount = expectedFishCount;
        executionRequest.ExpectedMaximumOccupantsBefore = expectedMaximumOccupantsBefore;
        executionRequest.ExpectedMaximumOccupantsAfter = expectedMaximumOccupantsAfter;
        executionRequest.ExpectedLastUnlockedPopulationGateBefore = expectedLastUnlockedPopulationGateBefore;
        executionRequest.ExpectedLastUnlockedPopulationGateAfter = expectedLastUnlockedPopulationGateAfter;
        executionRequest.ExpectedDaysSinceSpawnBefore = expectedDaysSinceSpawnBefore;
        executionRequest.ExpectedDaysSinceSpawnAfter = expectedDaysSinceSpawnAfter;
        executionRequest.ExpectedNeededItemCountAfter = expectedNeededItemCountAfter;
        executionRequest.ExpectedHasCompletedRequestAfter = expectedHasCompletedRequestAfter;
        executionRequest.RequestItemRuntimeType = requestItemRuntimeType;
        executionRequest.RequestItemToolbarSlotsJson = requestItemToolbarSlotsJson;
        if (optionId == "executor.complete_fish_pond_request" &&
            ReadQueueParameterString(item, FishPondRequestAllocation.CountsParameter) is { Length: > 0 } fishPondCounts)
            executionRequest.RequestItemTakeCountsJson = fishPondCounts;
        executionRequest.NativeReceiptCallbacksStatus = nativeReceiptCallbacksStatus;
        executionRequest.ExpectedContainerBaitQualifiedItemId = expectedContainerBaitQualifiedItemId;
        executionRequest.ExpectedContainerBaitUnitStateSha256 = expectedContainerBaitUnitStateSha256;
        executionRequest.ExpectedContainerOwnerPlayerIdBefore = expectedContainerOwnerPlayerIdBefore;
        executionRequest.ExpectedContainerOwnerPlayerIdAfter = expectedContainerOwnerPlayerIdAfter;
        executionRequest.BaitRuntimeType = baitRuntimeType;
        executionRequest.BaitQuality = baitQuality;
        executionRequest.ExpectedFishCollectionEligible = expectedFishCollectionEligible;
        executionRequest.ExpectedFishCaughtCountBefore = expectedFishCaughtCountBefore;
        executionRequest.ExpectedFishCaughtCountAfter = expectedFishCaughtCountAfter;
        executionRequest.ExpectedFishCaughtMaxSizeBefore = expectedFishCaughtMaxSizeBefore;
        executionRequest.ExpectedCatchSizeMin = expectedCatchSizeMin;
        executionRequest.ExpectedCatchSizeMax = expectedCatchSizeMax;
        executionRequest.CatchSizeProjectionStatus = catchSizeProjectionStatus;
        executionRequest.ArtifactSpotsDugBefore = artifactSpotsDugBefore;
        executionRequest.ArtifactSpotsDugDelta = artifactSpotsDugDelta;
        executionRequest.ArtifactSpotsDugExpectedAfter = artifactSpotsDugExpectedAfter;
        executionRequest.ClearTerrainFeatureExpectedAfter = clearTerrainFeatureExpectedAfter;
        executionRequest.DefenseBookMailBefore = defenseBookMailBefore;
        executionRequest.DefenseBookMailExpectedAfter = defenseBookMailExpectedAfter;
        executionRequest.ResourceClumpTileX = resourceClumpTileX;
        executionRequest.ResourceClumpTileY = resourceClumpTileY;
        executionRequest.ResourceClumpWidth = resourceClumpWidth;
        executionRequest.ResourceClumpHeight = resourceClumpHeight;
        executionRequest.ResourceClumpParentSheetIndex = resourceClumpParentSheetIndex;
        if (!string.IsNullOrWhiteSpace(interactionKind))
        {
            executionRequest.InteractionKind = interactionKind;
        }
        if (!string.IsNullOrWhiteSpace(expectedActionType))
        {
            executionRequest.ExpectedActionType = expectedActionType;
        }
        executionRequest.SocialContinuationDialogueRecovery = socialContinuationDialogueRecovery;
        executionRequest.ExpectedMenuTypeAfterDialogue = expectedMenuTypeAfterDialogue;
        executionRequest.ProfessionChoiceId = professionChoiceId;
        executionRequest.ProfessionChoiceSource = professionChoiceSource;
        executionRequest.DwarfStatuePowerId = dwarfStatuePowerId;
        executionRequest.DwarfStatuePowerSource = dwarfStatuePowerSource;
        executionRequest.DwarfStatueMenuIndex = dwarfStatueMenuIndex;
        executionRequest.DwarfStatueBuffId = dwarfStatueBuffId;
        executionRequest.DwarfStatueDisplayText = dwarfStatueDisplayText;
        executionRequest.DwarfStatueEffectKind = dwarfStatueEffectKind;
        executionRequest.DwarfStatueExactEffect = dwarfStatueExactEffect;
        executionRequest.DwarfStatueOfferedPowerIdsCsv = dwarfStatueOfferedPowerIdsCsv;
        executionRequest.DwarfStatueDaysPlayed = dwarfStatueDaysPlayed;
        executionRequest.StatueBlessingId = statueBlessingId;
        executionRequest.StatueBlessingBuffId = statueBlessingBuffId;
        executionRequest.StatueBlessingEffectKind = statueBlessingEffectKind;
        executionRequest.StatueBlessingExactEffect = statueBlessingExactEffect;
        executionRequest.StatueBlessingDaysPlayed = statueBlessingDaysPlayed;
        executionRequest.StatueBlessingRandomUpperBoundExclusive = statueBlessingRandomUpperBoundExclusive;
        BindNativeObjectExecutionRequest(executionRequest, item);
        if (!string.IsNullOrWhiteSpace(connectorKind))
        {
            executionRequest.ConnectorKind = connectorKind;
        }
        if (!string.IsNullOrWhiteSpace(expectedTargetLocation))
        {
            executionRequest.ExpectedTargetLocation = expectedTargetLocation;
        }
        if (expectedArrivalTileX.HasValue && expectedArrivalTileY.HasValue)
        {
            executionRequest.ExpectedArrivalTileX = expectedArrivalTileX.Value;
            executionRequest.ExpectedArrivalTileY = expectedArrivalTileY.Value;
        }
        if (!string.IsNullOrWhiteSpace(shopItemId))
        {
            executionRequest.ShopItemId = shopItemId;
        }
        if (!string.IsNullOrWhiteSpace(qualifiedItemId))
        {
            executionRequest.QualifiedItemId = qualifiedItemId;
        }
        if (!string.IsNullOrWhiteSpace(itemId))
        {
            executionRequest.ItemId = itemId;
        }
        if (quantity.HasValue)
        {
            executionRequest.Quantity = quantity.Value;
        }
        if (maxUnitPrice.HasValue)
        {
            executionRequest.MaxUnitPrice = maxUnitPrice.Value;
        }
        if (expectedUnitPrice.HasValue)
        {
            executionRequest.ExpectedUnitPrice = expectedUnitPrice.Value;
        }
        if (!string.IsNullOrWhiteSpace(expectedStockId))
        {
            executionRequest.ExpectedStockId = expectedStockId;
        }
        if (expectedOutputStack.HasValue)
        {
            executionRequest.ExpectedOutputStack =
                expectedOutputStack.Value;
        }
        dialogue.ApplyTo(executionRequest);
        if (optionId is "executor.buy_shop_item" or "executor.close_menu" &&
            ReadQueueParameterString(item, "continuation.seed_counter_remaining").Length > 0)
        {
            var marker = ReadQueueParameterString(item, "continuation.seed_purchase_marker");
            var shop = ReadQueueParameterString(item, "continuation.shop_id");
            if (string.IsNullOrWhiteSpace(marker) || string.IsNullOrWhiteSpace(shop) ||
                ReadQueueParameterString(item, "continuation.option_id") != "economy.buy_supplies" ||
                ReadQueueParameterInt(item, "continuation.seed_counter_remaining") is not int remaining || remaining < 1 ||
                ReadQueueParameterInt(item, "continuation.seed_counter_balance") is not int balance || balance <= 0 ||
                (optionId == "executor.close_menu" ? remaining != 1 : executionRequest.ExpectedShopId != shop))
                throw new InvalidDataException("Owned seed counter request lost its original binding.");
            executionRequest.ExpectedShopId = shop;
            executionRequest.OwnedSeedCounter = new()
            {
                Marker = marker, PreviousMarker = ReadQueueParameterString(item, "continuation.seed_counter_previous"),
                RemainingBefore = remaining, MoneyBefore = balance
            };
        }
        executionRequest.ExpectedMenuTypeAfter = expectedMenuTypeAfter;
        executionRequest.AnimalTypeId = animalTypeId;
        executionRequest.PossibleActualTypeIdsJson = possibleActualTypeIdsJson;
        executionRequest.AnimalPurchaseTargetLocationId = animalPurchaseTargetLocationId;
        executionRequest.AnimalHomeBuildingType = animalHomeBuildingType;
        executionRequest.AnimalHomeBuildingTileX = animalHomeBuildingTileX;
        executionRequest.AnimalHomeBuildingTileY = animalHomeBuildingTileY;
        executionRequest.AnimalHomeIndoorLocationId = animalHomeIndoorLocationId;
        executionRequest.GeneratedAnimalName = generatedAnimalName;
        executionRequest.ExpectedAnimalHomeOccupantCountBefore = expectedAnimalHomeOccupantCountBefore;
        executionRequest.ExpectedAnimalHomeCapacity = expectedAnimalHomeCapacity;
        executionRequest.AnimalPurchaseCandidateIdentitySha256 = animalPurchaseCandidateIdentitySha256;
        executionRequest.AnimalManagementIntent = animalManagementIntent;
        executionRequest.AnimalManagementReason = animalManagementReason;
        executionRequest.ManagedAnimalId = managedAnimalId;
        executionRequest.ExpectedAnimalNameBefore = expectedAnimalNameBefore;
        executionRequest.TargetName = targetAnimalName;
        executionRequest.AnimalManagementRequiresInitialPet = animalManagementRequiresInitialPet;
        executionRequest.ExpectedAllowReproductionBefore = expectedAllowReproductionBefore;
        executionRequest.TargetAllowReproduction = targetAllowReproduction;
        executionRequest.ExpectedAnimalSellPrice = expectedAnimalSellPrice;
        executionRequest.ConfirmIrreversibleAnimalSale = confirmIrreversibleAnimalSale;
        executionRequest.ExpectedAnimalHomeBuildingTypeBefore = expectedAnimalHomeBuildingTypeBefore;
        executionRequest.ExpectedAnimalHomeBuildingTileXBefore = expectedAnimalHomeBuildingTileXBefore;
        executionRequest.ExpectedAnimalHomeBuildingTileYBefore = expectedAnimalHomeBuildingTileYBefore;
        executionRequest.TargetAnimalHomeBuildingType = targetAnimalHomeBuildingType;
        executionRequest.TargetAnimalHomeBuildingTileX = targetAnimalHomeBuildingTileX;
        executionRequest.TargetAnimalHomeBuildingTileY = targetAnimalHomeBuildingTileY;
        executionRequest.TargetAnimalHomeIndoorLocationId = targetAnimalHomeIndoorLocationId;
        executionRequest.ExpectedTargetAnimalHomeOccupantCountBefore = expectedTargetAnimalHomeOccupantCountBefore;
        executionRequest.ExpectedTargetAnimalHomeCapacity = expectedTargetAnimalHomeCapacity;
        if (!string.IsNullOrWhiteSpace(seedId))
        {
            executionRequest.SeedId = seedId;
        }
        if (!string.IsNullOrWhiteSpace(harvestMethod))
        {
            executionRequest.HarvestMethod = harvestMethod;
        }
        if (!string.IsNullOrWhiteSpace(giantCropId))
        {
            executionRequest.GiantCropId = giantCropId;
        }
        if (debrisIndex.HasValue)
        {
            executionRequest.DebrisIndex = debrisIndex.Value;
        }
        executionRequest.AcquisitionRouteKind = acquisitionRouteKind;
        executionRequest.AcquisitionRouteOccurrenceId =
            acquisitionRouteOccurrenceId;
        executionRequest.AcquisitionRequiredAmount =
            acquisitionRequiredAmount;
        executionRequest.DeferredPickupSourceKind =
            deferredPickupSourceKind;
        executionRequest.DeferredPickupDebrisItemTotalBefore =
            deferredPickupDebrisItemTotalBefore;
        executionRequest.DeferredPickupGuaranteedMinimumQuantity =
            deferredPickupGuaranteedMinimumQuantity;
        executionRequest.DeferredPickupMinimumQuality =
            deferredPickupMinimumQuality;
        if (inputSlotIndex.HasValue)
        {
            executionRequest.InputSlotIndex = inputSlotIndex.Value;
        }
        executionRequest.MachinePredictionContractFingerprint =
            machinePredictionContractFingerprint;
        executionRequest.MachinePredictionTrainingKind =
            machinePredictionTrainingKind;
        executionRequest.MachineOutputDistributionOutcomeKind =
            machineOutputDistributionOutcomeKind;
        executionRequest.PredictedOutputQualifiedItemId =
            predictedOutputQualifiedItemId;
        executionRequest.PredictedOutputContextTagsJson =
            predictedOutputContextTagsJson;
        executionRequest.PredictedOutputAdditionalConsumedItemCount =
            predictedOutputAdditionalConsumedItemCount;
        executionRequest.AnvilReforgeUtilityMetric =
            anvilReforgeUtilityMetric;
        executionRequest.AnvilReforgeCurrentUtility =
            anvilReforgeCurrentUtility;
        executionRequest.AnvilReforgeExpectedUtility =
            anvilReforgeExpectedUtility;
        executionRequest.AnvilReforgeExpectedUtilityDelta =
            anvilReforgeExpectedUtilityDelta;
        executionRequest.AnvilReforgeImprovementProbability =
            anvilReforgeImprovementProbability;
        executionRequest.RelocationIntentId = relocationIntentId;
        executionRequest.MachineRemovalProjectionFingerprint =
            machineRemovalProjectionFingerprint;
        executionRequest.ToolQualifiedItemId = toolQualifiedItemId;
        executionRequest.RecipeName = recipeName;
        executionRequest.OutputQualifiedItemId = outputQualifiedItemId;
        executionRequest.OutputItemId = outputItemId;
        executionRequest.OutputCount = outputCount;
        executionRequest.TimesCraftedBefore = timesCraftedBefore;
        executionRequest.IngredientRowsJson = ingredientRowsJson;
        executionRequest.CraftingSource = craftingSource;
        executionRequest.WorkbenchAccessPointId = workbenchAccessPointId;
        executionRequest.WorkbenchContainerNodeIdsJson = workbenchContainerNodeIdsJson;
        executionRequest.CraftCount = craftCount;
        executionRequest.CookingReason = cookingReason;
        executionRequest.CookingSourceId = cookingSourceId;
        executionRequest.CookingSourceKind = cookingSourceKind;
        executionRequest.RecipesCookedBefore = recipesCookedBefore;
        executionRequest.SeasoningRowsJson = seasoningRowsJson;
        executionRequest.MaterialContainerIdsJson = materialContainerIdsJson;
        executionRequest.ExpectedOutputOrderData = expectedOutputOrderData;
        executionRequest.ForgeCandidateId = forgeCandidateId;
        executionRequest.ForgeOperation = forgeOperation;
        executionRequest.ForgeReason = forgeReason;
        executionRequest.ForgeSourceId = forgeSourceId;
        executionRequest.ForgeSourceKind = forgeSourceKind;
        executionRequest.LeftSourceId = leftSourceId;
        executionRequest.LeftStateJson = leftStateJson;
        executionRequest.RightSourceId = rightSourceId;
        executionRequest.RightStateJson = rightStateJson;
        executionRequest.ForgeShardCost = forgeShardCost;
        executionRequest.ForgeShardRefund = forgeShardRefund;
        executionRequest.ForgeShardCountBefore = forgeShardCountBefore;
        if (executionRequest.OptionId == "executor.forge_item" &&
            ReadQueueParameterString(item, "forge_shard_stacks_json") is { Length: > 0 } shardStacks)
            executionRequest.ForgeShardStacksJson = shardStacks;
        executionRequest.TimesEnchantedBefore = timesEnchantedBefore;
        executionRequest.TimesEnchantedAfter = timesEnchantedAfter;
        executionRequest.ForgeOutputContractKind = forgeOutputContractKind;
        executionRequest.ExpectedOutputStateJson = expectedOutputStateJson;
        executionRequest.RandomOutcomeContractJson = randomOutcomeContractJson;
        if (slotIndex.HasValue)
        {
            executionRequest.SlotIndex = slotIndex.Value;
        }
        executionRequest.BookRuntimeType = bookRuntimeType;
        executionRequest.BookCategory = bookCategory;
        executionRequest.BookStackBefore = bookStackBefore;
        executionRequest.BookStackAfter = bookStackAfter;
        executionRequest.BookNativeBranch = bookNativeBranch;
        executionRequest.BookNativeBranchStatus = bookNativeBranchStatus;
        executionRequest.BookContextTagsNativeOrderJson = bookContextTagsNativeOrderJson;
        executionRequest.BookMatchedExperienceTag = bookMatchedExperienceTag;
        executionRequest.BookSkillLevelDeltasJson = bookSkillLevelDeltasJson;
        executionRequest.BookNewLevelsBeforeJson = bookNewLevelsBeforeJson;
        executionRequest.BookNewLevelsAfterJson = bookNewLevelsAfterJson;
        executionRequest.BookNativeFeedbackCallbacks = bookNativeFeedbackCallbacks;
        executionRequest.BookStatKey = bookStatKey;
        executionRequest.BookStatBefore = bookStatBefore;
        executionRequest.BookStatAfter = bookStatAfter;
        executionRequest.ReadABookMailBefore = readABookMailBefore;
        executionRequest.ReadABookMailAfter = readABookMailAfter;
        executionRequest.WellReadAchievementBefore = wellReadAchievementBefore;
        executionRequest.WellReadAchievementAfter = wellReadAchievementAfter;
        executionRequest.WellReadAchievementWillUnlock = wellReadAchievementWillUnlock;
        executionRequest.WellReadHatterMailBefore = wellReadHatterMailBefore;
        executionRequest.WellReadHatterMailAfter = wellReadHatterMailAfter;
        executionRequest.WellReadDialogueEventSeenBefore = wellReadDialogueEventSeenBefore;
        executionRequest.WellReadDialogueEventSeenAfter = wellReadDialogueEventSeenAfter;
        executionRequest.WellReadUiSoundPlatformCallbacks = wellReadUiSoundPlatformCallbacks;
        executionRequest.CookingRecipesAddedJson = cookingRecipesAddedJson;
        executionRequest.CookingRecipesAddedCount = cookingRecipesAddedCount;
        executionRequest.SecretNoteRuntimeType = secretNoteRuntimeType;
        executionRequest.SecretNoteStackBefore = secretNoteStackBefore;
        executionRequest.SecretNoteStackAfter = secretNoteStackAfter;
        executionRequest.SecretNoteIsJournal = secretNoteIsJournal;
        executionRequest.SecretNoteJournalIndex = secretNoteJournalIndex;
        executionRequest.SecretNoteTotalCount = secretNoteTotalCount;
        executionRequest.SecretNoteUnseenIdsNativeOrderJson = secretNoteUnseenIdsNativeOrderJson;
        executionRequest.SecretNoteUnseenCount = secretNoteUnseenCount;
        executionRequest.SecretNoteSelectionKind = secretNoteSelectionKind;
        executionRequest.SecretNoteSelectedId = secretNoteSelectedId;
        executionRequest.SecretNoteContentSha256 = secretNoteContentSha256;
        executionRequest.SecretNoteDisplayKind = secretNoteDisplayKind;
        executionRequest.SecretNoteExpectedImage = secretNoteExpectedImage;
        executionRequest.SecretNoteExpectedWhichBackground = secretNoteExpectedWhichBackground;
        executionRequest.SecretNoteExpectedQuestId = secretNoteExpectedQuestId;
        executionRequest.SecretNoteExpectedQuestPresentBefore = secretNoteExpectedQuestPresentBefore;
        executionRequest.SecretNoteExpectedQuestPresentAfter = secretNoteExpectedQuestPresentAfter;
        executionRequest.SecretNoteProjectionFingerprint = secretNoteProjectionFingerprint;
        executionRequest.SecretNoteNativeContract = secretNoteNativeContract;
        if (!string.IsNullOrWhiteSpace(fishingLocationId))
        {
            executionRequest.LocationId = fishingLocationId;
        }
        var targetLocationId = ReadQueueParameterString(item, "target_location");
        if (!string.IsNullOrWhiteSpace(targetLocationId))
        {
            executionRequest.LocationId = targetLocationId;
        }
        var socialTargetLocation = SocialLocationMapping.ResolveLocationId(item, optionId);
        if (!string.IsNullOrWhiteSpace(socialTargetLocation))
        {
            executionRequest.LocationId = socialTargetLocation;
        }
        if (fishingStandTileX.HasValue && fishingStandTileY.HasValue)
        {
            executionRequest.StandTileX = fishingStandTileX.Value;
            executionRequest.StandTileY = fishingStandTileY.Value;
        }
        if (interactionTileX.HasValue && interactionTileY.HasValue)
        {
            executionRequest.InteractionTileX = interactionTileX.Value;
            executionRequest.InteractionTileY = interactionTileY.Value;
        }
        if (fishingBobberTileX.HasValue && fishingBobberTileY.HasValue)
        {
            executionRequest.BobberTileX = fishingBobberTileX.Value;
            executionRequest.BobberTileY = fishingBobberTileY.Value;
        }
        if (fishingRodSlotIndex.HasValue)
        {
            executionRequest.RodSlotIndex = fishingRodSlotIndex.Value;
            if (optionId == "executor.catch_fish")
            {
                var rodId = ReadQueueParameterString(item, "rod_qualified_item_id");
                if (!string.IsNullOrWhiteSpace(rodId))
                    executionRequest.ExpectedRodQualifiedItemId = rodId;
                executionRequest.ExpectedRodEfficient = ReadQueueParameterBool(item, "rod_is_efficient");
            }
        }
        if (!string.IsNullOrWhiteSpace(fishingRuleKey))
        {
            executionRequest.RuleKey = fishingRuleKey;
        }
        if (!string.IsNullOrWhiteSpace(fishingExpectedQualifiedItemId))
        {
            executionRequest.ExpectedQualifiedItemId = fishingExpectedQualifiedItemId;
        }
        executionRequest.OutcomeDistributionComplete = fishingOutcomeDistributionComplete;
        if (!string.IsNullOrWhiteSpace(fishingOutcomeDistributionJson))
        {
            executionRequest.OutcomeDistributionJson = fishingOutcomeDistributionJson;
        }
        if (!string.IsNullOrWhiteSpace(fishingPossibleQualifiedItemIdsJson))
        {
            executionRequest.PossibleQualifiedItemIdsJson = fishingPossibleQualifiedItemIdsJson;
        }
        if (!string.IsNullOrWhiteSpace(fishingOutcomeProbabilityStatus))
        {
            executionRequest.OutcomeProbabilityStatus = fishingOutcomeProbabilityStatus;
        }
        executionRequest.FishingRewardMenuSource = fishingRewardMenuSource;
        executionRequest.FishingRewardMenuContextType =
            fishingRewardMenuContextType;
        executionRequest.FishingRewardMenuSlotIndex =
            fishingRewardMenuSlotIndex;
        executionRequest.FishingRewardQualifiedItemId =
            fishingRewardQualifiedItemId;
        executionRequest.FishingRewardStackBefore =
            fishingRewardStackBefore;
        executionRequest.FishingRewardQuality = fishingRewardQuality;
        executionRequest.FishingRewardPendingCountBefore =
            fishingRewardPendingCountBefore;
        executionRequest.FishingRewardRequiresDiscard =
            fishingRewardRequiresDiscard;
        executionRequest.FishingRewardDiscardSlotIndex =
            fishingRewardDiscardSlotIndex;
        executionRequest.FishingRewardDiscardQualifiedItemId =
            fishingRewardDiscardQualifiedItemId;
        executionRequest.FishingRewardDiscardStackBefore =
            fishingRewardDiscardStackBefore;
        executionRequest.FishingRewardDiscardQuality =
            fishingRewardDiscardQuality;
        executionRequest.FishingRewardDiscardAuthorization =
            fishingRewardDiscardAuthorization;

        executionRequest.MinigameId = ReadQueueParameterString(item, "minigame_id");
        executionRequest.MinigameMode = ReadQueueParameterInt(item, "minigame_mode");
        executionRequest.MinigameTargetScore = ReadQueueParameterInt(item, "minigame_target_score");
        executionRequest.MinigameMaxAttempts = ReadQueueParameterInt(item, "minigame_max_attempts");

        var socialNpcName = ReadQueueParameterString(item, "npc_name");
        if (optionId == "executor.close_menu" &&
            ReadQueueParameterString(item, StardewAI.Core.Infrastructure.BoundContactDialogue.ParameterName) is { Length: > 0 } speaker)
        {
            executionRequest.InteractionKind = "managed_contact_dialogue";
            socialNpcName = speaker;
        }
        var socialActionKind = ReadQueueParameterString(item, "social_action_kind");
        var socialObservedNpcTileX = ReadQueueParameterInt(item, "npc_tile_x");
        var socialObservedNpcTileY = ReadQueueParameterInt(item, "npc_tile_y");
        var socialGiftSlotIndex = ReadQueueParameterInt(item, "slot_index");
        var socialGiftQualifiedItemId = ReadQueueParameterString(item, "qualified_item_id");
        var socialExpectedFriendshipDelta = ReadQueueParameterString(item, "expected_friendship_delta");
        var socialExpectedTalkedToTodayBefore = ReadQueueParameterString(item, "expected_talked_to_today_before");
        var questCandidateId = ReadQueueParameterString(item, "quest_candidate_id");
        var questFamily = ReadQueueParameterString(item, "quest_family");
        var questId = ReadQueueParameterString(item, "quest_id");
        var questKey = ReadQueueParameterString(item, "quest_key");
        var questRuntimeType = ReadQueueParameterString(item, "quest_runtime_type");
        var questInteractionKind = ReadQueueParameterString(item, "quest_interaction_kind");
        var questOfferFingerprint = ReadQueueParameterString(item, "quest_offer_fingerprint");
        var questOfferTitle = ReadQueueParameterString(item, "quest_offer_title");
        var questOfferCurrentObjective = ReadQueueParameterString(item, "quest_offer_current_objective");
        var questRewardFingerprint = ReadQueueParameterString(item, "quest_reward_fingerprint");
        var questMoneyRewardExpected = ReadQueueParameterInt(item, "quest_money_reward_expected");
        var questExpectedMoneyBefore = ReadQueueParameterInt(item, "expected_money_before");
        var specialOrderBoardType = ReadQueueParameterString(item, "special_order_board_type");
        var specialOrderSelectionIndex = ReadQueueParameterInt(item, "special_order_selection_index");
        var specialOrderSelectionSide = ReadQueueParameterString(item, "special_order_selection_side");
        var specialOrderGenerationSeed = ReadQueueParameterInt(item, "special_order_generation_seed");
        var specialOrderDueDate = ReadQueueParameterInt(item, "special_order_due_date");
        var specialOrderDuration = ReadQueueParameterString(item, "special_order_duration");
        var questObjectiveIndex = ReadQueueParameterInt(item, "quest_objective_index");
        var questExpectedCurrentCount = ReadQueueParameterInt(item, "quest_expected_current_count");
        var questExpectedTargetCount = ReadQueueParameterInt(item, "quest_expected_target_count");
        if (!string.IsNullOrWhiteSpace(socialNpcName))
        {
            executionRequest.SocialNpcName = socialNpcName;
        }
        if (!string.IsNullOrWhiteSpace(socialActionKind))
        {
            executionRequest.SocialActionKind = socialActionKind;
        }
        if (socialObservedNpcTileX.HasValue && socialObservedNpcTileY.HasValue)
        {
            executionRequest.SocialObservedNpcTileX = socialObservedNpcTileX.Value;
            executionRequest.SocialObservedNpcTileY = socialObservedNpcTileY.Value;
        }
        if (socialGiftSlotIndex.HasValue)
        {
            executionRequest.SocialGiftSlotIndex = socialGiftSlotIndex.Value;
        }
        if (!string.IsNullOrWhiteSpace(socialGiftQualifiedItemId))
        {
            executionRequest.SocialGiftQualifiedItemId = socialGiftQualifiedItemId;
        }
        if (!string.IsNullOrWhiteSpace(socialExpectedFriendshipDelta))
        {
            executionRequest.SocialExpectedFriendshipDelta = socialExpectedFriendshipDelta;
        }
        if (!string.IsNullOrWhiteSpace(socialExpectedTalkedToTodayBefore))
        {
            executionRequest.SocialExpectedTalkedToTodayBefore = bool.TryParse(socialExpectedTalkedToTodayBefore, out var parsedTalked) && parsedTalked;
        }
        executionRequest.QuestCandidateId = questCandidateId;
        executionRequest.QuestFamily = questFamily;
        executionRequest.QuestId = questId;
        executionRequest.QuestKey = questKey;
        executionRequest.QuestRuntimeType = questRuntimeType;
        executionRequest.QuestInteractionKind = questInteractionKind;
        executionRequest.QuestOfferFingerprint = questOfferFingerprint;
        executionRequest.QuestOfferTitle = questOfferTitle;
        executionRequest.QuestOfferCurrentObjective = questOfferCurrentObjective;
        executionRequest.QuestRewardFingerprint = questRewardFingerprint;
        executionRequest.QuestMoneyRewardExpected = questMoneyRewardExpected;
        executionRequest.QuestExpectedMoneyBefore = questExpectedMoneyBefore;
        executionRequest.SpecialOrderBoardType = specialOrderBoardType;
        executionRequest.SpecialOrderSelectionIndex = specialOrderSelectionIndex;
        executionRequest.SpecialOrderSelectionSide = specialOrderSelectionSide;
        executionRequest.SpecialOrderGenerationSeed = specialOrderGenerationSeed;
        executionRequest.SpecialOrderDueDate = specialOrderDueDate;
        executionRequest.SpecialOrderDuration = specialOrderDuration;
        executionRequest.QuestObjectiveIndex = questObjectiveIndex;
        executionRequest.QuestExpectedCurrentCount = questExpectedCurrentCount;
        executionRequest.QuestExpectedTargetCount = questExpectedTargetCount;
        executionRequest.QuestSlayTargetStep = string.Equals(
            ReadQueueParameterString(item, "quest_slay_target_step"),
            "true",
            StringComparison.OrdinalIgnoreCase);
        executionRequest.QuestAcquisitionTargetStep = string.Equals(
            ReadQueueParameterString(item, "quest_acquisition_target_step"),
            "true",
            StringComparison.OrdinalIgnoreCase);
        executionRequest.QuestAcquisitionSourceStep = string.Equals(
            ReadQueueParameterString(item, "quest_acquisition_source_step"),
            "true",
            StringComparison.OrdinalIgnoreCase);
        executionRequest.QuestDropBoxId = ReadQueueParameterString(item, "quest_drop_box_id");
        executionRequest.QuestDropBoxSlotIndex = ReadQueueParameterInt(item, "slot_index");
        executionRequest.QuestDropBoxQualifiedItemId = ReadQueueParameterString(item, "qualified_item_id");
        executionRequest.QuestDropBoxExpectedStackBefore = ReadQueueParameterInt(item, "item_stack_before");
        executionRequest.QuestDropBoxExpectedAcceptedCount =
            ReadQueueParameterInt(item, "quest_drop_box_expected_accepted_count");
        var materialTransferIntentJson = ReadQueueParameterString(
            item,
            "material_transfer_intent_json");
        var materialTransferProjectionJson = ReadQueueParameterString(
            item,
            "material_transfer_projection_json");
        if (!string.IsNullOrWhiteSpace(materialTransferIntentJson))
        {
            executionRequest.MaterialTransferIntent =
                JsonSerializer.Deserialize<MaterialTransferIntent>(
                    materialTransferIntentJson,
                    JsonOptions);
        }
        if (!string.IsNullOrWhiteSpace(materialTransferProjectionJson))
        {
            executionRequest.MaterialTransferProjection =
                JsonSerializer.Deserialize<MaterialTransferProjection>(
                    materialTransferProjectionJson,
                    JsonOptions);
        }

        ApplyStorageRequestFields(
            executionRequest,
            item);
        ApplyTentPlacementRequestFields(
            executionRequest,
            item);
        ApplyFencePlacementRequestFields(
            executionRequest,
            item);
        ApplyFlooringPlacementRequestFields(
            executionRequest,
            item);
        ApplyGrassPlacementRequestFields(
            executionRequest,
            item);
        ApplyFireworkRequestFields(
            executionRequest,
            item);
        ApplyHorseFluteRequestFields(
            executionRequest,
            item);
        ApplyMonsterMuskRequestFields(
            executionRequest,
            item);
        ApplyRainTotemRequestFields(
            executionRequest,
            item);
        ApplyReturnScepterRequestFields(
            executionRequest,
            item);
        ApplyTreasureTotemRequestFields(
            executionRequest,
            item);
        ApplyWarpTotemRequestFields(
            executionRequest,
            item);
        ApplyGrangeDisplayRequestFields(
            executionRequest,
            item);
        ApplyFairFishingGameRequestFields(
            executionRequest,
            item);
        ApplyFairSlingshotGameRequestFields(
            executionRequest,
            item);
        ApplyFairStrengthGameRequestFields(
            executionRequest,
            item);
        ApplyFairWheelSpinRequestFields(
            executionRequest,
            item);
        ApplyFishPondManagementRequestFields(
            executionRequest,
            item);
        ApplyHomeRenovationRequestFields(
            executionRequest,
            item);
        ApplyFieldOfficeRequestFields(
            executionRequest,
            item);
        ApplyIslandGourmandRequestFields(
            executionRequest,
            item);
        ApplyCalicoJackRequestFields(
            executionRequest,
            item);
        ApplySlotsRequestFields(
            executionRequest,
            item);
        ApplyCalicoStatueRequestFields(
            executionRequest,
            item);
        ApplyMultiplayerWalletRequestFields(
            executionRequest,
            item);
        ApplyMultiplayerChatRequestFields(
            executionRequest,
            item);
        ApplyBobberSelectionRequestFields(
            executionRequest,
            item);
        ApplyJukeboxSelectionRequestFields(
            executionRequest,
            item);
        ApplyPlayerCustomizationRequestFields(
            executionRequest,
            item);
        ApplyGeodeProcessingRequestFields(
            executionRequest,
            item);
        ApplyToolUpgradeRequestFields(
            executionRequest,
            item);
        ApplyQuestCancellationRequestFields(
            executionRequest,
            item);
        ApplyAdventureGuildRewardRequestFields(
            executionRequest,
            item);
        ApplyPrizeTicketRewardRequestFields(
            executionRequest,
            item);
        ApplyMasteryClaimRequestFields(
            executionRequest,
            item);
        ApplyPlayerEmoteRequestFields(
            executionRequest,
            item);
        ApplyCraneGameRequestFields(
            executionRequest,
            item);
        ApplyMovieTheaterRequestFields(
            executionRequest,
            item);
        ApplyStoryEventRequestFields(
            executionRequest,
            item);
        ApplyTailoringRequestFields(
            executionRequest,
            item);
        ApplyDartsGameRequestFields(
            executionRequest,
            item);
        ApplyPrairieKingRequestFields(
            executionRequest,
            item);
        ApplyFurniturePlacementRequestFields(
            executionRequest,
            item);
        ApplySignPlacementRequestFields(
            executionRequest,
            item);
        ApplySignDisplayItemRequestFields(
            executionRequest,
            item);
        ApplyTextSignEditingRequestFields(
            executionRequest,
            item);
        if (options.ObserveOwnedConnectorPickups)
        {
            NativeConnectorExecutionObservation.Apply(options, executionRequest);
            return executionRequest;
        }
        if (options.ObserveSelectedWateringResources)
        {
            NativeWateringExecutionObservation.Apply(options, executionRequest);
            return executionRequest;
        }
        if (options.ObserveSelectedTillingResources)
        {
            NativeTillingExecutionObservation.Apply(options, executionRequest);
            return executionRequest;
        }
        executionRequest.ActionOriginObservationScopeId = NativeOutputObservationMode.CreateScopeId(options, executionRequest);
        executionRequest.ActionOriginSnapshotAnchor = options.ObserveNativeOutputSnapshotAnchor &&
            executionRequest.ActionOriginObservationScopeId is not null;
        executionRequest.ActionOriginToolInputs = options.ObserveNativeClearanceToolInputs &&
            executionRequest.ActionOriginObservationScopeId is not null;
        executionRequest.ActionOriginInventoryPayload = options.ObserveNativeInventoryPayload &&
            executionRequest.ActionOriginObservationScopeId is not null;
        executionRequest.ActionOriginInventoryTransients = options.ObserveNativeInventoryTransients &&
            executionRequest.ActionOriginObservationScopeId is not null;
        executionRequest.ActionOriginDebrisState = options.ObserveNativeDebrisState &&
            executionRequest.ActionOriginObservationScopeId is not null;
        executionRequest.ActionOriginInventoryGraph = options.ObserveNativeInventoryGraph &&
            executionRequest.ActionOriginObservationScopeId is not null;
        return executionRequest;
    }

    private static int? ReadBoundInventoryStack(JsonObject? item, bool after)
    {
        // Read the compiler's binding and the native alias without inventing missing values.
        var inventoryName = after ? "inventory_stack_after" : "inventory_stack_before";
        var expectedName = after ? "expected_stack_after" : "expected_stack_before";
        int? stack = null;
        if (item?["normalized_command"]?["parameters"] is not JsonArray parameters)
            return null;
        foreach (var row in parameters.OfType<JsonObject>())
        {
            var name = ReadString(row, "name");
            if (name != inventoryName && name != expectedName)
                continue;
            if (!int.TryParse(ReadString(row, "value"), out var value) || value < (after ? 0 : 1) ||
                (stack.HasValue && stack.Value != value))
                throw new InvalidOperationException("Invalid or conflicting queue parameter: " + inventoryName);
            stack = value;
        }
        return stack;
    }

    private static bool TryParseCommunityCenterDonation(
        JsonObject? item,
        out CommunityCenterDonationExecutionProjection projection)
    {
        projection = null!;
        var parameters = item?["normalized_command"]?["parameters"];
        if (parameters is null)
            return false;
        try
        {
            var typed = JsonSerializer.Deserialize<SmallModelActionParameter[]>(
                parameters.ToJsonString(),
                JsonOptions);
            return CommunityCenterDonationParameterProtocol.TryParseExecution(
                typed,
                out projection);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
