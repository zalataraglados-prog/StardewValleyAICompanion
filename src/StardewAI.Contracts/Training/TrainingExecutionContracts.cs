using System;
using System.Text.Json.Serialization;

namespace StardewAI.Contracts.Training
{
    public sealed partial class TrainingExecutionRequest
    {
        [JsonPropertyName("schema_version")]
        public string SchemaVersion { get; set; } = "training_execution_request.v1";

        [JsonPropertyName("run_id")]
        public string RunId { get; set; } = string.Empty;

        [JsonPropertyName("queue_id")]
        public string QueueId { get; set; } = string.Empty;

        [JsonPropertyName("queue_item_id")]
        public string QueueItemId { get; set; } = string.Empty;

        [JsonPropertyName("before_state_hash")]
        public string BeforeStateHash { get; set; } = string.Empty;

        [JsonPropertyName("option_id")]
        public string OptionId { get; set; } = string.Empty;

        [JsonPropertyName("execution_mode")]
        public string ExecutionMode { get; set; } = "training_singleplayer";

        [JsonPropertyName("actor")]
        public string Actor { get; set; } = "training_farmer.main";

        [JsonPropertyName("save_isolation_path")]
        public string SaveIsolationPath { get; set; } = string.Empty;

        [JsonPropertyName("request_nonce")]
        public string RequestNonce { get; set; } = string.Empty;

        [JsonPropertyName("created_at")]
        public string CreatedAt { get; set; } = string.Empty;

        [JsonPropertyName("max_crops")]
        public int MaxCrops { get; set; } = 512;

        [JsonPropertyName("max_movement_tiles")]
        public int? MaxMovementTiles { get; set; }

        [JsonPropertyName("target_tile_x")]
        public int? TargetTileX { get; set; }

        [JsonPropertyName("target_tile_y")]
        public int? TargetTileY { get; set; }

        [JsonPropertyName("target_runtime_type")]
        public string TargetRuntimeType { get; set; } = string.Empty;

        [JsonPropertyName("target_runtime_identity")]
        public string TargetRuntimeIdentity { get; set; } = string.Empty;

        [JsonPropertyName("target_name")]
        public string TargetName { get; set; } = string.Empty;

        [JsonPropertyName("max_attacks")]
        public int MaxAttacks { get; set; } = 256;

        [JsonPropertyName("required_weapon_enchantment_runtime_type")]
        public string RequiredWeaponEnchantmentRuntimeType { get; set; } = string.Empty;

        [JsonPropertyName("combat_weapon_slot_index")]
        public int? CombatWeaponSlotIndex { get; set; }

        [JsonPropertyName("combat_method")]
        public string CombatMethod { get; set; } = string.Empty;

        [JsonPropertyName("combat_terminal_state")]
        public string CombatTerminalState { get; set; } = string.Empty;

        [JsonPropertyName("combat_intent")]
        public string CombatIntent { get; set; } =
            TrainingCombatIntents.TargetDefeat;

        [JsonPropertyName("slingshot_slot_index")]
        public int? SlingshotSlotIndex { get; set; }

