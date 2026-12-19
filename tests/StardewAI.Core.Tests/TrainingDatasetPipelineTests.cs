using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests
{
    public sealed class TrainingDatasetPipelineTests
    {
        [Fact]
        public void WriterAndBaselineTrainerSeparateCalibrationAndAdmissionExclusions()
        {
            var datasetPath = Path.Combine(Path.GetTempPath(), "stardewai-tests", Guid.NewGuid().ToString("N"), "rows.jsonl");
            var writer = new JsonlTrainingDatasetWriter();

            var first = writer.Append(datasetPath, Row("row.one", "episode.one", "farm.maintain_crops", 0.09, false, true));
            var second = writer.Append(datasetPath, Row("row.two", "episode.two", "farm.maintain_crops", 0.05, true, true));
            writer.Append(datasetPath, Row("row.three", "episode.three", "economy.buy_supplies", 0.20, false, false));
            writer.Append(datasetPath, Row("row.four", "episode.four", "social.gift_npc", 0.30, false, false));

            Assert.Equal(1, first.RowCount);
            Assert.Equal(2, second.RowCount);
            Assert.True(File.Exists(datasetPath));

            var report = new BaselineFeatureRowTrainer().Train(datasetPath);

            Assert.Equal("baseline_training_report.v1", report.SchemaVersion);
            Assert.Equal(4, report.RowCount);
            Assert.Equal(2, report.IncludedRowCount);
            Assert.Equal(2, report.ExcludedCalibrationRowCount);
            Assert.Equal(0, report.ExcludedAdmissionRowCount);
            Assert.Empty(report.ExcludedOptionIds);
            Assert.Equal(
                new[]
                {
                    "animals.collect_auto_grabber_contents",
                    "animals.manage_animal",
                    "animals.purchase",
                    "animals.withdraw_feed_hopper_hay",
                    "buildings.construct",
                    "crafting.cook_recipe",
                    "crafting.forge_item",
                    "economy.buy_supplies",
                    "economy.sell_items",
                    "economy.ship_items",
                    "exploration.visit_location",
                    "farm.care_for_pets",
                    "farm.collect_animal_products",
                    "farm.collect_machine_outputs",
                    "farm.establish_supported_machine_capacity",
                    "farm.fulfill_machine_task_demand",
                    "farm.load_supported_machine_input",
                    "farming.collect_slime_ball",
                    "festival.manage_grange_display",
                    "festival.play_fishing_game",
                    "festival.play_slingshot_game",
                    "festival.play_strength_game",
                    "festival.spin_wheel",
                    "fishing.catch_fish", "fishing.collect_crab_pots", "fishing.service_fish_ponds", "foraging.chop_wild_tree", "foraging.clear_green_rain_bushes", "foraging.collect_spawned_objects", "foraging.excavate_artifact_spots", "foraging.harvest_bushes", "foraging.harvest_fruit_tree", "foraging.harvest_ginger", "foraging.harvest_spring_onions", "foraging.harvest_tree_moss", "foraging.harvest_tree_product", "foraging.pan_ore_spot", "foraging.rummage_garbage",
                    "inventory.transfer_item",
                    "island.field_office_survey",
                    "mail.process_letter",
                    "minigame.play_calico_jack",
                    "minigame.play_darts",
                    "minigame.play_prairie_king",
                    "minigame.play_slots",
                    "mining.activate_calico_statue", "mining.choose_dwarf_statue_power", "mining.claim_reward_chests", "mining.obtain_skull_key", "mining.reach_depth", "mining.use_elevator",
                    "processing.crack_geode",
                    "rewards.claim_adventure_guild_reward", "rewards.claim_pot_of_gold", "rewards.claim_prize_ticket", "rewards.claim_starter_gift", "rewards.claim_statue_blessing",
                    "skills.choose_profession", "skills.claim_mastery", "skills.read_books", "social.gift_npc", "social.talk_npc", "social.watch_movie", "story.advance_event", "story.advance_event_minigame", "tailoring.sew_item", "volcano.reach_caldera"
                },
                report.TrainingAllowlist);
            Assert.Contains(PolicyTrainingAdmissionFilter.CalibrationExcludedReason, report.ExcludedReasons);
            Assert.DoesNotContain(PolicyTrainingAdmissionFilter.OptionNotAdmittedReason, report.ExcludedReasons);
            Assert.Collection(
                report.OptionScores,
                score =>
                {
                    Assert.Equal("economy.buy_supplies", score.OptionId);
                    Assert.Equal(1, score.ExampleCount);
                    Assert.Equal(0.20, score.AverageTotalReward);
                },
                score =>
                {
                    Assert.Equal("social.gift_npc", score.OptionId);
                    Assert.Equal(1, score.ExampleCount);
                    Assert.Equal(0.30, score.AverageTotalReward);
                });
        }

        private static TrainingFeatureRowEnvelope Row(
            string rowId,
            string episodeId,
            string optionId,
            double reward,
            bool blocked,
            bool excludeFromPolicy)
        {
            return new TrainingFeatureRowEnvelope
            {
                RowId = rowId,
                EpisodeId = episodeId,
                SourceStateHash = "hash.before",
                QueueId = "queue.test",
                ActionFeatures = new ActionFeatureVector
                {
                    OptionIds = new[] { optionId },
                    TrainingRole = excludeFromPolicy ? "executor_calibration" : "strategy_value",
                    LearningScope = excludeFromPolicy ? "calibration_only" : "policy_ranker",
                    ExcludeFromPolicyTraining = excludeFromPolicy
                },
                Labels = new TrainingLabelVector
                {
                    GoalProgressDelta = reward,
                    TotalReward = reward,
                    HardBlocked = blocked
                }
            };
        }
    }
}
