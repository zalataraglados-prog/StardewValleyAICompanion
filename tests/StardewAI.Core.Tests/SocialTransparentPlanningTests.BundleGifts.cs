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
    private static (SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) BundleGiftFrame(
        int stack, bool remote = false, int minimum = 0, bool completed = false, bool reserved = false)
    {
        var (snapshot, ledger) = SaleStockConsumptionSource(stack, 1);
        if (!reserved) ledger.MaterialReservations = [];
        snapshot.State["world_progress"] = JsonSerializer.SerializeToElement(new
        {
            achievements = new { status = "available", value = Array.Empty<string>() },
            community_center = new { status = "available", value = new
            {
                completed = false, route_state = "undecided", max_grandpa_score_route = "community_center",
                areas_complete = new[] { false }, location_accessible = false,
                bundle_rows = new[] { new
                {
                    projection_status = "exact", area_id = 0, bundle_id = 2, area_complete = false,
                    complete = completed, required_slot_count = 1, completed_ingredient_count = completed ? 1 : 0,
                    ingredients = new[] { new { ingredient_index = 0, item_id_or_category = "66",
                        required_stack = 1, minimum_quality = minimum, completed } }
                } }
            } }
        });
        if (remote)
        {
            var npc = JsonSerializer.SerializeToNode(snapshot.State["npcs"])!;
            npc["social_interaction"]!["value"]![0]!["location_id"] = "SeedShop";
            snapshot.State["npcs"] = JsonSerializer.SerializeToElement(npc);
            snapshot.State["locations"] = CompleteSocialSnapshot(
                collisionValue: """{"location_id":"Town","width":20,"height":20,"notable_tiles":[]}""",
                routeConnectorsValue: """{"location_id":"Town","connectors":[{"kind":"warp","tile_x":12,"tile_y":10,"target_location":"SeedShop","target_x":4,"target_y":12,"resolved":true}]}""",
                routeGraphValue: """{"edges":[{"kind":"warp","from_location":"Town","from_x":12,"from_y":10,"target_location":"SeedShop","target_x":4,"target_y":12,"resolved":true}]}""").State["locations"];
        }
        ledger.SourceStateHash = snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return (snapshot, ledger);
    }

    [Theory]
    [InlineData(1, false, 0, false, false, false)]
    [InlineData(1, true, 0, false, false, false)]
    [InlineData(2, true, 0, false, false, true)]
    [InlineData(2, false, 0, false, false, true)]
    [InlineData(1, false, 2, false, false, true)]
    [InlineData(1, false, 0, true, false, true)]
    [InlineData(2, false, 0, false, true, false)]
    [InlineData(3, false, 0, false, true, true)]
    public void BundleGiftProtectsOnlyUnfilledUnitsBeforeTravelAndAtRefresh(
        int stack, bool remote, int minimum, bool completed, bool reserved, bool allowed)
    {
        var (snapshot, ledger) = BundleGiftFrame(stack, remote, minimum, completed, reserved);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var manual = evaluator.Evaluate(snapshot, ["social.gift_npc"], commitmentLedger: ledger);
        Assert.True(Assert.Single(manual.Options[0].SocialCandidates).Available);
        var global = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, [], ledger, protectProductionStock: true);
        var gift = Assert.Single(global.Options.Single(o => o.OptionId == "social.gift_npc").SocialCandidates);
        Assert.Equal(remote ? "route_connector_tile" : "social_gift_current", gift.Kind);
        Assert.Equal(allowed, gift.Available);
        Assert.Equal(!allowed, gift.BlockReasons.Contains("teacher_bundle_material_required"));
        Assert.Equal(allowed && !completed, gift.Parameters.Any(p => p.Name == TeacherBundleTrade.Marker));
        Assert.Contains(global.Options.Single(o => o.OptionId == "social.talk_npc").SocialCandidates, c => c.Available);
        var refreshed = evaluator.RefreshTeacherGift(snapshot, new() { OptionId = "social.gift_npc" },
            new StrategyCommitmentRead(snapshot, _ => ledger));
        Assert.Equal(allowed, Assert.Single(refreshed.Options[0].SocialCandidates).Available);
    }

    [Fact]
    public void BundleGiftRechecksSurplusAtDispatchAndRejectsStaleLedger()
    {
        var (snapshot, ledger) = BundleGiftFrame(2);
        var gift = Assert.Single(new CandidateOptionAvailabilityEvaluator().RefreshTeacherGift(snapshot,
            new() { OptionId = "social.gift_npc" }, new StrategyCommitmentRead(snapshot, _ => ledger))
            .Options[0].SocialCandidates);
        var plan = new DailyPlanCompiler().Compile([ToPrediction(gift, "social.gift_npc")], snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot, ledger);
        var action = Assert.Single(queue.Items.Where(i => i.OptionId == "executor.social_interact"));
        Assert.Equal("pending", action.Status);
        Assert.Contains(action.NormalizedCommand.Parameters, p => p.Name == TeacherBundleTrade.Marker);
        bool Ready(SnapshotEnvelope now) => new ActionQueueDispatchReadinessService()
            .Evaluate(queue, action, ledger, now.StateHash, now, new StrategyCommitmentRead(now, _ => ledger)).Ready;
        Assert.True(Ready(snapshot));
        Assert.False(Ready(BundleGiftFrame(1).Snapshot));
        var moved = BundleGiftFrame(2).Snapshot;
        moved.State["time"] = CompleteSocialSnapshot(currentTime: 930).State["time"];
        moved.StateHash = SnapshotHash.ComputeStateHash(moved.State);
        Assert.True(Ready(moved));
        ledger.Revision++;
        Assert.False(Ready(moved));
        var stale = new ActionQueueCompiler().Compile(plan, snapshot, ledger);
        Assert.Contains(stale.Items, i => i.BlockingReasons.Contains("teacher_bundle_trade_changed"));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void BundleGiftAppliesToSpecialOrderGiftsWithoutBlockingExplicitOrders(int stack, bool allowed)
    {
        var (snapshot, ledger) = BundleGiftFrame(stack);
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["inventory"]!["value"]![0]!["context_tags"] = new JsonArray("category_gem");
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["quests"] = QuestFields("Loved");
        ledger.SourceStateHash = snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var manual = evaluator.Evaluate(snapshot, ["quest.advance"], commitmentLedger: ledger);
        Assert.True(Assert.Single(manual.Options[0].EventCandidates).Available);
        var scoped = evaluator.RefreshTeacherGift(snapshot, new() { OptionId = "quest.advance" },
            new StrategyCommitmentRead(snapshot, _ => ledger));
        var gift = Assert.Single(scoped.Options[0].EventCandidates);
        Assert.Equal(allowed, gift.Available);
        if (!allowed)
        {
            Assert.Contains("teacher_bundle_material_required", gift.BlockReasons);
            return;
        }
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), scoped);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot, ledger);
        var action = Assert.Single(queue.Items.Where(i => i.OptionId == "executor.quest_npc_interact"));
        Assert.Equal("pending", action.Status);
        Assert.Contains(action.NormalizedCommand.Parameters, p => p.Name == TeacherBundleTrade.Marker);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, action, ledger,
            snapshot.StateHash, snapshot).Ready);
    }

    [Fact]
    public void BundleGiftRouteCarriesIdentityButNoTerminalPermission()
    {
        var (snapshot, ledger) = BundleGiftFrame(2, remote: true);
        var option = new CandidateOptionAvailabilityEvaluator().RefreshTeacherGift(snapshot,
            new() { OptionId = "social.gift_npc" }, new StrategyCommitmentRead(snapshot, _ => ledger));
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), option);
        var row = Assert.Single(ranked);
        Assert.Contains(row.Parameters, p => p.Name == TeacherBundleTrade.Marker);
        Assert.True(TeacherBundleTrade.Matches(row, snapshot.StateHash, ledger));
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("traverse_connector", step.Kind);
        Assert.Contains(step.Parameters, p => p.Name == "continuation.slot_index" && p.Value == "0");
        Assert.DoesNotContain(step.Parameters, p => p.Name == TeacherBundleTrade.Marker);
        row.SlotIndex = 1;
        Assert.False(TeacherBundleTrade.Matches(row, snapshot.StateHash, ledger));
    }
}
