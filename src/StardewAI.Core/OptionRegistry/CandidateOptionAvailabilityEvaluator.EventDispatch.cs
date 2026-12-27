using System;
using System.Collections.Generic;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private IReadOnlyDictionary<string, Func<SnapshotEnvelope, SmallModelActionParameter[], EventCandidate[]>> CreateEventCandidateProviders()
        {
            return new Dictionary<string, Func<SnapshotEnvelope, SmallModelActionParameter[], EventCandidate[]>>(StringComparer.Ordinal)
            {
                ["farm.collect_animal_products"] = (snapshot, _) => AnimalProductCandidates(snapshot),
                ["animals.purchase"] = AnimalPurchaseStageCandidates,
                ["animals.manage_animal"] = AnimalManagementCandidates,
                ["crafting.cook_recipe"] = CookingCandidates,
                ["farm.care_for_pets"] = (snapshot, _) => PetCareCandidates(snapshot),
                ["island.field_office_survey"] = (snapshot, _) => FieldOfficeSurveyCandidates(snapshot),
                ["island.complete_gourmand_request"] = (snapshot, _) => IslandGourmandCandidates(snapshot),
                ["minigame.play_calico_jack"] = (snapshot, _) => CalicoJackCandidates(snapshot),
                ["minigame.play_slots"] = (snapshot, _) => SlotsCandidates(snapshot),
                ["minigame.play_crane_game"] = (snapshot, _) => CraneGameCandidates(snapshot),
                ["minigame.play_darts"] = (snapshot, _) => DartsGameCandidates(snapshot),
                ["minigame.play_prairie_king"] = (snapshot, _) => PrairieKingCandidates(snapshot),
                ["festival.manage_grange_display"] = (snapshot, _) => GrangeDisplayCandidates(snapshot),
                ["festival.play_fishing_game"] = (snapshot, _) => FairFishingGameCandidates(snapshot),
                ["festival.play_slingshot_game"] = (snapshot, _) => FairSlingshotGameCandidates(snapshot),
                ["festival.play_strength_game"] = (snapshot, _) => FairStrengthGameCandidates(snapshot),
                ["festival.spin_wheel"] = (snapshot, _) => FairWheelSpinCandidates(snapshot),
                ["joja.advance_development"] = (snapshot, _) => JojaDevelopmentCandidates(snapshot),
                ["quest.accept_daily"] = (snapshot, _) => DailyQuestAcceptanceCandidates(snapshot),
                ["quest.accept_special_order"] = (snapshot, _) => SpecialOrderBoardQuery.Read(snapshot,
                    (origin, destination) => FindResolvedRoutePlan(snapshot, origin, destination, RouteConnectorCandidates(snapshot))?.FirstActionCandidate),
                ["quest.claim_reward"] = (snapshot, _) => QuestRewardClaimCandidates(snapshot),
                ["quest.cancel"] = QuestCancellationCandidates,
                ["rewards.claim_adventure_guild_reward"] = (snapshot, _) => AdventureGuildRewardCandidates(snapshot),
                ["rewards.claim_prize_ticket"] = PrizeTicketRewardCandidates,
                ["housing.renovate"] = HomeRenovationCandidates,
                ["skills.choose_profession"] = (snapshot, _) => ProfessionChoiceCandidates(snapshot),
                ["skills.claim_mastery"] = MasteryClaimCandidates,
                ["social.emote"] = PlayerEmoteCandidates,
                ["social.watch_movie"] = MovieTheaterCandidates,
                ["story.advance_event"] = StoryEventCandidates,
                ["story.advance_event_minigame"] = StoryEventMinigameCandidates,
                ["mail.process_letter"] = (snapshot, _) => MailProcessingCandidates(snapshot),
                ["executor.clear_obstacle"] = (snapshot, _) => ClearObstacleCandidates(snapshot),
                ["executor.break_farm_resource_clump"] = (snapshot, _) => ClearFarmResourceClumpCandidates(snapshot),
                ["executor.till_soil"] = (snapshot, _) => TillSoilCandidates(snapshot),
                ["exploration.visit_location"] = (snapshot, _) => RouteConnectorCandidates(snapshot),
                ["executor.interact"] = (snapshot, _) => InteractEndpointCandidates(snapshot),
                ["recovery.stabilize_day"] = RecoveryCandidates,
                ["recovery.escape_object_trap"] = (snapshot, _) => ObjectTrapRecoveryCandidates(snapshot),
                ["fishing.catch_fish"] = FishingCandidates,
                ["fishing.manage_fish_pond"] = FishPondManagementCandidates,
                ["foraging.collect_spawned_objects"] = (snapshot, _) => SpawnedObjectForagingCandidates(snapshot),
                ["foraging.excavate_artifact_spots"] = (snapshot, _) => ArtifactSpotExcavationCandidates(snapshot),
                ["foraging.harvest_spring_onions"] = (snapshot, _) => SpringOnionHarvestCandidates(snapshot),
                ["foraging.harvest_ginger"] = (snapshot, _) => GingerHarvestCandidates(snapshot),
                ["foraging.harvest_bushes"] = (snapshot, _) => BushHarvestCandidates(snapshot),
                ["foraging.harvest_fruit_tree"] = (snapshot, _) => FruitTreeHarvestCandidates(snapshot),
                ["foraging.harvest_tree_product"] = (snapshot, _) => WildTreeProductHarvestCandidates(snapshot),
                ["foraging.harvest_tree_moss"] = (snapshot, _) => TreeMossHarvestCandidates(snapshot),
                ["foraging.chop_wild_tree"] = (snapshot, _) => WildTreeChopAcquisitionCandidates(snapshot),
                ["foraging.rummage_garbage"] = (snapshot, _) => GarbageCanRummageCandidates(snapshot),
                ["foraging.clear_green_rain_bushes"] = (snapshot, _) => GreenRainResourceClumpCandidates(snapshot),
                ["foraging.pan_ore_spot"] = (snapshot, _) => PanningCandidates(snapshot),
                ["mining.use_elevator"] = MiningElevatorCandidates,
                ["mining.claim_reward_chests"] = (snapshot, _) => MineRewardChestCandidates(snapshot),
                ["mining.activate_calico_statue"] = (snapshot, _) => CalicoStatueCandidates(snapshot),
                ["multiplayer.manage_wallet"] = MultiplayerWalletCandidates,
                ["multiplayer.send_chat"] = MultiplayerChatCandidates,
                ["player.choose_bobber"] = BobberSelectionCandidates,
                ["player.choose_jukebox_track"] = JukeboxSelectionCandidates,
                ["player.customize"] = PlayerCustomizationCandidates,
                ["processing.crack_geode"] = GeodeProcessingCandidates,
                ["rewards.claim_pot_of_gold"] = (snapshot, _) => PotOfGoldCandidates(snapshot),
                ["rewards.claim_starter_gift"] = (snapshot, _) => StarterGiftCandidates(snapshot),
                ["mining.choose_dwarf_statue_power"] = (snapshot, _) => DwarfKingStatuePowerCandidates(snapshot),
                ["rewards.claim_statue_blessing"] = (snapshot, _) => StatueBlessingCandidates(snapshot),
                ["world.rotate_house_plant"] = (snapshot, _) => HousePlantRotationCandidates(snapshot),
                ["world.play_singing_stone"] = (snapshot, _) => SingingStoneCandidates(snapshot),
                ["world.tune_flute_block"] = (snapshot, _) => FluteBlockCandidates(snapshot),
                ["world.tune_drum_block"] = (snapshot, _) => DrumBlockCandidates(snapshot),
                ["farming.read_farm_computer_report"] = (snapshot, _) => FarmComputerReportCandidates(snapshot),
                ["farming.collect_slime_ball"] = (snapshot, _) => SlimeBallCollectionCandidates(snapshot),
                ["animals.withdraw_feed_hopper_hay"] = (snapshot, _) => FeedHopperWithdrawalCandidates(snapshot),
                ["animals.collect_auto_grabber_contents"] = (snapshot, _) => AutoGrabberCollectionCandidates(snapshot),
                ["movement.use_mini_obelisk"] = (snapshot, _) => MiniObeliskCandidates(snapshot),
                ["volcano.reach_caldera"] = VolcanoReachCalderaCandidateBuilder.Build,
                ["economy.buy_supplies"] = BuySupplyStageCandidates,
                ["economy.sell_items"] = (snapshot, parameters) => SellItemStageCandidates(snapshot, parameters),
                ["economy.ship_items"] = (snapshot, parameters) => ShipItemStageCandidates(snapshot, parameters),
                ["inventory.transfer_item"] = MaterialTransferCandidates
            };
        }
    }
}
