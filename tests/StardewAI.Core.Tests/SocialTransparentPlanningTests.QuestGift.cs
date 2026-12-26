using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    private static (SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) ReservedGiftFrame(
        int stack, bool remote, bool sale)
    {
        var (snapshot, ledger) = BundleGiftFrame(stack, remote, completed: true, reserved: true);
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["inventory"]!["value"]![0]!["context_tags"] = new JsonArray("category_gem", "item_amethyst");
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["quests"] = QuestFields("Loved");
        ledger.SourceStateHash = snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        if (!sale)
        {
            var claim = Assert.Single(ledger.MaterialReservations);
            claim.ReservationId = "other-goal";
            claim.GoalId = "craft";
            claim.Purpose = "keep-for-other-root";
        }
        return (snapshot, ledger);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OrderGiftChecksTheSameFreeUnitAtSelectionAndRefresh(bool remote, bool sale)
    {
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        foreach (var stack in new[] { 2, 1 })
        {
            var (s, ledger) = ReservedGiftFrame(stack, remote, sale);
            var normal = evaluator.Evaluate(s, ["social.gift_npc", "quest.advance"], commitmentLedger: ledger);
            var global = evaluator.EvaluateForAutonomousRuntimePlanning(s, [], ledger, protectProductionStock: true);
            var fresh = evaluator.RefreshTeacherGift(s, new() { OptionId = "quest.advance" },
                new StrategyCommitmentRead(s, _ => ledger));
            Assert.Equal(stack == 2, Assert.Single(normal.Options[0].SocialCandidates).Available);
            Assert.Contains(global.Options.Single(o => o.OptionId == "social.talk_npc").SocialCandidates, c => c.Available);
            foreach (var envelope in new[] { normal, global, fresh })
            {
                var gift = Assert.Single(envelope.Options.Single(o => o.OptionId == "quest.advance").EventCandidates);
                Assert.Equal(stack == 2, gift.Available);
                Assert.DoesNotContain(gift.Parameters, p => p.Name == TeacherBundleTrade.Marker);
            }
        }
    }

    [Theory]
    [InlineData("social.gift_npc")]
    [InlineData("quest.advance")]
    public void GiftRouteRechecksTheBoundSlotAfterTravelAndBeforeHandingOver(string optionId)
    {
        var (start, ledger) = ReservedGiftFrame(2, remote: true, sale: false);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var compiler = new ActionQueueCompiler();
        var service = new ActionQueueDispatchReadinessService();
        var route = evaluator.Evaluate(start, [optionId], commitmentLedger: ledger);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), route), start.StateHash);
        var queue = compiler.Compile(plan, start, ledger);
        var hop = Assert.Single(queue.Items);
        Assert.Equal("executor.traverse_connector", hop.OptionId);
        Assert.True(service.Evaluate(queue, hop, ledger, start.StateHash, start).Ready);
        Assert.Equal(1, Assert.Single(ledger.MaterialReservations).Quantity);

        SnapshotEnvelope Arrival(int stack)
        {
            var (s, _) = ReservedGiftFrame(stack, remote: true, sale: false);
            var player = JsonSerializer.SerializeToNode(s.State["player"])!;
            player["location_id"]!["value"] = "SeedShop";
            s.State["player"] = JsonSerializer.SerializeToElement(player);
            var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
            farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["location_id"] = "SeedShop";
            s.State["farm"] = JsonSerializer.SerializeToElement(farm);
            s.State["locations"] = CompleteSocialSnapshot().State["locations"];
            s.StateHash = SnapshotHash.ComputeStateHash(s.State);
            return s;
        }

        var spare = Arrival(2);
        var held = Arrival(1);
        var target = new OptionAvailabilityCandidate
        {
            OptionId = optionId, Parameters = hop.NormalizedCommand.Parameters.Where(p =>
                p.Name.StartsWith("continuation.", StringComparison.Ordinal)).ToArray()
        };
        var available = evaluator.RefreshTeacherGift(spare, target, new StrategyCommitmentRead(spare, _ => ledger));
        var local = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), spare.StateHash);
        var atNpc = compiler.Compile(local, spare, ledger);
        var gift = Assert.Single(atNpc.Items, i => i.OptionId is "executor.social_interact" or "executor.quest_npc_interact");
        Assert.True(service.Evaluate(atNpc, gift, ledger, spare.StateHash, spare).Ready);
        Assert.False(service.Evaluate(atNpc, gift, ledger, held.StateHash, held).Ready);
        var blocked = evaluator.RefreshTeacherGift(held, target, new StrategyCommitmentRead(held, _ => ledger));
        var candidates = blocked.Options[0].EventCandidates.Concat(blocked.Options[0].SocialCandidates);
        Assert.Contains(candidates, c => !c.Available && c.BlockReasons.Contains("inventory_item_reserved_for_other_goal"));
        Assert.All(candidates.Where(c => c.Available), c => Assert.Equal("social_continuation_retry_wait", c.Kind));
        var after = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), blocked), held.StateHash);
        Assert.DoesNotContain(compiler.Compile(after, held, ledger).Items, i =>
            i.OptionId is "executor.social_interact" or "executor.quest_npc_interact");
        ledger.MaterialReservations[0].Quantity = 2;
        Assert.False(service.Evaluate(queue, hop, ledger, start.StateHash, start).Ready);
        Assert.Equal("blocked", compiler.Compile(plan, start, ledger).Status);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OrderGiftRechecksAnOldPlanAndCommandWithoutChargingTheWholeObjective(bool remote, bool sale)
    {
        var (s, ledger) = ReservedGiftFrame(2, remote, sale);
        var option = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["quest.advance"]);
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), option);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash);
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, s);
        var id = remote ? "executor.traverse_connector" : "executor.quest_npc_interact";
        var item = Assert.Single(queue.Items, i => i.OptionId == id);
        Assert.Equal("pending", item.Status);
        Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "quest_interaction_kind" && p.Value == "gift");
        Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "quest_expected_target_count" && p.Value == "2");
        var service = new ActionQueueDispatchReadinessService();
        bool Ready() => service.Evaluate(queue, item, ledger, s.StateHash, s).Ready;
        string Recompiled() => Assert.Single(compiler.Compile(plan, s, ledger).Items, i => i.OptionId == id).Status;
        Assert.True(Ready());
        Assert.Equal("pending", Recompiled());
        var claim = Assert.Single(ledger.MaterialReservations);
        claim.Quantity = 2;
        Assert.False(Ready());
        Assert.Equal("blocked", Recompiled());
        claim.Status = StrategyCommitmentStatuses.Cancelled;
        Assert.True(Ready());
        Assert.Equal("pending", Recompiled());
    }

    [Fact]
    public void SpecialOrderGiftObjectiveReusesExactNativeSocialGiftChain()
    {
        var inventory = """
        [{"slot_index":0,"item_id":"66","qualified_item_id":"(O)66","display_name":"Amethyst","stack":1,"quality":0,
          "maximum_stack_size":999,"is_object":true,"object_quest_item":false,"object_big_craftable":false,
          "is_furniture":false,"is_wallpaper":false,"protected_from_auto_sell":false,"can_be_given_as_gift":true,
          "base_tag_not_giftable":false,"context_tags":["category_gem","item_amethyst"],"is_empty":false}]
        """;
        var snapshot = CompleteSocialSnapshot(inventoryValue: inventory);
        AddQuestFields(snapshot, "Loved");

        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "quest.advance" }, includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("quest_npc_interaction", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "quest_interaction_kind" && parameter.Value == "gift");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "quest_gift_minimum_like_level" && parameter.Value == "Loved");

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);

        var terminal = Assert.Single(queue.Items.Where(item =>
            item.OptionId == "executor.quest_npc_interact"));
        Assert.Empty(terminal.BlockingReasons);
        Assert.Contains(terminal.NormalizedCommand.Parameters, parameter =>
            parameter.Name == "quest_interaction_kind" && parameter.Value == "gift");
    }

    [Fact]
    public void SpecialOrderGiftObjectiveFailsClosedBelowNativeMinimumLikeLevel()
    {
        var inventory = """
        [{"slot_index":0,"item_id":"66","qualified_item_id":"(O)66","display_name":"Amethyst","stack":1,"quality":0,
          "maximum_stack_size":999,"is_object":true,"object_quest_item":false,"object_big_craftable":false,
          "is_furniture":false,"is_wallpaper":false,"protected_from_auto_sell":false,"can_be_given_as_gift":true,
          "base_tag_not_giftable":false,"context_tags":["category_gem"],"is_empty":false}]
        """;
        var taste = """
        {"value":[{"npc_name":"Abigail","slot_index":0,"qualified_item_id":"(O)66","quality":0,"taste":"like",
          "expected_friendship_delta":"45","expected_friendship_delta_complete":true,"complete":true}],
         "status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
        """;
        var snapshot = CompleteSocialSnapshot(
            inventoryValue: inventory,
            giftTasteField: taste);
        AddQuestFields(snapshot, "Loved");

        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "quest.advance" }, includeExecutorCalibrationOptions: true)
            .Options).EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains("special_order_matching_gift_not_available", candidate.BlockReasons);
    }

    private static void AddQuestFields(
        StardewAI.Contracts.State.SnapshotEnvelope snapshot,
        string minimumLikeLevel)
    {
        snapshot.State["quests"] = QuestFields(minimumLikeLevel);
        snapshot.State["world_progress"] = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "community_center":{"value":{},"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
              "achievements":{"value":[],"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            }
            """);
    }

    private static JsonElement QuestFields(string minimumLikeLevel)
    {
        return JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "active_quests":{"value":[],"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
              "special_orders":{"value":[{
                "quest_key":"GemGifts","quest_name":"Gem Gifts","quest_state":"InProgress","special_rule":"","is_island_order":0,
                "objectives":[{
                  "description":"Give loved gems","current_count":0,"max_count":2,"runtime_type":"GiftObjective",
                  "fail_on_completion":false,"complete":false,
                  "per_type_fields":{
                    "available":true,
                    "acceptable_context_tag_sets":["category_gem"],
                    "minimum_like_level":"MINIMUM_LIKE_LEVEL"
                  }
                }],
                "rewards":[{"runtime_type":"MoneyReward","available":true,"amount":500}]
              }],"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
              "completed_special_orders":{"value":[],"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
              "accepted_special_order_types":{"value":[],"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
              "mail_received":{"value":[],"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            }
            """.Replace("MINIMUM_LIKE_LEVEL", minimumLikeLevel, StringComparison.Ordinal));
    }
}
