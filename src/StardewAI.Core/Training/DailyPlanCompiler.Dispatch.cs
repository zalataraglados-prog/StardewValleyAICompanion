using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;

namespace StardewAI.Core.Training
{
    public sealed partial class DailyPlanCompiler
    {
        private static readonly IReadOnlyDictionary<string, string[]> OptionCandidateCompilerKinds =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["farm.collect_animal_products"] = new[] { "collect_animal_product" },
                ["animals.purchase"] = new[] { "route_connector_tile", "interact_endpoint", "animal_purchase_select_service", "animal_purchase_navigate_location_page", "animal_purchase_select_location", "purchase_animal" },
                ["animals.manage_animal"] = new[] { "route_connector_tile", "manage_animal" },
                ["crafting.cook_recipe"] = new[] { "route_connector_tile", "cook_recipe" },
                ["crafting.forge_item"] = new[] { "route_connector_tile", "forge_item" },
                ["tailoring.sew_item"] = new[] { "route_connector_tile", "tailor_item" },
                ["buildings.construct"] = new[] { "route_connector_tile", "construct_building", "upgrade_building" },
                ["buildings.change_skin"] = new[] { "route_connector_tile", "change_building_skin" },
                ["buildings.paint"] = new[] { "route_connector_tile", "paint_building_region" },
                ["farm.care_for_pets"] = new[] { "pet_daily_interaction", "fill_pet_bowl" },
                ["museum.donate_items"] = new[] { "route_connector_tile", "donate_museum_item" },
                ["island.field_office_donate"] = new[] { "route_connector_tile", "donate_field_office_piece" },
                ["island.field_office_survey"] = new[] { "route_connector_tile", "answer_field_office_survey" },
                ["island.complete_gourmand_request"] = new[] { "route_connector_tile", "advance_gourmand_request" },
                ["minigame.play_calico_jack"] = new[] { "route_connector_tile", "play_calico_jack" },
                ["minigame.play_slots"] = new[] { "route_connector_tile", "play_slots" },
                ["minigame.play_crane_game"] = new[] { "route_connector_tile", "play_crane_game" },
                ["minigame.play_darts"] = new[] { "route_connector_tile", "play_darts" },
                ["minigame.play_prairie_king"] = new[] { "route_connector_tile", "play_prairie_king" },
                ["festival.manage_grange_display"] = new[] { "manage_grange_display" },
                ["festival.play_fishing_game"] = new[] { "play_fair_fishing_game" },
                ["festival.play_slingshot_game"] = new[] { "play_fair_slingshot_game" },
                ["festival.play_strength_game"] = new[] { "play_fair_strength_game" },
                ["festival.spin_wheel"] = new[] { "spin_fair_wheel" },
                ["community_center.donate_bundle_items"] = new[] { "route_connector_tile", "read_first_junimo_note", "donate_community_center_item", "pay_community_center_vault_bundle", "claim_community_center_bundle_reward" },
                ["joja.advance_development"] = new[] { "purchase_joja_membership", "purchase_joja_project" },
                ["quest.accept_daily"] = new[] { "route_connector_tile", "daily_quest_board_approach", "accept_daily_quest" },
                ["quest.accept_special_order"] = new[] { "route_connector_tile", "special_order_board_approach", "special_order_board_open", "special_order_board_dialogue_advance", "accept_special_order" },
                ["quest.claim_reward"] = new[] { "claim_quest_reward" },
                ["quest.cancel"] = new[] { "cancel_quest" },
                ["rewards.claim_adventure_guild_reward"] = new[] { "claim_adventure_guild_reward" },
                ["rewards.claim_prize_ticket"] = new[] { "route_connector_tile", "claim_prize_ticket" },
                ["skills.claim_mastery"] = new[] { "route_connector_tile", "claim_mastery" },
                ["social.emote"] = new[] { "perform_emote" },
                ["social.watch_movie"] = new[]
                {
                    "route_connector_tile", "interact_endpoint", "buy_shop_item", "recovery_close_menu",
                    "watch_movie_invite_guest", "watch_movie_enter", "watch_movie_wait_guest",
                    "watch_movie_concession", "watch_movie_screening"
                },
                ["story.advance_event"] = new[] { "advance_story_event_automatic", "advance_story_event_choice" },
                ["story.advance_event_minigame"] = new[] { "advance_story_event_minigame_passive", "advance_story_event_minigame_choice" },
                ["quest.advance"] = QuestActionCoverageCatalog.BoundCandidateKinds.ToArray(),
                ["farm.maintain_crops"] = new[] { "water_crop_tile", "harvest_crop_tile", "harvest_giant_crop_tile", "plant_seed_tile", "apply_fertilizer_tile" },
                ["farm.process_machines"] = new[]
                {
                    "collect_machine_output_tile",
                    "load_machine_input_tile",
                    "name_hatched_animal",
                    "craft_machine_item",
                    "craft_storage_item",
                    "place_machine_item",
                    "relocate_machine_item",
                    "place_storage_item",
                    "route_connector_tile"
                },
                ["farm.collect_machine_outputs"] = new[] { "collect_machine_output_tile" },
                ["farm.load_supported_machine_input"] = new[] { "load_machine_input_tile" },
                ["farm.establish_supported_machine_capacity"] = new[] { "craft_machine_item", "place_machine_item", "load_machine_input_tile" },
                ["farm.fulfill_machine_task_demand"] = new[] { "load_machine_input_tile", "collect_machine_output_tile" },
                ["economy.buy_supplies"] = new[] { "route_connector_tile", "interact_endpoint", "buy_shop_item" },
                ["economy.sell_items"] = new[] { "route_connector_tile", "interact_endpoint", "wait_for_shop_sale", "sell_shop_item" },
                ["economy.ship_items"] = new[] { "route_connector_tile", "ship_inventory_item_to_bin" },
                ["social.talk_npc"] = new[] { "route_connector_tile", "recovery_close_menu", "social_continuation_retry_wait", "social_talk_current" },
                ["social.gift_npc"] = new[] { "route_connector_tile", "recovery_close_menu", "social_continuation_retry_wait", "social_gift_current" },
                ["social.advance_partnership"] = new[] { "route_connector_tile", "recovery_close_menu", "social_continuation_retry_wait", "partnership_bouquet_current", "partnership_propose_marriage_current", "partnership_propose_roommate_current" },
                ["fishing.catch_fish"] = new[]
                {
                    "route_connector_tile", "catch_fish", "craft_rain_totem",
                    "use_rain_totem", "clear_obstacle_tile",
                    "clear_farm_resource_clump", "ship_inventory_item_to_bin",
                    "clear_current_location_resource_clump",
                    "collect_machine_output_tile", "load_machine_input_tile",
                    "collect_spawned_object", "harvest_bush", "harvest_crop_tile", "till_soil_tile", "crack_geode",
                    "answer_field_office_survey", "craft_machine_item",
                    "place_machine_item", "construct_building",
                    "upgrade_building", "animal_purchase_select_service",
                    "animal_purchase_navigate_location_page",
                    "animal_purchase_select_location", "purchase_animal",
                    "toggle_animal_door", "submit_tool_upgrade",
                    "claim_tool_upgrade", "interact_endpoint",
                    "advance_story_event_automatic", "advance_story_event_choice",
                    "advance_story_event_minigame_passive", "advance_story_event_minigame_choice",
                    "mailbox_approach", "open_mailbox_letter", "mail_input_wait", "process_open_letter",
                    "recovery_close_menu", Infrastructure.NativeNpcQuestionRecovery.CandidateKind, "recovery_resume_sleep_prompt",
                    "recovery_sleep_immediately", "recovery_return_home", "recovery_sleep_before_collapse"
                },
                ["fishing.collect_crab_pots"] = new[] { "route_connector_tile", "clear_obstacle_tile", "interact_endpoint", "buy_shop_item", "collect_crab_pot", "load_crab_pot_bait", "place_crab_pot", "craft_crab_pot", "recovery_close_menu", "recovery_resume_sleep_prompt", "recovery_sleep_immediately", "recovery_return_home", "recovery_sleep_before_collapse" },
                ["fishing.service_fish_ponds"] = new[] { "collect_fish_pond_output", "complete_fish_pond_request" },
                ["fishing.manage_fish_pond"] = new[] { "manage_fish_pond" },
                ["housing.advance_farmhouse"] = new[] { "purchase_farmhouse_upgrade", "purchase_farmhouse_expansion" },
                ["housing.renovate"] = new[] { "route_connector_tile", "renovate_home" },
                ["foraging.clear_green_rain_bushes"] = new[] { "clear_green_rain_resource_clump" },
                ["foraging.collect_spawned_objects"] = new[] { "collect_spawned_object" },
                ["foraging.excavate_artifact_spots"] = new[] { "clear_obstacle_tile" },
                ["foraging.harvest_spring_onions"] = new[] { "harvest_crop_tile" },
                ["foraging.harvest_bushes"] = new[] { "harvest_bush" },
                ["foraging.harvest_fruit_tree"] = new[] { "harvest_fruit_tree" },
                ["foraging.harvest_tree_product"] = new[] { "harvest_tree_product" },
                ["foraging.chop_wild_tree"] = new[] { "clear_obstacle_tile" },
                ["foraging.harvest_tree_moss"] = new[] { "clear_obstacle_tile" },
                ["foraging.rummage_garbage"] = new[] { "rummage_garbage" },
                ["foraging.harvest_ginger"] = new[] { "harvest_ginger" },
                ["foraging.pan_ore_spot"] = new[] { "pan_ore_spot" },
                ["mining.claim_reward_chests"] = new[] { "claim_mine_reward_chest" },
                ["mining.activate_calico_statue"] = new[] { "activate_calico_statue" },
                ["multiplayer.manage_wallet"] = new[] { "route_connector_tile", "manage_multiplayer_wallet" },
                ["multiplayer.send_chat"] = new[] { "send_multiplayer_chat" },
                ["player.choose_bobber"] = new[] { "route_connector_tile", "choose_bobber_style" },
                ["player.choose_jukebox_track"] = new[] { "route_connector_tile", "choose_jukebox_track" },
                ["player.customize"] = new[] { "route_connector_tile", "customize_player" },
                ["processing.crack_geode"] = new[] { "route_connector_tile", "crack_geode" },
                ["rewards.claim_pot_of_gold"] = new[] { "claim_pot_of_gold" },
                ["rewards.claim_starter_gift"] = new[] { "claim_starter_gift" },
                ["mining.choose_dwarf_statue_power"] = new[] { "choose_dwarf_statue_power" },
                ["rewards.claim_statue_blessing"] = new[] { "claim_statue_blessing" },
                ["world.rotate_house_plant"] = new[] { "rotate_house_plant" },
                ["world.play_singing_stone"] = new[] { "play_singing_stone" },
                ["world.tune_flute_block"] = new[] { "tune_flute_block" },
                ["world.tune_drum_block"] = new[] { "tune_drum_block" },
                ["farming.read_farm_computer_report"] = new[] { "read_farm_computer_report" },
                ["farming.collect_slime_ball"] = new[] { "collect_slime_ball" },
                ["animals.withdraw_feed_hopper_hay"] = new[] { "withdraw_feed_hopper_hay" },
                ["animals.collect_auto_grabber_contents"] = new[] { "collect_auto_grabber_contents" },
                ["movement.use_mini_obelisk"] = new[] { "use_mini_obelisk" },
                ["mining.use_elevator"] = new[] { "route_connector_tile", "mine_elevator_approach", "open_mine_elevator", "select_mine_elevator_floor" },
                ["skills.read_books"] = new[] { "read_inventory_book" },
                ["skills.choose_profession"] = new[] { "choose_profession" },
                ["mail.process_letter"] = new[] { "route_connector_tile", "mailbox_approach", "open_mailbox_letter", "mail_input_wait", "process_open_letter" },
                ["recovery.escape_object_trap"] = new[] { "recovery_escape_object_trap" }
            };