        [JsonPropertyName("slingshot_ammo_qualified_item_id")]
        public string SlingshotAmmoQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.BombSlotIndex)]
        public int? BombSlotIndex { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.BombQualifiedItemId)]
        public string BombQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.BombRadiusTiles)]
        public int? BombRadiusTiles { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.EscapeTileX)]
        public int? EscapeTileX { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.EscapeTileY)]
        public int? EscapeTileY { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.ExpectedBombObjectHits)]
        public int? ExpectedBombObjectHits { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.ExpectedBombMonsterHits)]
        public int? ExpectedBombMonsterHits { get; set; }

        [JsonPropertyName("direction")]
        public int? Direction { get; set; }

        [JsonPropertyName("wait_ticks")]
        public int? WaitTicks { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.WaitUntilTime)]
        public int? WaitUntilTime { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.WaitMaxSlices)]
        public int? WaitMaxSlices { get; set; }

        [JsonPropertyName("sleep_resume_mode")]
        public string SleepResumeMode { get; set; } = string.Empty;

        [JsonPropertyName("target_time")]
        public int? TargetTime { get; set; }

        [JsonPropertyName("safe_slot_index")]
        public int? SafeSlotIndex { get; set; }

        [JsonPropertyName("restore_slot_index")]
        public int? RestoreSlotIndex { get; set; }

        [JsonPropertyName("watering_can_slot_index")]
        public int? WateringCanSlotIndex { get; set; }

        [JsonPropertyName("tool_slot_index")]
        public int? ToolSlotIndex { get; set; }

        [JsonPropertyName("required_tool_kind")]
        public string RequiredToolKind { get; set; } = string.Empty;

        [JsonPropertyName("clear_completion_mode")]
        public string ClearCompletionMode { get; set; } = string.Empty;

        [JsonPropertyName("expected_tree_has_moss_before")]
        public bool? ExpectedTreeHasMossBefore { get; set; }

        [JsonPropertyName("expected_tree_has_moss_after")]
        public bool? ExpectedTreeHasMossAfter { get; set; }

        [JsonPropertyName("expected_tree_growth_stage_before")]
        public int? ExpectedTreeGrowthStageBefore { get; set; }

        [JsonPropertyName("expected_tree_growth_stage_after")]
        public int? ExpectedTreeGrowthStageAfter { get; set; }

        [JsonPropertyName("expected_tree_health_before")]
        public double? ExpectedTreeHealthBefore { get; set; }

        [JsonPropertyName("expected_tree_health_after")]
        public double? ExpectedTreeHealthAfter { get; set; }

        [JsonPropertyName("expected_moss_harvested_before")]
        public long? ExpectedMossHarvestedBefore { get; set; }

        [JsonPropertyName("expected_moss_harvested_after")]
        public long? ExpectedMossHarvestedAfter { get; set; }

        [JsonPropertyName("moss_harvest_projection_status")]
        public string MossHarvestProjectionStatus { get; set; } = string.Empty;

        [JsonPropertyName("moss_harvest_native_contract")]
        public string MossHarvestNativeContract { get; set; } = string.Empty;

        [JsonPropertyName("pan_upgrade_level")]
        public int? PanUpgradeLevel { get; set; }

        [JsonPropertyName("pan_enchantments_json")]
        public string PanEnchantmentsJson { get; set; } = string.Empty;

        [JsonPropertyName("click_pixel_x")]
        public int? ClickPixelX { get; set; }

        [JsonPropertyName("click_pixel_y")]
        public int? ClickPixelY { get; set; }

        [JsonPropertyName("expected_times_panned_before")]
        public int? ExpectedTimesPannedBefore { get; set; }

        [JsonPropertyName("expected_times_panned_after")]
        public int? ExpectedTimesPannedAfter { get; set; }

        [JsonPropertyName("expected_mining_experience_before")]
        public int? ExpectedMiningExperienceBefore { get; set; }

        [JsonPropertyName("expected_mining_experience_delta")]
        public int? ExpectedMiningExperienceDelta { get; set; }

        [JsonPropertyName("expected_mining_experience_after")]
        public int? ExpectedMiningExperienceAfter { get; set; }

        [JsonPropertyName("expected_foraging_experience_before")]
        public int? ExpectedForagingExperienceBefore { get; set; }

        [JsonPropertyName("expected_foraging_experience_delta")]
        public int? ExpectedForagingExperienceDelta { get; set; }

        [JsonPropertyName("expected_foraging_experience_after")]
        public int? ExpectedForagingExperienceAfter { get; set; }

        [JsonPropertyName("post_use_ore_pan_point_status")]
        public string PostUseOrePanPointStatus { get; set; } = string.Empty;

        [JsonPropertyName("post_use_respawn_attempts")]
        public int? PostUseRespawnAttempts { get; set; }

        [JsonPropertyName("clear_output_projection_status")]
        public string ClearOutputProjectionStatus { get; set; } = string.Empty;

        [JsonPropertyName("clear_output_items_json")]
        public string ClearOutputItemsJson { get; set; } = string.Empty;

        [JsonPropertyName("expected_output_items_json")]
        public string ExpectedOutputItemsJson { get; set; } = string.Empty;

        [JsonPropertyName("expected_output_quality")]
        public int? ExpectedOutputQuality { get; set; }

        [JsonPropertyName("expected_animal_cracker_multiplier")]
        public int? ExpectedAnimalCrackerMultiplier { get; set; }

        [JsonPropertyName("expected_energy_delta")]
        public int? ExpectedEnergyDelta { get; set; }

        [JsonPropertyName("expected_friendship_before")]
        public int? ExpectedFriendshipBefore { get; set; }

        [JsonPropertyName("expected_friendship_after")]
        public int? ExpectedFriendshipAfter { get; set; }

        [JsonPropertyName("expected_stat_increments_json")]
        public string ExpectedStatIncrementsJson { get; set; } = string.Empty;

        [JsonPropertyName("expected_skill_id")]
        public string ExpectedSkillId { get; set; } = string.Empty;

        [JsonPropertyName("expected_skill_experience_delta")]
        public int? ExpectedSkillExperienceDelta { get; set; }

        [JsonPropertyName("expected_skill_experience_deltas_json")]
        public string ExpectedSkillExperienceDeltasJson { get; set; } = string.Empty;

        [JsonPropertyName("expected_mastery_experience_delta")]
        public int? ExpectedMasteryExperienceDelta { get; set; }

        [JsonPropertyName("expected_stardrop_max_stamina_delta")]
        public int? ExpectedStardropMaxStaminaDelta { get; set; }

        [JsonPropertyName("reward_branch")]
        public string RewardBranch { get; set; } = string.Empty;

        [JsonPropertyName("native_gain_experience_call_amount")]
        public int? NativeGainExperienceCallAmount { get; set; }

        [JsonPropertyName("building_tile_x")]
        public int? BuildingTileX { get; set; }

        [JsonPropertyName("building_tile_y")]
        public int? BuildingTileY { get; set; }

        [JsonPropertyName("fish_type_item_id")]
        public string FishTypeItemId { get; set; } = string.Empty;

        [JsonPropertyName("expected_fish_count")]
        public int? ExpectedFishCount { get; set; }

        [JsonPropertyName("expected_maximum_occupants_before")]
        public int? ExpectedMaximumOccupantsBefore { get; set; }

        [JsonPropertyName("expected_maximum_occupants_after")]
        public int? ExpectedMaximumOccupantsAfter { get; set; }

        [JsonPropertyName("expected_last_unlocked_population_gate_before")]
        public int? ExpectedLastUnlockedPopulationGateBefore { get; set; }

        [JsonPropertyName("expected_last_unlocked_population_gate_after")]
        public int? ExpectedLastUnlockedPopulationGateAfter { get; set; }

        [JsonPropertyName("expected_days_since_spawn_before")]
        public int? ExpectedDaysSinceSpawnBefore { get; set; }

        [JsonPropertyName("expected_days_since_spawn_after")]
        public int? ExpectedDaysSinceSpawnAfter { get; set; }

        [JsonPropertyName("expected_needed_item_count_after")]
        public int? ExpectedNeededItemCountAfter { get; set; }

        [JsonPropertyName("expected_has_completed_request_after")]
        public int? ExpectedHasCompletedRequestAfter { get; set; }

        [JsonPropertyName("request_item_runtime_type")]
        public string RequestItemRuntimeType { get; set; } = string.Empty;

        [JsonPropertyName("request_item_toolbar_slots_json")]
        public string RequestItemToolbarSlotsJson { get; set; } = string.Empty;

        [JsonPropertyName("request_item_take_counts_json")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RequestItemTakeCountsJson { get; set; }

        [JsonPropertyName("native_receipt_callbacks_status")]
        public string NativeReceiptCallbacksStatus { get; set; } = string.Empty;

        [JsonPropertyName("expected_container_bait_qualified_item_id")]
        public string ExpectedContainerBaitQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("expected_container_bait_unit_state_sha256")]
        public string ExpectedContainerBaitUnitStateSha256 { get; set; } = string.Empty;

        [JsonPropertyName("expected_container_owner_player_id_before")]
        public long? ExpectedContainerOwnerPlayerIdBefore { get; set; }

        [JsonPropertyName("expected_container_owner_player_id_after")]
        public long? ExpectedContainerOwnerPlayerIdAfter { get; set; }

        [JsonPropertyName("bait_runtime_type")]
        public string BaitRuntimeType { get; set; } = string.Empty;

        [JsonPropertyName("bait_quality")]
        public int? BaitQuality { get; set; }

        [JsonPropertyName("expected_fish_collection_eligible")]
        public int? ExpectedFishCollectionEligible { get; set; }

        [JsonPropertyName("expected_fish_caught_count_before")]
        public int? ExpectedFishCaughtCountBefore { get; set; }

        [JsonPropertyName("expected_fish_caught_count_after")]
        public int? ExpectedFishCaughtCountAfter { get; set; }

        [JsonPropertyName("expected_fish_caught_max_size_before")]
        public int? ExpectedFishCaughtMaxSizeBefore { get; set; }

        [JsonPropertyName("expected_catch_size_min")]
        public int? ExpectedCatchSizeMin { get; set; }

        [JsonPropertyName("expected_catch_size_max")]
        public int? ExpectedCatchSizeMax { get; set; }

        [JsonPropertyName("catch_size_projection_status")]
        public string CatchSizeProjectionStatus { get; set; } = string.Empty;

        [JsonPropertyName("artifact_spots_dug_before")]
        public int? ArtifactSpotsDugBefore { get; set; }

        [JsonPropertyName("artifact_spots_dug_delta")]
        public int? ArtifactSpotsDugDelta { get; set; }

        [JsonPropertyName("artifact_spots_dug_expected_after")]
        public int? ArtifactSpotsDugExpectedAfter { get; set; }

        [JsonPropertyName("clear_terrain_feature_expected_after")]
        public string ClearTerrainFeatureExpectedAfter { get; set; } = string.Empty;

        [JsonPropertyName("defense_book_mail_before")]
        public int? DefenseBookMailBefore { get; set; }

        [JsonPropertyName("defense_book_mail_expected_after")]
        public int? DefenseBookMailExpectedAfter { get; set; }

        [JsonPropertyName("resource_clump_tile_x")]
        public int? ResourceClumpTileX { get; set; }

        [JsonPropertyName("resource_clump_tile_y")]
        public int? ResourceClumpTileY { get; set; }

        [JsonPropertyName("resource_clump_width")]
        public int? ResourceClumpWidth { get; set; }

        [JsonPropertyName("resource_clump_height")]
        public int? ResourceClumpHeight { get; set; }

        [JsonPropertyName("resource_clump_parent_sheet_index")]
        public int? ResourceClumpParentSheetIndex { get; set; }

        [JsonPropertyName("interaction_kind")]
        public string InteractionKind { get; set; } = string.Empty;

        [JsonPropertyName("expected_action_type")]
        public string ExpectedActionType { get; set; } = string.Empty;

        [JsonPropertyName("social_continuation_dialogue_recovery")]
        public bool SocialContinuationDialogueRecovery { get; set; }

        [JsonPropertyName("expected_menu_type_after_dialogue")]
        public string ExpectedMenuTypeAfterDialogue { get; set; } = string.Empty;

        [JsonPropertyName("profession_choice_id")]
        public int? ProfessionChoiceId { get; set; }

        [JsonPropertyName("profession_choice_source")]
        public string ProfessionChoiceSource { get; set; } = string.Empty;

        [JsonPropertyName("connector_kind")]
        public string ConnectorKind { get; set; } = string.Empty;

        [JsonPropertyName("expected_target_location")]
        public string ExpectedTargetLocation { get; set; } = string.Empty;

        [JsonPropertyName("expected_arrival_tile_x")]
        public int? ExpectedArrivalTileX { get; set; }

        [JsonPropertyName("expected_arrival_tile_y")]
        public int? ExpectedArrivalTileY { get; set; }

        [JsonPropertyName("shop_item_id")]
        public string ShopItemId { get; set; } = string.Empty;

        [JsonPropertyName("qualified_item_id")]
        public string QualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("item_id")]
        public string ItemId { get; set; } = string.Empty;

        [JsonPropertyName("mine_level")]
        public int? MineLevel { get; set; }

        [JsonPropertyName("quantity")]
        public int? Quantity { get; set; }

        [JsonPropertyName("max_unit_price")]
        public int? MaxUnitPrice { get; set; }

        [JsonPropertyName("expected_unit_price")]
        public int? ExpectedUnitPrice { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Dialogue.ExpectedShopId)]
        public string ExpectedShopId { get; set; } = string.Empty;

        [JsonPropertyName("expected_stock_id")]
        public string ExpectedStockId { get; set; } = string.Empty;

        [JsonPropertyName("owned_seed_counter")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public OwnedSeedCounterBinding? OwnedSeedCounter { get; set; }

        [JsonPropertyName("expected_output_stack")]
        public int? ExpectedOutputStack { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Dialogue.ExpectedDialogueKey)]
        public string ExpectedDialogueKey { get; set; } = string.Empty;

        [JsonPropertyName(TrainingExecutionParameterBindings.Dialogue.DialogueResponseKey)]
        public string DialogueResponseKey { get; set; } = string.Empty;

        [JsonPropertyName("seed_id")]
        public string SeedId { get; set; } = string.Empty;

        [JsonPropertyName("harvest_method")]
        public string HarvestMethod { get; set; } = string.Empty;

        [JsonPropertyName("giant_crop_id")]
        public string GiantCropId { get; set; } = string.Empty;

        [JsonPropertyName("debris_index")]
        public int? DebrisIndex { get; set; }

        [JsonPropertyName("input_slot_index")]
        public int? InputSlotIndex { get; set; }

        [JsonPropertyName("recipe_name")]
        public string RecipeName { get; set; } = string.Empty;

        [JsonPropertyName("output_qualified_item_id")]
        public string OutputQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("output_item_id")]
        public string OutputItemId { get; set; } = string.Empty;

        [JsonPropertyName("output_count")]
        public int? OutputCount { get; set; }

        [JsonPropertyName("times_crafted_before")]
        public int? TimesCraftedBefore { get; set; }

        [JsonPropertyName("ingredient_rows_json")]
        public string IngredientRowsJson { get; set; } = string.Empty;

        [JsonPropertyName("crafting_source")]
        public string CraftingSource { get; set; } = string.Empty;

        [JsonPropertyName("workbench_access_point_id")]
        public string WorkbenchAccessPointId { get; set; } = string.Empty;

        [JsonPropertyName("workbench_container_node_ids_json")]
        public string WorkbenchContainerNodeIdsJson { get; set; } = string.Empty;

        [JsonPropertyName("debug_fill_inventory")]
        public bool DebugFillInventory { get; set; }

        [JsonPropertyName("location_id")]
        public string LocationId { get; set; } = string.Empty;

        [JsonPropertyName("stand_tile_x")]
        public int? StandTileX { get; set; }

        [JsonPropertyName("stand_tile_y")]
        public int? StandTileY { get; set; }

        [JsonPropertyName("interaction_tile_x")]
        public int? InteractionTileX { get; set; }

        [JsonPropertyName("interaction_tile_y")]
        public int? InteractionTileY { get; set; }

        [JsonPropertyName("bobber_tile_x")]
        public int? BobberTileX { get; set; }

        [JsonPropertyName("bobber_tile_y")]
        public int? BobberTileY { get; set; }

        [JsonPropertyName("rod_slot_index")]
        public int? RodSlotIndex { get; set; }

        [JsonPropertyName("expected_rod_efficient")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? ExpectedRodEfficient { get; set; }

        [JsonPropertyName("expected_rod_qualified_item_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ExpectedRodQualifiedItemId { get; set; }

        [JsonPropertyName("rule_key")]
        public string RuleKey { get; set; } = string.Empty;

        [JsonPropertyName("expected_qualified_item_id")]
        public string ExpectedQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("outcome_distribution_complete")]
        public bool OutcomeDistributionComplete { get; set; }

        [JsonPropertyName("outcome_distribution_json")]
        public string OutcomeDistributionJson { get; set; } = string.Empty;

        [JsonPropertyName("possible_qualified_item_ids_json")]
        public string PossibleQualifiedItemIdsJson { get; set; } = string.Empty;

        [JsonPropertyName("outcome_probability_status")]
        public string OutcomeProbabilityStatus { get; set; } = string.Empty;

        [JsonPropertyName("social_npc_name")]
        public string SocialNpcName { get; set; } = string.Empty;

        [JsonPropertyName("social_action_kind")]
        public string SocialActionKind { get; set; } = string.Empty;

        [JsonPropertyName("social_observed_npc_tile_x")]
        public int? SocialObservedNpcTileX { get; set; }

        [JsonPropertyName("social_observed_npc_tile_y")]
        public int? SocialObservedNpcTileY { get; set; }

        [JsonPropertyName("social_gift_slot_index")]
        public int? SocialGiftSlotIndex { get; set; }

        [JsonPropertyName("social_gift_qualified_item_id")]
        public string SocialGiftQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("social_expected_friendship_delta")]
        public string SocialExpectedFriendshipDelta { get; set; } = string.Empty;

        [JsonPropertyName("social_expected_talked_to_today_before")]
        public bool? SocialExpectedTalkedToTodayBefore { get; set; }

        [JsonPropertyName("partnership_fixture_case")]
        public string PartnershipFixtureCase { get; set; } = string.Empty;

        [JsonPropertyName("slot_index")]
        public int? SlotIndex { get; set; }

        [JsonPropertyName("book_runtime_type")]
        public string BookRuntimeType { get; set; } = string.Empty;

        [JsonPropertyName("book_category")]
        public int? BookCategory { get; set; }

        [JsonPropertyName("book_stack_before")]
        public int? BookStackBefore { get; set; }

        [JsonPropertyName("book_stack_after")]
        public int? BookStackAfter { get; set; }

        [JsonPropertyName("book_native_branch")]
        public string BookNativeBranch { get; set; } = string.Empty;

        [JsonPropertyName("book_native_branch_status")]
        public string BookNativeBranchStatus { get; set; } = string.Empty;

        [JsonPropertyName("book_context_tags_native_order_json")]
        public string BookContextTagsNativeOrderJson { get; set; } = string.Empty;

        [JsonPropertyName("book_matched_experience_tag")]
        public string BookMatchedExperienceTag { get; set; } = string.Empty;

        [JsonPropertyName("book_skill_level_deltas_json")]
        public string BookSkillLevelDeltasJson { get; set; } = string.Empty;

        [JsonPropertyName("book_new_levels_before_json")]
        public string BookNewLevelsBeforeJson { get; set; } = string.Empty;

        [JsonPropertyName("book_new_levels_after_json")]
        public string BookNewLevelsAfterJson { get; set; } = string.Empty;

        [JsonPropertyName("book_native_feedback_callbacks")]
        public string BookNativeFeedbackCallbacks { get; set; } = string.Empty;

        [JsonPropertyName("book_stat_key")]
        public string BookStatKey { get; set; } = string.Empty;

        [JsonPropertyName("book_stat_before")]
        public string BookStatBefore { get; set; } = string.Empty;

        [JsonPropertyName("book_stat_after")]
        public string BookStatAfter { get; set; } = string.Empty;

        [JsonPropertyName("read_a_book_mail_before")]
        public bool? ReadABookMailBefore { get; set; }

        [JsonPropertyName("read_a_book_mail_after")]
        public bool? ReadABookMailAfter { get; set; }

        [JsonPropertyName("well_read_achievement_before")]
        public bool? WellReadAchievementBefore { get; set; }

        [JsonPropertyName("well_read_achievement_after")]
        public bool? WellReadAchievementAfter { get; set; }

        [JsonPropertyName("well_read_achievement_will_unlock")]
        public bool? WellReadAchievementWillUnlock { get; set; }

        [JsonPropertyName("well_read_hatter_mail_before")]
        public bool? WellReadHatterMailBefore { get; set; }

        [JsonPropertyName("well_read_hatter_mail_after")]
        public bool? WellReadHatterMailAfter { get; set; }

        [JsonPropertyName("well_read_dialogue_event_seen_before")]
        public bool? WellReadDialogueEventSeenBefore { get; set; }

        [JsonPropertyName("well_read_dialogue_event_seen_after")]
        public bool? WellReadDialogueEventSeenAfter { get; set; }

        [JsonPropertyName("well_read_ui_sound_platform_callbacks")]
        public string WellReadUiSoundPlatformCallbacks { get; set; } = string.Empty;

        [JsonPropertyName("cooking_recipes_added_json")]
        public string CookingRecipesAddedJson { get; set; } = string.Empty;

        [JsonPropertyName("cooking_recipes_added_count")]
        public int? CookingRecipesAddedCount { get; set; }

        [JsonPropertyName("expected_last_pet_day_before")]
        public int? ExpectedLastPetDayBefore { get; set; }

        [JsonPropertyName("expected_last_pet_day_before_missing")]
        public bool ExpectedLastPetDayBeforeMissing { get; set; }

        [JsonPropertyName("expected_last_pet_day_after")]
        public int? ExpectedLastPetDayAfter { get; set; }

        [JsonPropertyName("expected_times_pet_before")]
        public int? ExpectedTimesPetBefore { get; set; }

        [JsonPropertyName("expected_times_pet_after")]
        public int? ExpectedTimesPetAfter { get; set; }

        [JsonPropertyName("expected_granted_friendship_before")]
        public bool? ExpectedGrantedFriendshipBefore { get; set; }

        [JsonPropertyName("expected_granted_friendship_after")]
        public bool? ExpectedGrantedFriendshipAfter { get; set; }

        [JsonPropertyName("expected_pet_love_mail_before")]
        public bool? ExpectedPetLoveMailBefore { get; set; }

        [JsonPropertyName("expected_pet_love_mail_after")]
        public bool? ExpectedPetLoveMailAfter { get; set; }

        [JsonPropertyName("expected_marnie_pet_adoption_mail_before_or_pending")]
        public bool? ExpectedMarniePetAdoptionMailBeforeOrPending { get; set; }

        [JsonPropertyName("expected_marnie_pet_adoption_mail_after_or_pending")]
        public bool? ExpectedMarniePetAdoptionMailAfterOrPending { get; set; }

        [JsonPropertyName("pet_gift_trigger_expected")]
        public bool? PetGiftTriggerExpected { get; set; }

        [JsonPropertyName("pet_gift_selection_status")]
        public string PetGiftSelectionStatus { get; set; } = string.Empty;

        [JsonPropertyName("expected_bowl_watered_before")]
        public bool? ExpectedBowlWateredBefore { get; set; }

        [JsonPropertyName("expected_bowl_watered_after")]
        public bool? ExpectedBowlWateredAfter { get; set; }

        [JsonPropertyName("expected_water_before")]
        public int? ExpectedWaterBefore { get; set; }

        [JsonPropertyName("expected_water_after")]
        public int? ExpectedWaterAfter { get; set; }

        [JsonPropertyName("expected_watering_can_bottomless")]
        public bool? ExpectedWateringCanBottomless { get; set; }

        [JsonPropertyName("expected_next_day_friendship_after")]
        public int? ExpectedNextDayFriendshipAfter { get; set; }

        [JsonPropertyName("expected_next_day_pet_love_mail")]
        public bool? ExpectedNextDayPetLoveMail { get; set; }

        [JsonPropertyName("expected_next_day_marnie_pet_adoption_mail")]
        public bool? ExpectedNextDayMarniePetAdoptionMail { get; set; }

        [JsonPropertyName("delayed_settlement")]
        public string DelayedSettlement { get; set; } = string.Empty;

        [JsonPropertyName("inventory_slot_index")]
        public int? InventorySlotIndex { get; set; }

        [JsonPropertyName("donation_tile_x")]
        public int? DonationTileX { get; set; }

        [JsonPropertyName("donation_tile_y")]
        public int? DonationTileY { get; set; }

        [JsonPropertyName("expected_stack_before")]
        public int? ExpectedStackBefore { get; set; }

        [JsonPropertyName("expected_stack_after")]
        public int? ExpectedStackAfter { get; set; }

        [JsonPropertyName("expected_donated_count_before")]
        public int? ExpectedDonatedCountBefore { get; set; }

        [JsonPropertyName("expected_donated_count_after")]
        public int? ExpectedDonatedCountAfter { get; set; }

        [JsonPropertyName("museum_total_donatable_items")]
        public int? MuseumTotalDonatableItems { get; set; }

        [JsonPropertyName("expected_collection_complete_after")]
        public bool? ExpectedCollectionCompleteAfter { get; set; }

        [JsonPropertyName("expected_complete_collection_achievement_after")]
        public bool? ExpectedCompleteCollectionAchievementAfter { get; set; }

        [JsonPropertyName("field_guide_quest_present_before")]
        public bool? FieldGuideQuestPresentBefore { get; set; }

        [JsonPropertyName("field_guide_quest_completed_before")]
        public bool? FieldGuideQuestCompletedBefore { get; set; }

        [JsonPropertyName("expected_field_guide_quest_completed_after")]
        public bool? ExpectedFieldGuideQuestCompletedAfter { get; set; }

        [JsonPropertyName("pending_reward_ids_before_json")]
        public string PendingRewardIdsBeforeJson { get; set; } = string.Empty;

        [JsonPropertyName("pending_reward_ids_after_json")]
        public string PendingRewardIdsAfterJson { get; set; } = string.Empty;

        [JsonPropertyName("newly_pending_reward_ids_json")]
        public string NewlyPendingRewardIdsJson { get; set; } = string.Empty;

        [JsonPropertyName("auto_applied_reward_ids_json")]
        public string AutoAppliedRewardIdsJson { get; set; } = string.Empty;

        [JsonPropertyName("auto_applied_reward_actions_json")]
        public string AutoAppliedRewardActionsJson { get; set; } = string.Empty;

        [JsonPropertyName("reward_projection_status")]
        public string RewardProjectionStatus { get; set; } = string.Empty;

        [JsonPropertyName("rusty_key_donation_threshold")]
        public int? RustyKeyDonationThreshold { get; set; }

        [JsonPropertyName("reaches_rusty_key_threshold")]
        public bool? ReachesRustyKeyThreshold { get; set; }

        [JsonPropertyName("rusty_key_reward_action")]
        public string RustyKeyRewardAction { get; set; } = string.Empty;

        [JsonPropertyName("field_office_desk_action_raw")]
        public string FieldOfficeDeskActionRaw { get; set; } = string.Empty;

        [JsonPropertyName("field_office_target_piece_index")]
        public int? FieldOfficeTargetPieceIndex { get; set; }

        [JsonPropertyName("field_office_target_piece_kind")]
        public string FieldOfficeTargetPieceKind { get; set; } = string.Empty;

        [JsonPropertyName("field_office_target_set_kind")]
        public string FieldOfficeTargetSetKind { get; set; } = string.Empty;

        [JsonPropertyName("field_office_donated_piece_count_before")]
        public int? FieldOfficeDonatedPieceCountBefore { get; set; }

        [JsonPropertyName("field_office_donated_piece_count_after")]
        public int? FieldOfficeDonatedPieceCountAfter { get; set; }

        [JsonPropertyName("field_office_completes_set")]
        public bool? FieldOfficeCompletesSet { get; set; }

        [JsonPropertyName("field_office_new_reward_items_json")]
        public string FieldOfficeNewRewardItemsJson { get; set; } = string.Empty;

        [JsonPropertyName("field_office_rewards_before_json")]
        public string FieldOfficeRewardsBeforeJson { get; set; } = string.Empty;

        [JsonPropertyName("field_office_rewards_after_json")]
        public string FieldOfficeRewardsAfterJson { get; set; } = string.Empty;

        [JsonPropertyName("field_office_collected_nut_key")]
        public string FieldOfficeCollectedNutKey { get; set; } = string.Empty;

        [JsonPropertyName("field_office_collected_nut_before")]
        public bool? FieldOfficeCollectedNutBefore { get; set; }

        [JsonPropertyName("field_office_finale_ready_after")]
        public bool? FieldOfficeFinaleReadyAfter { get; set; }

        [JsonPropertyName("field_office_plants_restored_left_before")]
        public bool? FieldOfficePlantsRestoredLeftBefore { get; set; }

        [JsonPropertyName("field_office_plants_restored_right_before")]
        public bool? FieldOfficePlantsRestoredRightBefore { get; set; }

        [JsonPropertyName("field_office_finale_received_before")]
        public bool? FieldOfficeFinaleReceivedBefore { get; set; }

        [JsonPropertyName("field_office_golden_walnuts_found_before")]
        public int? FieldOfficeGoldenWalnutsFoundBefore { get; set; }

        [JsonPropertyName("field_office_projection_status")]
        public string FieldOfficeProjectionStatus { get; set; } = string.Empty;

        [JsonPropertyName("field_office_fixture_case")]
        public string FieldOfficeFixtureCase { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_action_raw")]
        public string FieldOfficeSurveyActionRaw { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_kind")]
        public string FieldOfficeSurveyKind { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_answer")]
        public int? FieldOfficeSurveyAnswer { get; set; }

        [JsonPropertyName("field_office_survey_answer_minimum")]
        public int? FieldOfficeSurveyAnswerMinimum { get; set; }

        [JsonPropertyName("field_office_survey_answer_maximum")]
        public int? FieldOfficeSurveyAnswerMaximum { get; set; }

        [JsonPropertyName("field_office_survey_prompt_question_key")]
        public string FieldOfficeSurveyPromptQuestionKey { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_prompt_response_key")]
        public string FieldOfficeSurveyPromptResponseKey { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_answer_question_key")]
        public string FieldOfficeSurveyAnswerQuestionKey { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_answer_response_key")]
        public string FieldOfficeSurveyAnswerResponseKey { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_plant_restored_before")]
        public bool? FieldOfficeSurveyPlantRestoredBefore { get; set; }

        [JsonPropertyName("field_office_survey_plant_restored_after")]
        public bool? FieldOfficeSurveyPlantRestoredAfter { get; set; }

        [JsonPropertyName("field_office_survey_failed_today_before")]
        public bool? FieldOfficeSurveyFailedTodayBefore { get; set; }

        [JsonPropertyName("field_office_survey_failed_today_after")]
        public bool? FieldOfficeSurveyFailedTodayAfter { get; set; }

        [JsonPropertyName("field_office_survey_walnut_debris_count_before")]
        public int? FieldOfficeSurveyWalnutDebrisCountBefore { get; set; }

        [JsonPropertyName("field_office_survey_walnut_debris_count_after")]
        public int? FieldOfficeSurveyWalnutDebrisCountAfter { get; set; }

        [JsonPropertyName("field_office_survey_walnut_debris_spawn_count")]
        public int? FieldOfficeSurveyWalnutDebrisSpawnCount { get; set; }

        [JsonPropertyName("field_office_survey_golden_walnuts_found_after")]
        public int? FieldOfficeSurveyGoldenWalnutsFoundAfter { get; set; }

        [JsonPropertyName("field_office_survey_golden_walnuts_found_delta")]
        public int? FieldOfficeSurveyGoldenWalnutsFoundDelta { get; set; }

        [JsonPropertyName("field_office_survey_output_delivery")]
        public string FieldOfficeSurveyOutputDelivery { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_expected_finale_trigger_after")]
        public bool? FieldOfficeSurveyExpectedFinaleTriggerAfter { get; set; }

        [JsonPropertyName("field_office_survey_donated_piece_count_before")]
        public int? FieldOfficeSurveyDonatedPieceCountBefore { get; set; }

        [JsonPropertyName("field_office_survey_fixture_case")]
        public string FieldOfficeSurveyFixtureCase { get; set; } = string.Empty;

        [JsonPropertyName("field_office_survey_answer_mode")]
        public string FieldOfficeSurveyAnswerMode { get; set; } = string.Empty;

        [JsonPropertyName("route_state")]
        public string RouteState { get; set; } = string.Empty;

        [JsonPropertyName("purchase_kind")]
        public string PurchaseKind { get; set; } = string.Empty;

        [JsonPropertyName("join_action_raw")]
        public string JoinActionRaw { get; set; } = string.Empty;

        [JsonPropertyName("project_id")]
        public string ProjectId { get; set; } = string.Empty;

        [JsonPropertyName("button_number")]
        public int? ButtonNumber { get; set; }

        [JsonPropertyName("cc_mail_id")]
        public string CcMailId { get; set; } = string.Empty;

        [JsonPropertyName("joja_mail_id")]
        public string JojaMailId { get; set; } = string.Empty;

        [JsonPropertyName("expected_money_before")]
        public int? ExpectedMoneyBefore { get; set; }

        [JsonPropertyName("price")]
        public int? Price { get; set; }

        [JsonPropertyName("expected_money_after")]
        public int? ExpectedMoneyAfter { get; set; }

        [JsonPropertyName("expected_mail_for_tomorrow")]
        public string ExpectedMailForTomorrow { get; set; } = string.Empty;

        [JsonPropertyName("expected_greeting_before")]
        public bool? ExpectedGreetingBefore { get; set; }

        [JsonPropertyName("expected_greeting_after")]
        public bool? ExpectedGreetingAfter { get; set; }

        [JsonPropertyName("required_event_id")]
        public string RequiredEventId { get; set; } = string.Empty;

        [JsonPropertyName("native_contract")]
        public string NativeContract { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_projection_fingerprint")]
        public string ToolUpgradeProjectionFingerprint { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_lifecycle_stage")]
        public string ToolUpgradeLifecycleStage { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_action_raw")]
        public string ToolUpgradeActionRaw { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_action_token")]
        public string ToolUpgradeActionToken { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_source_slot_index")]
        public int? ToolUpgradeSourceSlotIndex { get; set; }

        [JsonPropertyName("tool_upgrade_source_qualified_item_id")]
        public string ToolUpgradeSourceQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_source_item_id")]
        public string ToolUpgradeSourceItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_source_level")]
        public int? ToolUpgradeSourceLevel { get; set; }

        [JsonPropertyName("tool_upgrade_target_qualified_item_id")]
        public string ToolUpgradeTargetQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_target_item_id")]
        public string ToolUpgradeTargetItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_target_level")]
        public int? ToolUpgradeTargetLevel { get; set; }

        [JsonPropertyName("tool_upgrade_money_before")]
        public int? ToolUpgradeMoneyBefore { get; set; }

        [JsonPropertyName("tool_upgrade_price_gold")]
        public int? ToolUpgradePriceGold { get; set; }

        [JsonPropertyName("tool_upgrade_trade_qualified_item_id")]
        public string ToolUpgradeTradeQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_trade_item_id")]
        public string ToolUpgradeTradeItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_trade_amount")]
        public int? ToolUpgradeTradeAmount { get; set; }

        [JsonPropertyName("tool_upgrade_trade_available_before")]
        public int? ToolUpgradeTradeAvailableBefore { get; set; }

        [JsonPropertyName("tool_upgrade_trade_stacks_json")]
        public string ToolUpgradeTradeStacksJson { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_expected_days_left_after")]
        public int? ToolUpgradeExpectedDaysLeftAfter { get; set; }

        [JsonPropertyName("tool_upgrade_pending_qualified_item_id")]
        public string ToolUpgradePendingQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_pending_item_id")]
        public string ToolUpgradePendingItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_pending_level")]
        public int? ToolUpgradePendingLevel { get; set; }

        [JsonPropertyName("tool_upgrade_days_left_before")]
        public int? ToolUpgradeDaysLeftBefore { get; set; }

        [JsonPropertyName("tool_upgrade_free_slots_before")]
        public int? ToolUpgradeFreeSlotsBefore { get; set; }

        [JsonPropertyName("joja_fixture_case")]
        public string JojaFixtureCase { get; set; } = string.Empty;

        [JsonPropertyName("bundle_data_key")]
        public string BundleDataKey { get; set; } = string.Empty;

        [JsonPropertyName("community_center_fixture_case")]
        public string CommunityCenterFixtureCase { get; set; } = string.Empty;

        [JsonPropertyName("community_center_note_tile_x")]
        public int? CommunityCenterNoteTileX { get; set; }

        [JsonPropertyName("community_center_note_tile_y")]
        public int? CommunityCenterNoteTileY { get; set; }

        [JsonPropertyName("bundle_id")]
        public int? BundleId { get; set; }

        [JsonPropertyName("bundle_area_id")]
        public int? BundleAreaId { get; set; }

        [JsonPropertyName("bundle_area_name")]
        public string BundleAreaName { get; set; } = string.Empty;

        [JsonPropertyName("reward_claim_mode")]
        public string RewardClaimMode { get; set; } = string.Empty;

        [JsonPropertyName("bundle_ingredient_index")]
        public int? BundleIngredientIndex { get; set; }

        [JsonPropertyName("expected_item_quality")]
        public int? ExpectedItemQuality { get; set; }

        [JsonPropertyName("required_stack")]
        public int? RequiredStack { get; set; }

        [JsonPropertyName("inventory_item_total_before")]
        public int? InventoryItemTotalBefore { get; set; }

        [JsonPropertyName("inventory_item_total_after")]
        public int? InventoryItemTotalAfter { get; set; }

        [JsonPropertyName("bundle_required_slot_count")]
        public int? BundleRequiredSlotCount { get; set; }

        [JsonPropertyName("expected_bundle_completed_count_before")]
        public int? ExpectedBundleCompletedCountBefore { get; set; }

        [JsonPropertyName("expected_bundle_completed_count_after")]
        public int? ExpectedBundleCompletedCountAfter { get; set; }

        [JsonPropertyName("expected_bundle_complete_after")]
        public bool? ExpectedBundleCompleteAfter { get; set; }

        [JsonPropertyName("expected_bundle_reward_available_after")]
        public bool? ExpectedBundleRewardAvailableAfter { get; set; }

        [JsonPropertyName("expected_complete_bundle_count_after")]
        public int? ExpectedCompleteBundleCountAfter { get; set; }

        [JsonPropertyName("completes_area")]
        public bool? CompletesArea { get; set; }

        [JsonPropertyName("expected_area_complete_after")]
        public bool? ExpectedAreaCompleteAfter { get; set; }

        [JsonPropertyName("area_completion_mail_id")]
        public string AreaCompletionMailId { get; set; } = string.Empty;

        [JsonPropertyName("expected_area_completion_mail_pending_after")]
        public bool? ExpectedAreaCompletionMailPendingAfter { get; set; }

        [JsonPropertyName("expected_bulletin_thank_you_pending_after")]
        public bool? ExpectedBulletinThankYouPendingAfter { get; set; }

        [JsonPropertyName("expected_all_areas_complete_after")]
        public bool? ExpectedAllAreasCompleteAfter { get; set; }

        [JsonPropertyName("newly_appearing_note_area_ids_json")]
        public string NewlyAppearingNoteAreaIdsJson { get; set; } = string.Empty;

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.ExpectedMineLevelDelta)]
        public int? ExpectedMineLevelDelta { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.ExpectedMineLevelAfter)]
        public int? ExpectedMineLevelAfter { get; set; }

        [JsonPropertyName("expected_health_cost")]
        public int? ExpectedHealthCost { get; set; }

        [JsonPropertyName("expected_health_after")]
        public int? ExpectedHealthAfter { get; set; }

        [JsonPropertyName("retreat_reason")]
        public string RetreatReason { get; set; } = string.Empty;
    }

    public sealed partial class TrainingExecutionResult
    {
        [JsonPropertyName("schema_version")]
        public string SchemaVersion { get; set; } = "training_execution_result.v1";

        [JsonPropertyName("run_id")]
        public string RunId { get; set; } = string.Empty;

        [JsonPropertyName("queue_id")]
        public string QueueId { get; set; } = string.Empty;

        [JsonPropertyName("queue_item_id")]
        public string QueueItemId { get; set; } = string.Empty;

        [JsonPropertyName("before_state_hash")]
        public string BeforeStateHash { get; set; } = string.Empty;

        [JsonPropertyName("option_id")]
        public string OptionId { get; set; } = string.Empty;

        [JsonPropertyName("status")]
        public string Status { get; set; } = "blocked";

        [JsonPropertyName("feedback_available")]
        public bool FeedbackAvailable { get; set; }

        [JsonPropertyName("watered_count")]
        public int WateredCount { get; set; }

        [JsonPropertyName("energy_before")]
        public double EnergyBefore { get; set; }

        [JsonPropertyName("energy_after")]
        public double EnergyAfter { get; set; }

        [JsonPropertyName("target_location")]
        public string TargetLocation { get; set; } = string.Empty;

        [JsonPropertyName("target_tile_x")]
        public int? TargetTileX { get; set; }

        [JsonPropertyName("target_tile_y")]
        public int? TargetTileY { get; set; }

        [JsonPropertyName("tool_qualified_item_id")]
        public string ToolQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("tool_upgrade_level")]
        public int? ToolUpgradeLevel { get; set; }

        [JsonPropertyName("tool_power")]
        public int? ToolPower { get; set; }

        [JsonPropertyName("tool_use_count")]
        public int? ToolUseCount { get; set; }

        [JsonPropertyName("water_before")]
        public int? WaterBefore { get; set; }

        [JsonPropertyName("water_after")]
        public int? WaterAfter { get; set; }

        [JsonPropertyName("estimated_ticks")]
        public int? EstimatedTicks { get; set; }

        [JsonPropertyName("actual_ticks")]
        public int? ActualTicks { get; set; }

        [JsonPropertyName("failure_category")]
        public string FailureCategory { get; set; } = string.Empty;

        [JsonPropertyName("training_impact_scope")]
        public string TrainingImpactScope { get; set; } = string.Empty;

        [JsonPropertyName("started_at")]
        public string StartedAt { get; set; } = string.Empty;

        [JsonPropertyName("completed_at")]
        public string CompletedAt { get; set; } = string.Empty;

        [JsonPropertyName("changed_facts")]
        public SimulatedFactChange[] ChangedFacts { get; set; } = Array.Empty<SimulatedFactChange>();

        [JsonPropertyName("primitive_kind")]
        public string PrimitiveKind { get; set; } = string.Empty;

        [JsonPropertyName("primitive_verification_status")]
        public string PrimitiveVerificationStatus { get; set; } = "not_applicable";

        [JsonPropertyName("primitive_verification_reasons")]
        public string[] PrimitiveVerificationReasons { get; set; } = Array.Empty<string>();

        [JsonPropertyName("requested_effect")]
        public string RequestedEffect { get; set; } = string.Empty;

        [JsonPropertyName("observed_effect")]
        public string ObservedEffect { get; set; } = string.Empty;

        [JsonPropertyName("combat_target_runtime_type")]
        public string CombatTargetRuntimeType { get; set; } = string.Empty;

        [JsonPropertyName("combat_target_runtime_identity")]
        public string CombatTargetRuntimeIdentity { get; set; } = string.Empty;

        [JsonPropertyName("combat_target_name")]
        public string CombatTargetName { get; set; } = string.Empty;

        [JsonPropertyName("combat_attack_count")]
        public int? CombatAttackCount { get; set; }

        [JsonPropertyName("combat_hit_count")]
        public int? CombatHitCount { get; set; }

        [JsonPropertyName("combat_target_health_sequence")]
        public int[] CombatTargetHealthSequence { get; set; } = Array.Empty<int>();

        [JsonPropertyName("combat_player_health_sequence")]
        public int[] CombatPlayerHealthSequence { get; set; } = Array.Empty<int>();

        [JsonPropertyName("combat_damage_taken")]
        public int? CombatDamageTaken { get; set; }

        [JsonPropertyName("combat_target_defeated")]
        public bool? CombatTargetDefeated { get; set; }

        [JsonPropertyName("combat_method")]
        public string CombatMethod { get; set; } = string.Empty;

        [JsonPropertyName("combat_terminal_state")]
        public string CombatTerminalState { get; set; } = string.Empty;

        [JsonPropertyName("combat_intent")]
        public string CombatIntent { get; set; } = string.Empty;

        [JsonPropertyName("combat_consumable_qualified_item_id")]
        public string CombatConsumableQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("combat_consumable_count_before")]
        public int? CombatConsumableCountBefore { get; set; }

        [JsonPropertyName("combat_consumable_count_after")]
        public int? CombatConsumableCountAfter { get; set; }

        [JsonPropertyName(TrainingExecutionParameterBindings.Mining.BombRadiusTiles)]
        public int? BombRadiusTiles { get; set; }

        [JsonPropertyName("bomb_escape_tile_x")]
        public int? BombEscapeTileX { get; set; }

        [JsonPropertyName("bomb_escape_tile_y")]
        public int? BombEscapeTileY { get; set; }

        [JsonPropertyName("bomb_object_count_before")]
        public int? BombObjectCountBefore { get; set; }

        [JsonPropertyName("bomb_object_count_after")]
        public int? BombObjectCountAfter { get; set; }

        [JsonPropertyName("recovery_food_slot_index")]
        public int? RecoveryFoodSlotIndex { get; set; }

        [JsonPropertyName("recovery_food_qualified_item_id")]
        public string RecoveryFoodQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("recovery_food_stack_before")]
        public int? RecoveryFoodStackBefore { get; set; }

        [JsonPropertyName("recovery_food_stack_after")]
        public int? RecoveryFoodStackAfter { get; set; }

        [JsonPropertyName("recovery_health_before")]
        public int? RecoveryHealthBefore { get; set; }

        [JsonPropertyName("recovery_health_after")]
        public int? RecoveryHealthAfter { get; set; }

        [JsonPropertyName("recovery_restore_slot_index")]
        public int? RecoveryRestoreSlotIndex { get; set; }

        [JsonPropertyName("recovery_safety_status")]
        public string RecoverySafetyStatus { get; set; } = string.Empty;

        [JsonPropertyName("shaft_mine_level_before")]
        public int? ShaftMineLevelBefore { get; set; }

        [JsonPropertyName("shaft_mine_level_after")]
        public int? ShaftMineLevelAfter { get; set; }

        [JsonPropertyName("shaft_level_delta")]
        public int? ShaftLevelDelta { get; set; }

        [JsonPropertyName("shaft_health_before")]
        public int? ShaftHealthBefore { get; set; }

        [JsonPropertyName("shaft_health_after")]
        public int? ShaftHealthAfter { get; set; }

        [JsonPropertyName("shaft_native_dialogue_handled")]
        public bool? ShaftNativeDialogueHandled { get; set; }

        [JsonPropertyName("retreat_reason")]
        public string RetreatReason { get; set; } = string.Empty;

        [JsonPropertyName("retreat_mine_level_before")]
        public int? RetreatMineLevelBefore { get; set; }

        [JsonPropertyName("retreat_time_before")]
        public int? RetreatTimeBefore { get; set; }

        [JsonPropertyName("retreat_health_before")]
        public int? RetreatHealthBefore { get; set; }

        [JsonPropertyName("retreat_energy_before")]
        public double? RetreatEnergyBefore { get; set; }

        [JsonPropertyName("retreat_destination")]
        public string RetreatDestination { get; set; } = string.Empty;

        [JsonPropertyName("retreat_native_dialogue_handled")]
        public bool? RetreatNativeDialogueHandled { get; set; }

        [JsonPropertyName("block_reasons")]
        public string[] BlockReasons { get; set; } = Array.Empty<string>();

        [JsonPropertyName("social_npc_name")]
        public string SocialNpcName { get; set; } = string.Empty;

        [JsonPropertyName("social_npc_location_before")]
        public string SocialNpcLocationBefore { get; set; } = string.Empty;

        [JsonPropertyName("social_npc_location_after")]
        public string SocialNpcLocationAfter { get; set; } = string.Empty;

        [JsonPropertyName("social_npc_tile_x_before")]
        public int? SocialNpcTileXBefore { get; set; }

        [JsonPropertyName("social_npc_tile_y_before")]
        public int? SocialNpcTileYBefore { get; set; }

        [JsonPropertyName("social_npc_tile_x_after")]
        public int? SocialNpcTileXAfter { get; set; }

        [JsonPropertyName("social_npc_tile_y_after")]
        public int? SocialNpcTileYAfter { get; set; }

        [JsonPropertyName("social_npc_visible_before")]
        public bool? SocialNpcVisibleBefore { get; set; }

        [JsonPropertyName("social_npc_visible_after")]
        public bool? SocialNpcVisibleAfter { get; set; }

        [JsonPropertyName("social_npc_sleeping_before")]
        public bool? SocialNpcSleepingBefore { get; set; }

        [JsonPropertyName("social_npc_sleeping_after")]
        public bool? SocialNpcSleepingAfter { get; set; }

        [JsonPropertyName("social_npc_present_before")]
        public bool? SocialNpcPresentBefore { get; set; }

        [JsonPropertyName("social_npc_present_after")]
        public bool? SocialNpcPresentAfter { get; set; }

        [JsonPropertyName("social_npc_ordinary_before")]
        public bool? SocialNpcOrdinaryBefore { get; set; }

        [JsonPropertyName("social_npc_ordinary_after")]
        public bool? SocialNpcOrdinaryAfter { get; set; }

        [JsonPropertyName("social_player_tile_x_before")]
        public int? SocialPlayerTileXBefore { get; set; }

        [JsonPropertyName("social_player_tile_y_before")]
        public int? SocialPlayerTileYBefore { get; set; }

        [JsonPropertyName("social_player_tile_x_after")]
        public int? SocialPlayerTileXAfter { get; set; }

        [JsonPropertyName("social_player_tile_y_after")]
        public int? SocialPlayerTileYAfter { get; set; }

        [JsonPropertyName("social_player_facing_before")]
        public int? SocialPlayerFacingBefore { get; set; }

        [JsonPropertyName("social_player_facing_after")]
        public int? SocialPlayerFacingAfter { get; set; }

        [JsonPropertyName("social_player_selected_slot_before")]
        public int? SocialPlayerSelectedSlotBefore { get; set; }

        [JsonPropertyName("social_player_selected_slot_after")]
        public int? SocialPlayerSelectedSlotAfter { get; set; }

        [JsonPropertyName("social_action_kind")]
        public string SocialActionKind { get; set; } = string.Empty;

        [JsonPropertyName("social_native_handled")]
        public bool? SocialNativeHandled { get; set; }

        [JsonPropertyName("social_gift_item_id_before")]
        public string SocialGiftItemIdBefore { get; set; } = string.Empty;

        [JsonPropertyName("social_gift_item_id_after")]
        public string SocialGiftItemIdAfter { get; set; } = string.Empty;

        [JsonPropertyName("social_gift_stack_before")]
        public int? SocialGiftStackBefore { get; set; }

        [JsonPropertyName("social_gift_stack_after")]
        public int? SocialGiftStackAfter { get; set; }

        [JsonPropertyName("social_gift_quality_before")]
        public int? SocialGiftQualityBefore { get; set; }

        [JsonPropertyName("social_gift_quality_after")]
        public int? SocialGiftQualityAfter { get; set; }

        [JsonPropertyName("social_gift_slot_before")]
        public int? SocialGiftSlotBefore { get; set; }

        [JsonPropertyName("social_gift_slot_after")]
        public int? SocialGiftSlotAfter { get; set; }

        [JsonPropertyName("social_friendship_points_before")]
        public int? SocialFriendshipPointsBefore { get; set; }

        [JsonPropertyName("social_friendship_points_after")]
        public int? SocialFriendshipPointsAfter { get; set; }

        [JsonPropertyName("social_talked_to_today_before")]
        public bool? SocialTalkedToTodayBefore { get; set; }

        [JsonPropertyName("social_talked_to_today_after")]
        public bool? SocialTalkedToTodayAfter { get; set; }

        [JsonPropertyName("social_gifts_today_before")]
        public int? SocialGiftsTodayBefore { get; set; }

        [JsonPropertyName("social_gifts_today_after")]
        public int? SocialGiftsTodayAfter { get; set; }

        [JsonPropertyName("social_gifts_this_week_before")]
        public int? SocialGiftsThisWeekBefore { get; set; }

        [JsonPropertyName("social_gifts_this_week_after")]
        public int? SocialGiftsThisWeekAfter { get; set; }

        [JsonPropertyName("partnership_friendship_status_before")]
        public string PartnershipFriendshipStatusBefore { get; set; } = string.Empty;

        [JsonPropertyName("partnership_friendship_status_after")]
        public string PartnershipFriendshipStatusAfter { get; set; } = string.Empty;

        [JsonPropertyName("partnership_spouse_before")]
        public string PartnershipSpouseBefore { get; set; } = string.Empty;

        [JsonPropertyName("partnership_spouse_after")]
        public string PartnershipSpouseAfter { get; set; } = string.Empty;

        [JsonPropertyName("partnership_roommate_marriage_before")]
        public bool? PartnershipRoommateMarriageBefore { get; set; }

        [JsonPropertyName("partnership_roommate_marriage_after")]
        public bool? PartnershipRoommateMarriageAfter { get; set; }

        [JsonPropertyName("partnership_wedding_date_total_days_before")]
        public int? PartnershipWeddingDateTotalDaysBefore { get; set; }

        [JsonPropertyName("partnership_wedding_date_total_days_after")]
        public int? PartnershipWeddingDateTotalDaysAfter { get; set; }

        [JsonPropertyName("social_menu_open_before")]
        public bool? SocialMenuOpenBefore { get; set; }

        [JsonPropertyName("social_menu_open_after")]
        public bool? SocialMenuOpenAfter { get; set; }

        [JsonPropertyName("social_menu_type_before")]
        public string SocialMenuTypeBefore { get; set; } = string.Empty;

        [JsonPropertyName("social_menu_type_after")]
        public string SocialMenuTypeAfter { get; set; } = string.Empty;

        [JsonPropertyName("social_current_dialogue_count_before")]
        public int? SocialCurrentDialogueCountBefore { get; set; }

        [JsonPropertyName("social_current_dialogue_count_after")]
        public int? SocialCurrentDialogueCountAfter { get; set; }

        [JsonPropertyName("social_current_dialogue_key_before")]
        public string SocialCurrentDialogueKeyBefore { get; set; } = string.Empty;

        [JsonPropertyName("social_current_dialogue_key_after")]
        public string SocialCurrentDialogueKeyAfter { get; set; } = string.Empty;

        [JsonPropertyName("social_current_dialogue_speaker_name_before")]
        public string SocialCurrentDialogueSpeakerNameBefore { get; set; } = string.Empty;

        [JsonPropertyName("social_current_dialogue_speaker_name_after")]
        public string SocialCurrentDialogueSpeakerNameAfter { get; set; } = string.Empty;

        [JsonPropertyName("social_dialogue_open_before")]
        public bool? SocialDialogueOpenBefore { get; set; }

        [JsonPropertyName("social_dialogue_open_after")]
        public bool? SocialDialogueOpenAfter { get; set; }

        [JsonPropertyName("social_friendship_row_exists_before")]
        public bool? SocialFriendshipRowExistsBefore { get; set; }

        [JsonPropertyName("social_friendship_row_exists_after")]
        public bool? SocialFriendshipRowExistsAfter { get; set; }

        [JsonPropertyName("ship_slot_index")]
        public int? ShipSlotIndex { get; set; }

        [JsonPropertyName("ship_qualified_item_id")]
        public string ShipQualifiedItemId { get; set; } = string.Empty;

        [JsonPropertyName("ship_inventory_count_before")]
        public int? ShipInventoryCountBefore { get; set; }

        [JsonPropertyName("ship_inventory_count_after")]
        public int? ShipInventoryCountAfter { get; set; }

        [JsonPropertyName("ship_bin_count_before")]
        public int? ShipBinCountBefore { get; set; }

        [JsonPropertyName("ship_bin_count_after")]
        public int? ShipBinCountAfter { get; set; }

        [JsonPropertyName("ship_bin_total_count_before")]
        public int? ShipBinTotalCountBefore { get; set; }

        [JsonPropertyName("ship_bin_total_count_after")]
        public int? ShipBinTotalCountAfter { get; set; }

        [JsonPropertyName("ship_bin_distinct_count_before")]
        public int? ShipBinDistinctCountBefore { get; set; }

        [JsonPropertyName("ship_bin_distinct_count_after")]
        public int? ShipBinDistinctCountAfter { get; set; }

        [JsonPropertyName("ship_bin_signature_before")]
        public string ShipBinSignatureBefore { get; set; } = string.Empty;

        [JsonPropertyName("ship_bin_signature_after")]
        public string ShipBinSignatureAfter { get; set; } = string.Empty;

        [JsonPropertyName("ship_pending_receipt_path")]
        public string ShipPendingReceiptPath { get; set; } = string.Empty;

        [JsonPropertyName("ship_basic_shipped_count_before")]
        public int? ShipBasicShippedCountBefore { get; set; }

        [JsonPropertyName("ship_item_id")]
        public string ShipItemId { get; set; } = string.Empty;

        [JsonPropertyName("ship_before_slot_stack")]
        public int? ShipBeforeSlotStack { get; set; }

        [JsonPropertyName("ship_after_slot_stack")]
        public int? ShipAfterSlotStack { get; set; }

        [JsonPropertyName("ship_before_slot_qualified_id")]
        public string ShipBeforeSlotQualifiedId { get; set; } = string.Empty;

        [JsonPropertyName("ship_after_slot_qualified_id")]
        public string ShipAfterSlotQualifiedId { get; set; } = string.Empty;

        [JsonPropertyName("ship_source_date")]
        public string ShipSourceDate { get; set; } = string.Empty;

        [JsonPropertyName("dialogue_native_handled")]
        public bool? DialogueNativeHandled { get; set; }

        [JsonPropertyName("dialogue_press_attempts")]
        public int? DialoguePressAttempts { get; set; }

        [JsonPropertyName("dialogue_advance_ticks")]
        public int? DialogueAdvanceTicks { get; set; }

        [JsonPropertyName("dialogue_menu_type_before")]
        public string DialogueMenuTypeBefore { get; set; } = string.Empty;

        [JsonPropertyName("dialogue_menu_type_after")]
        public string DialogueMenuTypeAfter { get; set; } = string.Empty;

        [JsonPropertyName("dialogue_is_question_before")]
        public bool? DialogueIsQuestionBefore { get; set; }

        [JsonPropertyName("dialogue_is_question_after")]
        public bool? DialogueIsQuestionAfter { get; set; }

        [JsonPropertyName("dialogue_response_count_before")]
        public int? DialogueResponseCountBefore { get; set; }

        [JsonPropertyName("dialogue_response_count_after")]
        public int? DialogueResponseCountAfter { get; set; }

        [JsonPropertyName("dialogue_speaker_name_before")]
        public string DialogueSpeakerNameBefore { get; set; } = string.Empty;

        [JsonPropertyName("dialogue_speaker_name_after")]
        public string DialogueSpeakerNameAfter { get; set; } = string.Empty;

        [JsonPropertyName("dialogue_event_up_before")]
        public bool? DialogueEventUpBefore { get; set; }

        [JsonPropertyName("dialogue_event_up_after")]
        public bool? DialogueEventUpAfter { get; set; }

        [JsonPropertyName("pet_id")]
        public string PetId { get; set; } = string.Empty;

        [JsonPropertyName("pet_friendship_before")]
        public int? PetFriendshipBefore { get; set; }

        [JsonPropertyName("pet_friendship_after")]
        public int? PetFriendshipAfter { get; set; }

        [JsonPropertyName("pet_last_pet_day_before")]
        public int? PetLastPetDayBefore { get; set; }

        [JsonPropertyName("pet_last_pet_day_before_missing")]
        public bool? PetLastPetDayBeforeMissing { get; set; }

        [JsonPropertyName("pet_last_pet_day_after")]
        public int? PetLastPetDayAfter { get; set; }

        [JsonPropertyName("pet_times_pet_before")]
        public int? PetTimesPetBefore { get; set; }

        [JsonPropertyName("pet_times_pet_after")]
        public int? PetTimesPetAfter { get; set; }

        [JsonPropertyName("pet_granted_friendship_before")]
        public bool? PetGrantedFriendshipBefore { get; set; }

        [JsonPropertyName("pet_granted_friendship_after")]
        public bool? PetGrantedFriendshipAfter { get; set; }

        [JsonPropertyName("pet_love_mail_before")]
        public bool? PetLoveMailBefore { get; set; }

        [JsonPropertyName("pet_love_mail_after")]
        public bool? PetLoveMailAfter { get; set; }

        [JsonPropertyName("marnie_pet_adoption_mail_before_or_pending")]
        public bool? MarniePetAdoptionMailBeforeOrPending { get; set; }

        [JsonPropertyName("marnie_pet_adoption_mail_after_or_pending")]
        public bool? MarniePetAdoptionMailAfterOrPending { get; set; }

        [JsonPropertyName("pet_gift_trigger_expected")]
        public bool? PetGiftTriggerExpected { get; set; }

        [JsonPropertyName("pet_gift_debris_count_before")]
        public int? PetGiftDebrisCountBefore { get; set; }

        [JsonPropertyName("pet_gift_debris_count_after")]
        public int? PetGiftDebrisCountAfter { get; set; }

        [JsonPropertyName("pet_bowl_watered_before")]
        public bool? PetBowlWateredBefore { get; set; }

        [JsonPropertyName("pet_bowl_watered_after")]
        public bool? PetBowlWateredAfter { get; set; }

        [JsonPropertyName("pet_next_day_friendship_expected_after")]
        public int? PetNextDayFriendshipExpectedAfter { get; set; }

        [JsonPropertyName("pet_next_day_love_mail_expected_after")]
        public bool? PetNextDayLoveMailExpectedAfter { get; set; }

        [JsonPropertyName("pet_next_day_marnie_adoption_mail_expected_after")]
        public bool? PetNextDayMarnieAdoptionMailExpectedAfter { get; set; }

        [JsonPropertyName("pet_next_day_settlement_status")]
        public string PetNextDaySettlementStatus { get; set; } = string.Empty;

        [JsonPropertyName("pet_bowl_pending_receipt_path")]
        public string PetBowlPendingReceiptPath { get; set; } = string.Empty;
    }
}