        public static IReadOnlyCollection<string> OptionCompilerIds =>
            OptionCandidateCompilerKinds.Keys.OrderBy(value => value, StringComparer.Ordinal).ToArray();

        public static bool HasOptionCompiler(string optionId)
        {
            return OptionCandidateCompilerKinds.ContainsKey(optionId);
        }

        public static IReadOnlyCollection<string> OptionCompilerCandidateKinds(string optionId)
        {
            return OptionCandidateCompilerKinds.TryGetValue(optionId, out var kinds)
                ? kinds.ToArray()
                : Array.Empty<string>();
        }

        private static IEnumerable<SmallModelPlanStep> CandidateSteps(PolicyEventCandidatePrediction candidate, bool nativeStoryInterrupt)
        {
            if (OptionCandidateCompilerKinds.TryGetValue(candidate.OptionId, out var allowedKinds) &&
                !allowedKinds.Contains(candidate.Kind, StringComparer.Ordinal) &&
                !(string.Equals(candidate.Kind, "clear_obstacle_tile", StringComparison.Ordinal) &&
                  allowedKinds.Contains("route_connector_tile", StringComparer.Ordinal)))
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            if (candidate.Kind == "interact_endpoint")
            {
                return InteractEndpointSteps(candidate);
            }

            if (candidate.Kind == "animal_purchase_select_service" ||
                candidate.Kind == "animal_purchase_navigate_location_page" ||
                candidate.Kind == "animal_purchase_select_location")
            {
                return AnimalPurchaseResponseSteps(candidate);
            }

            if (candidate.Kind == "purchase_animal")
            {
                return PurchaseAnimalSteps(candidate);
            }

            if (candidate.Kind == "toggle_animal_door")
            {
                return OpenAnimalDoorSteps(candidate);
            }

            if (candidate.Kind == "manage_animal")
            {
                return AnimalManagementSteps(candidate);
            }

            if (candidate.Kind == "manage_fish_pond")
            {
                return FishPondManagementSteps(candidate);
            }

            if (candidate.Kind == "renovate_home")
            {
                return HomeRenovationSteps(candidate);
            }

            if (candidate.Kind == "cook_recipe")
            {
                return CookingSteps(candidate);
            }

            if (candidate.Kind == "forge_item")
            {
                return ForgeSteps(candidate);
            }

            if (candidate.Kind == "tailor_item")
            {
                return TailoringSteps(candidate);
            }

            if (candidate.Kind == "buy_shop_item")
            {
                return BuyShopItemSteps(candidate);
            }

            if (candidate.Kind == "sell_shop_item")
            {
                return SellShopItemSteps(candidate);
            }

            if (candidate.Kind == "wait_for_shop_sale")
            {
                return WaitForShopSaleSteps(candidate);
            }

            if (candidate.Kind == "recovery_refresh_plan" ||
                candidate.Kind == NativeControlSettleRecovery.CandidateKind)
            {
                return RecoveryRefreshSteps(candidate);
            }

            if (candidate.Kind ==
                StageOneMandatoryMenuRecovery.ProfessionInputSettleKind)
            {
                return ProfessionInputSettleSteps(candidate);
            }

            if (candidate.Kind == Infrastructure.NativeNpcQuestionRecovery.CandidateKind)
            {
                return NpcQuestionResponseSteps(candidate);
            }

            if (candidate.Kind == "recovery_close_menu")
            {
                return RecoveryCloseMenuSteps(candidate);
            }

            if (candidate.Kind == "recovery_claim_fishing_item_grab_reward")
            {
                return RecoveryFishingItemGrabRewardSteps(candidate);
            }

            if (candidate.Kind == "recovery_escape_object_trap")
            {
                return ObjectTrapRecoverySteps(candidate);
            }

            if (candidate.Kind == "choose_profession")
            {
                return ProfessionChoiceSteps(candidate);
            }

            if (candidate.Kind == "mailbox_approach")
            {
                return MailboxApproachSteps(candidate);
            }

            if (candidate.Kind == "open_mailbox_letter")
            {
                return OpenMailboxLetterSteps(candidate);
            }

            if (candidate.Kind == "mail_input_wait")
            {
                return MailInputWaitSteps(candidate);
            }

            if (candidate.Kind == "process_open_letter")
            {
                return ProcessOpenLetterSteps(candidate);
            }

            if (candidate.Kind == "mine_elevator_approach")
            {
                return MineElevatorApproachSteps(candidate);
            }

            if (candidate.Kind == "open_mine_elevator")
            {
                return OpenMineElevatorSteps(candidate);
            }

            if (candidate.Kind == "select_mine_elevator_floor")
            {
                return SelectMineElevatorFloorSteps(candidate);
            }

            if (candidate.Kind == "recovery_return_home" ||
                candidate.Kind == "recovery_sleep_immediately" ||
                candidate.Kind == "recovery_sleep_before_collapse" ||
                candidate.Kind == "recovery_resume_sleep_prompt")
            {
                return RecoveryExecutionSteps(candidate);
            }

            if (candidate.Kind == "route_connector_tile")
            {
                return RouteConnectorSteps(candidate);
            }

            if (candidate.Kind == "water_crop_tile")
            {
                return WaterCropTileSteps(candidate);
            }

            if (candidate.Kind == "catch_fish")
            {
                return CatchFishSteps(candidate);
            }

            if (candidate.Kind == "harvest_crop_tile")
            {
                return HarvestCropTileSteps(candidate);
            }

            if (candidate.Kind == "till_soil_tile")
            {
                return TillSoilTileSteps(candidate);
            }

            if (candidate.Kind == "harvest_giant_crop_tile")
            {
                return HarvestGiantCropTileSteps(candidate);
            }

            if (candidate.Kind == "pickup_debris_item")
            {
                return PickupDebrisItemSteps(candidate);
            }

            if (candidate.Kind == "collect_spawned_object" &&
                OptionCandidateCompilerKinds["foraging.collect_spawned_objects"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return CollectSpawnedObjectSteps(candidate);
            }

            if (candidate.Kind == "harvest_ginger" &&
                OptionCandidateCompilerKinds["foraging.harvest_ginger"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return HarvestGingerSteps(candidate);
            }

            if (candidate.Kind == "accept_daily_quest")
            {
                return DailyQuestAcceptanceSteps(candidate);
            }

            if (candidate.Kind == "daily_quest_board_approach")
            {
                return DailyQuestBoardApproachSteps(candidate);
            }

            if (candidate.Kind == "special_order_board_approach")
            {
                return SpecialOrderBoardApproachSteps(candidate);
            }

            if (candidate.Kind == "special_order_board_open")
            {
                return SpecialOrderBoardOpenSteps(candidate);
            }

            if (candidate.Kind == "special_order_board_dialogue_advance")
            {
                return SpecialOrderBoardDialogueSteps(candidate);
            }

            if (candidate.Kind == "accept_special_order")
            {
                return SpecialOrderAcceptanceSteps(candidate);
            }

            if (candidate.Kind == "claim_quest_reward")
            {
                return QuestRewardClaimSteps(candidate);
            }

            if (candidate.Kind == "cancel_quest")
            {
                return QuestCancellationSteps(candidate);
            }

            if (candidate.Kind == "claim_adventure_guild_reward")
            {
                return AdventureGuildRewardSteps(candidate);
            }

            if (candidate.Kind == "claim_prize_ticket")
            {
                return PrizeTicketRewardSteps(candidate);
            }

            if (candidate.Kind == "claim_mastery")
            {
                return MasteryClaimSteps(candidate);
            }

            if (candidate.Kind == "perform_emote")
            {
                return PlayerEmoteSteps(candidate);
            }

            if (candidate.Kind == "watch_movie_invite_guest" ||
                candidate.Kind == "watch_movie_enter" ||
                candidate.Kind == "watch_movie_wait_guest" ||
                candidate.Kind == "watch_movie_concession" ||
                candidate.Kind == "watch_movie_screening")
            {
                return MovieTheaterSteps(candidate);
            }

            if (candidate.Kind == "advance_story_event_automatic" ||
                candidate.Kind == "advance_story_event_choice")
            {
                return StoryEventSteps(candidate, nativeStoryInterrupt);
            }

            if (candidate.Kind == "advance_story_event_minigame_passive" ||
                candidate.Kind == "advance_story_event_minigame_choice")
            {
                return StoryEventMinigameSteps(candidate);
            }

            if (candidate.Kind == "apply_fertilizer_tile")
            {
                return ApplyFertilizerTileSteps(candidate);
            }

            if (candidate.Kind == "harvest_bush" &&
                OptionCandidateCompilerKinds["foraging.harvest_bushes"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return HarvestBushSteps(candidate);
            }

            if (candidate.Kind == "harvest_fruit_tree" &&
                OptionCandidateCompilerKinds["foraging.harvest_fruit_tree"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return HarvestFruitTreeSteps(candidate);
            }

            if (candidate.Kind == "harvest_tree_product" &&
                OptionCandidateCompilerKinds["foraging.harvest_tree_product"].Contains(candidate.Kind, StringComparer.Ordinal))
            {
                return HarvestWildTreeProductSteps(candidate);
            }

            if (candidate.Kind == "rummage_garbage" &&
                OptionCandidateCompilerKinds["foraging.rummage_garbage"].Contains(candidate.Kind, StringComparer.Ordinal))
            {
                return RummageGarbageSteps(candidate);
            }

            if (candidate.Kind == "claim_mine_reward_chest" &&
                OptionCandidateCompilerKinds["mining.claim_reward_chests"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return ClaimMineRewardChestSteps(candidate);
            }

            if (candidate.Kind == "activate_calico_statue" &&
                OptionCandidateCompilerKinds["mining.activate_calico_statue"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return CalicoStatueSteps(candidate);
            }

            if (candidate.Kind == "manage_multiplayer_wallet" &&
                OptionCandidateCompilerKinds["multiplayer.manage_wallet"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return MultiplayerWalletSteps(candidate);
            }

            if (candidate.Kind == "send_multiplayer_chat" &&
                OptionCandidateCompilerKinds["multiplayer.send_chat"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return MultiplayerChatSteps(candidate);
            }

            if (candidate.Kind == "choose_bobber_style" &&
                OptionCandidateCompilerKinds["player.choose_bobber"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return BobberSelectionSteps(candidate);
            }

            if (candidate.Kind == "choose_jukebox_track" &&
                OptionCandidateCompilerKinds["player.choose_jukebox_track"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return JukeboxSelectionSteps(candidate);
            }

            if (candidate.Kind == "customize_player" &&
                OptionCandidateCompilerKinds["player.customize"].Contains(candidate.Kind, StringComparer.Ordinal))
            {
                return PlayerCustomizationSteps(candidate);
            }

            if (candidate.Kind == "crack_geode" &&
                OptionCandidateCompilerKinds["processing.crack_geode"].Contains(candidate.Kind, StringComparer.Ordinal))
            {
                return GeodeProcessingSteps(candidate);
            }

            if (candidate.Kind == "claim_pot_of_gold" &&
                OptionCandidateCompilerKinds["rewards.claim_pot_of_gold"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return ClaimPotOfGoldSteps(candidate);
            }

            if (candidate.Kind == "claim_starter_gift" &&
                OptionCandidateCompilerKinds["rewards.claim_starter_gift"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return ClaimStarterGiftSteps(candidate);
            }

            if (candidate.Kind == "choose_dwarf_statue_power" &&
                OptionCandidateCompilerKinds["mining.choose_dwarf_statue_power"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return DwarfKingStatuePowerSteps(candidate);
            }

            if (candidate.Kind == "claim_statue_blessing" &&
                OptionCandidateCompilerKinds["rewards.claim_statue_blessing"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return StatueBlessingSteps(candidate);
            }

            if (candidate.Kind == "rotate_house_plant" &&
                OptionCandidateCompilerKinds["world.rotate_house_plant"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return HousePlantRotationSteps(candidate);
            }

            if (candidate.Kind == "play_singing_stone" &&
                OptionCandidateCompilerKinds["world.play_singing_stone"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return SingingStoneSteps(candidate);
            }

            if (candidate.Kind == "tune_flute_block" &&
                OptionCandidateCompilerKinds["world.tune_flute_block"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return FluteBlockSteps(candidate);
            }

            if (candidate.Kind == "tune_drum_block" &&
                OptionCandidateCompilerKinds["world.tune_drum_block"].Contains(candidate.Kind, StringComparer.Ordinal))
            {
                return DrumBlockSteps(candidate);
            }

            if (candidate.Kind == "read_farm_computer_report" &&
                OptionCandidateCompilerKinds["farming.read_farm_computer_report"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return FarmComputerReportSteps(candidate);
            }

            if (candidate.Kind == "collect_slime_ball" &&
                OptionCandidateCompilerKinds["farming.collect_slime_ball"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return SlimeBallCollectionSteps(candidate);
            }

            if (candidate.Kind == "withdraw_feed_hopper_hay" &&
                OptionCandidateCompilerKinds["animals.withdraw_feed_hopper_hay"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return FeedHopperWithdrawalSteps(candidate);
            }

            if (candidate.Kind == "collect_auto_grabber_contents" &&
                OptionCandidateCompilerKinds["animals.collect_auto_grabber_contents"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return AutoGrabberCollectionSteps(candidate);
            }

            if (candidate.Kind == "use_mini_obelisk" &&
                OptionCandidateCompilerKinds["movement.use_mini_obelisk"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return MiniObeliskSteps(candidate);
            }

            if (candidate.Kind == "collect_crab_pot" &&
                OptionCandidateCompilerKinds["fishing.collect_crab_pots"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return CollectCrabPotSteps(candidate);
            }

            if (candidate.Kind == "load_crab_pot_bait" &&
                OptionCandidateCompilerKinds["fishing.collect_crab_pots"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return LoadCrabPotBaitSteps(candidate);
            }

            if (candidate.Kind == "place_crab_pot" &&
                OptionCandidateCompilerKinds["fishing.collect_crab_pots"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return PlaceCrabPotSteps(candidate);
            }

            if ((candidate.Kind == "collect_fish_pond_output" || candidate.Kind == "complete_fish_pond_request") &&
                OptionCandidateCompilerKinds["fishing.service_fish_ponds"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return FishPondSteps(candidate);
            }

            if (candidate.Kind == "collect_animal_product")
            {
                return CollectAnimalProductSteps(candidate);
            }
            if (candidate.Kind == "pet_daily_interaction" || candidate.Kind == "fill_pet_bowl")
            {
                return PetCareSteps(candidate);
            }
            if (candidate.Kind == "donate_museum_item")
            {
                return MuseumDonationSteps(candidate);
            }
            if (candidate.Kind == "donate_field_office_piece")
            {
                return FieldOfficeDonationSteps(candidate);
            }
            if (candidate.Kind == "answer_field_office_survey")
            {
                return FieldOfficeSurveySteps(candidate);
            }

            if (candidate.Kind == "advance_gourmand_request")
            {
                return GourmandRequestSteps(candidate);
            }

            if (candidate.Kind == "play_calico_jack")
            {
                return CalicoJackSteps(candidate);
            }
            if (candidate.Kind == "play_slots")
            {
                return SlotsSteps(candidate);
            }
            if (candidate.Kind == "play_crane_game")
            {
                return CraneGameSteps(candidate);
            }
            if (candidate.Kind == "play_darts")
            {
                return DartsGameSteps(candidate);
            }
            if (candidate.Kind == "play_prairie_king")
            {
                return PrairieKingSteps(candidate);
            }
            if (candidate.Kind == "manage_grange_display")
            {
                return GrangeDisplaySteps(candidate);
            }
            if (candidate.Kind == "play_fair_fishing_game")
            {
                return FairFishingGameSteps(candidate);
            }
            if (candidate.Kind == "play_fair_slingshot_game")
            {
                return FairSlingshotGameSteps(candidate);
            }
            if (candidate.Kind == "play_fair_strength_game")
            {
                return FairStrengthGameSteps(candidate);
            }
            if (candidate.Kind == "spin_fair_wheel")
            {
                return FairWheelSpinSteps(candidate);
            }
            if (candidate.Kind == "donate_community_center_item")
            {
                return CommunityCenterDonationSteps(candidate);
            }
            if (candidate.Kind == "claim_community_center_bundle_reward")
            {
                return CommunityCenterRewardSteps(candidate);
            }
            if (candidate.Kind == "pay_community_center_vault_bundle")
            {
                return CommunityCenterMoneyPaymentSteps(candidate);
            }
            if (candidate.Kind == "read_first_junimo_note")
            {
                return CommunityCenterFirstNoteSteps(candidate);
            }
            if ((candidate.Kind == "purchase_joja_membership" || candidate.Kind == "purchase_joja_project") &&
                OptionCandidateCompilerKinds["joja.advance_development"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return JojaDevelopmentSteps(candidate);
            }
            if (candidate.Kind == "purchase_farmhouse_upgrade" || candidate.Kind == "purchase_farmhouse_expansion")
            {
                return FarmhouseUpgradeSteps(candidate);
            }
            if (candidate.Kind == "pan_ore_spot" &&
                OptionCandidateCompilerKinds["foraging.pan_ore_spot"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return PanOreSpotSteps(candidate);
            }

            if (candidate.Kind == "collect_machine_output_tile" &&
                (OptionCandidateCompilerKinds["farm.collect_machine_outputs"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal) ||
                 OptionCandidateCompilerKinds["farm.fulfill_machine_task_demand"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal)))
            {
                return CollectMachineOutputSteps(candidate);
            }

            if (candidate.Kind == "load_machine_input_tile" &&
                (OptionCandidateCompilerKinds["farm.load_supported_machine_input"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal) ||
                 OptionCandidateCompilerKinds["farm.fulfill_machine_task_demand"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal)))
            {
                return LoadMachineInputSteps(candidate);
            }

            if (candidate.Kind == "name_hatched_animal")
            {
                return NameHatchedAnimalSteps(candidate);
            }

            if (candidate.Kind == "craft_machine_item")
            {
                return CraftMachineItemSteps(candidate);
            }

            if (candidate.Kind == "craft_storage_item")
            {
                return CraftStorageItemSteps(candidate);
            }

            if (candidate.Kind == "craft_quest_item")
            {
                return CraftQuestItemSteps(candidate);
            }

            if (candidate.Kind == "craft_crab_pot")
            {
                return CraftCrabPotSteps(candidate);
            }

            if (candidate.Kind == "craft_rain_totem")
            {
                return CraftRainTotemSteps(candidate);
            }

            if (candidate.Kind == "submit_tool_upgrade")
            {
                return ToolUpgradeSteps(candidate);
            }

            if (candidate.Kind == "claim_tool_upgrade")
            {
                return ToolUpgradeSteps(candidate);
            }

            if (candidate.Kind == "use_rain_totem")
            {
                return UseRainTotemSteps(candidate);
            }

            if (candidate.Kind == "construct_quest_building")
            {
                return ConstructQuestBuildingSteps(candidate);
            }

            if (candidate.Kind == "construct_building" ||
                candidate.Kind == "upgrade_building")
            {
                return ConstructBuildingSteps(candidate);
            }

            if (candidate.Kind == "change_building_skin")
            {
                return ChangeBuildingSkinSteps(candidate);
            }

            if (candidate.Kind == "paint_building_region")
            {
                return PaintBuildingRegionSteps(candidate);
            }

            if (candidate.Kind == "place_machine_item")
            {
                return PlaceMachineItemSteps(candidate);
            }

            if (candidate.Kind == "relocate_machine_item")
            {
                return RelocateMachineItemSteps(candidate);
            }

            if (candidate.Kind == "place_storage_item")
            {
                return PlaceStorageItemSteps(candidate);
            }

            if (candidate.Kind == "read_inventory_book" &&
                OptionCandidateCompilerKinds["skills.read_books"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return ReadInventoryBookSteps(candidate);
            }

            if (candidate.Kind == "clear_obstacle_tile")
            {
                return ClearObstacleTileSteps(candidate);
            }

            if (candidate.Kind == "clear_farm_resource_clump")
            {
                return ClearFarmResourceClumpSteps(candidate);
            }

            if (candidate.Kind == "clear_green_rain_resource_clump" &&
                OptionCandidateCompilerKinds["foraging.clear_green_rain_bushes"].Contains(
                    candidate.Kind,
                    StringComparer.Ordinal))
            {
                return ClearGreenRainResourceClumpSteps(candidate);
            }

            if (candidate.Kind == "clear_current_location_resource_clump")
            {
                return ClearCurrentLocationResourceClumpSteps(candidate);
            }

            if (candidate.Kind == "plant_seed_tile")
            {
                return PlantSeedTileSteps(candidate);
            }

            if (candidate.Kind == "social_talk_current" ||
                candidate.Kind == "social_gift_current" ||
                candidate.Kind == "partnership_bouquet_current" ||
                candidate.Kind == "partnership_propose_marriage_current" ||
                candidate.Kind == "partnership_propose_roommate_current" ||
                candidate.Kind == "quest_npc_interaction")
            {
                return SocialInteractionSteps(candidate);
            }

            if (candidate.Kind == "social_continuation_retry_wait")
            {
                return SocialContinuationRetryWaitSteps(candidate);
            }

            if (candidate.Kind == "quest_drop_box_donation")
            {
                return QuestDropBoxDonationSteps(candidate);
            }

            if (candidate.Kind == "play_junimo_kart")
            {
                return JunimoKartSteps(candidate);
            }

            if (candidate.Kind == "ship_inventory_item_to_bin")
            {
                return ShipInventoryItemToBinSteps(candidate);
            }

            if (candidate.Kind == "transfer_inventory_item")
            {
                return TransferInventoryItemSteps(candidate);
            }

            if (candidate.Kind == "mining_reach_depth_plan_envelope" ||
                candidate.Kind == "mining_buried_item_plan_envelope" ||
                candidate.Kind == "mining_combat_training_plan_envelope" ||
                candidate.Kind == "mining_slay_monsters_plan_envelope" ||
                candidate.Kind == "mining_collect_quest_resource_plan_envelope" ||
                candidate.Kind == "mining_acquire_golden_scythe_plan_envelope" ||
                candidate.Kind == "mining_obtain_skull_key_plan_envelope" ||
                candidate.Kind == "volcano_reach_caldera_plan_envelope")
            {
                return RollingDungeonPrimitiveSteps(candidate);
            }

            return Array.Empty<SmallModelPlanStep>();
        }

        private static IEnumerable<SmallModelPlanStep> SocialContinuationRetryWaitSteps(PolicyEventCandidatePrediction candidate)
        {
            var waitTicks = CandidateInt(candidate, "retry_wait_ticks") ?? 600;
            return new[]
            {
                new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "social_continuation_retry_wait", 0),
                    Kind = "wait_ticks",
                    WaitTicks = Math.Clamp(waitTicks, 1, MaxWaitTicksPerStep),
                    EstimatedMinutes = TicksToMinutes(waitTicks),
                    Preconditions = new[] { "same_social_objective_active=true", "current_social_interaction_not_executable=true" },
                    ExpectedEffects = new[] { "time_advances", "fresh_snapshot_replan_required=true" },
                    SafetyConstraints = new[] { "do_not_wait_with_danger_or_active_menu", "do_not_compile_social_interaction_until_reachable" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = ContinuationParameters(candidate)
                }
            };
        }

    }
}
