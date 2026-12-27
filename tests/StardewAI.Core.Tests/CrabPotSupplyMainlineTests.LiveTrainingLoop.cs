using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed partial class CrabPotSupplyMainlineTests
{
    [Theory]
    [InlineData("(O)685", true)]
    [InlineData("(O)710", false)]
    public void DeferredSupplyKeepsPurposeAndExactShopIdentity(string product, bool bait)
    {
        var snapshot = Snapshot(product, bait, true, waiting: true);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var candidate = Assert.Single(new EventCandidateRanker().Rank(
            new BaselineTrainingReport(), availability, "goal.fishing.complete_master_angler"));
        var plan = new DailyPlanCompiler().Compile(new[] { candidate }, snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal(new[] { "executor.wait_ticks", "executor.buy_shop_item", "executor.close_menu" },
            queue.Items.Select(item => item.OptionId));
        Assert.All(queue.Items, item => Assert.Empty(item.BlockingReasons));
        AssertParameter(queue.Items[1].NormalizedCommand.Parameters,
            "compiler_context.runtime_shop_stock_recheck_required", "true");

        var wait = JsonSerializer.SerializeToNode(queue.Items[0])!.AsObject();
        var lease = QueueReplanFilter.ReadObjectiveContinuation(wait);
        Assert.NotNull(lease);
        Assert.Equal("economy_purchase", lease["kind"]!.ToString());
        Assert.Equal("fishing.collect_crab_pots", lease["option_id"]!.ToString());
        Assert.Null(QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(
            JsonSerializer.SerializeToNode(queue.Items[2])!.AsObject()));
        Assert.True(MasterAnglerCurrentCandidateMatcher.TryReadCompletePossibleFish(
            candidate, out var outcomes));
        Assert.Equal("(O)715", Assert.Single(outcomes));

        plan.Steps[1].Parameters.Single(p => p.Name == "continuation.crab_pot_supply_kind").Value = "wrong";
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, snapshot).Status);
    }

    [Fact]
    public void AlternateStandsShareOneObjectiveAndOnlyTheSameOfferCanResume()
    {
        var snapshot = Snapshot("(O)685", true, true);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var offer = Assert.Single(new EventCandidateRanker().Rank(
            new BaselineTrainingReport(), availability, "goal.fishing.complete_master_angler"));
        var buy = JsonSerializer.SerializeToNode(offer)!.AsObject();
        var stands = new JsonArray();
        foreach (var x in new[] { 5, 4, 6 })
        {
            var stand = buy.DeepClone().AsObject();
            stand["candidate_id"] = "approach:" + x;
            stand["kind"] = "interact_endpoint";
            stand["tile_x"] = x;
            stand["tile_y"] = 5;
            stands.Add(stand);
        }
        var optional = buy.DeepClone().AsObject();
        optional["candidate_id"] = "unrelated";
        optional["rank"] = 50;
        optional["option_id"] = "economy.buy_supplies";
        optional["shop_id"] = "Blacksmith";
        var full = stands.DeepClone().AsArray();
        full.Add(optional);
        var plan = new DailyPlanCompiler().Compile(
            full.Deserialize<PolicyEventCandidatePrediction[]>()!, snapshot.StateHash);
        Assert.Single(plan.CandidateAudit.Where(row => row.Decision == "accepted"));
        Assert.Contains(plan.CandidateAudit, row => row.CandidateId == "unrelated" &&
            row.Decision == "skipped" && row.Reasons.Contains("rolling_horizon_fresh_replan_barrier"));
        var decision = SelectedQueueDecisionLease.CreateFromPlan(plan,
            new JsonObject { ["ranked_event_candidates"] = stands });
        var selected = Assert.Single(decision.Candidates);
        var continuation = Assert.IsType<JsonObject>(selected.ObjectiveContinuation);
        var menu = new JsonArray(buy);
        Assert.Single(SelectedQueueCandidateMatcher.FilterMaterializedCandidates(menu, selected));
        buy["parameters"]!.AsArray().Single(p => p!["name"]!.ToString() == "continuation.stock_id")!["value"] = "changed";
        Assert.Empty(SelectedQueueCandidateMatcher.FilterMaterializedCandidates(menu, selected));

        var released = new List<JsonObject>();
        var refresh = new JsonObject { ["state_hash"] = "stale", ["objective"] = continuation.DeepClone() };
        var state = JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        Assert.False(QueueReplanFilter.ReleaseUnavailableSupply(refresh, state, released));
        refresh["state_hash"] = snapshot.StateHash;
        Assert.True(QueueReplanFilter.ReleaseUnavailableSupply(refresh, state, released));
        Assert.Empty(QueueReplanFilter.FilterSuppressedContinuations(stands, released));
        Assert.Single(QueueReplanFilter.FilterSuppressedContinuations(menu, released));
    }

    [Theory]
    [InlineData("(O)710", false, 1500)]
    [InlineData("(O)685", true, 5)]
    public void SupplyCompletionSeparatesThePurposeLimitFromTheExactMenuPrice(string product, bool bait, int limit)
    {
        var snapshot = Snapshot(product, bait, true);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        PolicyEventCandidatePrediction[] Offers() => new EventCandidateRanker().Rank(new BaselineTrainingReport(),
            evaluator.Evaluate(snapshot, [CrabPotSupplyIdentity.OptionId]), "goal.fishing.complete_master_angler");
        var initial = Offers();
        var compiler = new DailyPlanCompiler();
        var lease = Assert.Single(SelectedQueueDecisionLease.CreateFromPlan(compiler.Compile(initial, snapshot.StateHash),
            new JsonObject { ["ranked_event_candidates"] = JsonSerializer.SerializeToNode(initial) }).Candidates);
        var order = Assert.IsType<JsonObject>(lease.ObjectiveContinuation);
        Assert.Equal(limit.ToString(), order["max_unit_price"]!.ToString());
        var menus = snapshot.State["menus"].Deserialize<JsonObject>()!;
        var entry = menus["shop_stock"]!["value"]!["entries"]![0]!;
        foreach (var price in new[] { limit + 1, limit, limit - 1 })
        {
            entry["price"] = price;
            entry["total_price_for_one_purchase"] = price;
            snapshot.State["menus"] = JsonSerializer.SerializeToElement(menus);
            snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
            var current = JsonSerializer.SerializeToNode(Offers())!.AsArray();
            var locked = SelectedQueueCandidateMatcher.FilterMaterializedCandidates(current, lease);
            Assert.True(JsonNode.DeepEquals(locked, QueueReplanFilter.FilterRankedCandidates(current, order)));
            if (price > limit)
            {
                Assert.Empty(locked);
                continue;
            }
            var row = Assert.Single(locked)!.Deserialize<PolicyEventCandidatePrediction>()!;
            var queue = new ActionQueueCompiler().Compile(compiler.Compile([row], snapshot.StateHash), snapshot);
            Assert.Equal("pending", queue.Status);
            var buy = queue.Items[0];
            AssertParameter(buy.NormalizedCommand.Parameters, "expected_unit_price", price.ToString());
            AssertParameter(buy.NormalizedCommand.Parameters, "max_unit_price", price.ToString());
            var item = JsonSerializer.SerializeToNode(buy)!.AsObject();
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(item, order, "applied"));
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(item, order, "blocked"));
            foreach (var (name, value) in new[]
            {
                (CrabPotSupplyIdentity.KindParameter, bait ? "crab_pot" : "bait"),
                ("continuation.max_unit_price", (limit + 1).ToString()),
                ("expected_unit_price", (price + 1).ToString()), ("quantity", "2"), ("expected_output_stack", "2")
            })
            {
                var changed = item.DeepClone().AsObject();
                changed["normalized_command"]!["parameters"]!.AsArray().Single(p => p!["name"]!.ToString() == name)!["value"] = value;
                Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(changed, order, "applied"), name);
            }
        }
    }

    [Fact]
    public void OneSelectionHasTwoReceiptsAndCannotPayAgainToResumeClose()
    {
        var snapshot = VisitSnapshot("ready");
        var options = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["fishing.collect_crab_pots"]);
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), options,
            "goal.fishing.complete_master_angler");
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var queue = JsonSerializer.SerializeToNode(new ActionQueueCompiler().Compile(plan, snapshot))!.AsObject();
        var ranking = new JsonObject { ["ranked_event_candidates"] = JsonSerializer.SerializeToNode(ranked) };
        var items = queue["items"]!.AsArray().Select(node => node!.AsObject()).ToArray();
        var root = items[0];
        var extra = items[1];
        var close = items[2];
        foreach (var lease in new[] { SelectedQueueDecisionLease.Create(queue, ranking),
                     SelectedQueueDecisionLease.CreateFromPlan(plan, ranking) })
            Assert.Equal("(O)710", Assert.Single(lease.Candidates).ObjectiveContinuation!["qualified_item_id"]!.GetValue<string>());
        Assert.True(QueueReplanFilter.WouldSplitShopTransaction(root, extra, 2));
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(root, extra, 3));
        Assert.True(QueueReplanFilter.WouldSplitShopTransaction(extra, close, 1));
        Assert.Null(QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(close));
        foreach (var item in new[] { root, extra })
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(item,
                QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(item), "applied", null, true));

        var receipt = JsonNode.Parse("""
            {"option_id":"executor.buy_shop_item","status":"applied","primitive_verification_status":"verified",
             "changed_facts":[{"path":"player.money","before":1505,"after":5},
                              {"path":"player.inventory.(O)710.count","before":0,"after":1}]}
            """)!.AsObject();
        var after = JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        var player = after["state"]!["player"]!;
        player["crab_pot_placement"]!["value"]!["inventory_crab_pot_count"] = 1;
        player["inventory"]!["value"]!.AsArray().Add(new JsonObject { ["qualified_item_id"] = "(O)710", ["stack"] = 1 });
        player["money"]!["value"] = 5;
        var bait = after["state"]!["menus"]!["shop_stock"]!["value"]!["entries"]![1]!;
        bait["currency_balance"] = 5;
        Assert.True(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        receipt["primitive_verification_status"] = "unverified";
        Assert.False(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        receipt["primitive_verification_status"] = "verified";
        bait["price"] = 6;
        Assert.False(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        bait["price"] = 5;
        player["inventory"]!["value"]!.AsArray().Add(new JsonObject { ["category"] = -21, ["stack"] = 1 });
        Assert.False(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        ranking["ranked_event_candidates"]![0]!["parameters"] = new JsonArray();
        Assert.Throws<InvalidOperationException>(() => SelectedQueueDecisionLease.Create(queue, ranking));
    }

    [Theory]
    [InlineData("required", true)]
    [InlineData("alternatives", false)]
    [InlineData("balance_changed", false)]
    [InlineData("bag_full", false)]
    [InlineData("other_counter", false)]
    [InlineData("stock_gone", false)]
    public void AdjacentIndependentOrdersShareACounterOnlyWhileTheSecondOrderIsStillValid(
        string scenario, bool keepOpen)
    {
        var snapshot = VisitSnapshot("ready");
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["economy.buy_supplies"]);
        var orders = new EventCandidateRanker().Rank(new BaselineTrainingReport(), options, "daily.closed_loop")
            .OrderByDescending(row => row.UnitPrice).ToArray();
        Assert.Equal(2, orders.Length);
        orders[0].Rank = 1;
        orders[1].Rank = 2;
        var ids = orders.Select(row => row.CandidateId).ToArray();
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(orders, snapshot.StateHash, 1000,
            scenario == "alternatives" ? [] : [ids[0]], scenario == "alternatives" ? ids : [ids[1]]);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var items = queue.Items.Select(row => JsonSerializer.SerializeToNode(row)!.AsObject()).ToArray();
        Assert.Equal(4, items.Length);
        var receipt = JsonNode.Parse("""
            {"option_id":"executor.buy_shop_item","status":"applied","primitive_verification_status":"verified",
             "changed_facts":[{"path":"player.money","before":1505,"after":5},
                              {"path":"player.inventory.(O)710.count","before":0,"after":1}]}
            """)!.AsObject();
        var after = JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        var shop = after["state"]!["menus"]!["shop_stock"]!["value"]!;
        if (scenario == "other_counter") shop["shop_id"] = "different";
        var second = shop["entries"]![1]!;
        second["currency_balance"] = scenario == "balance_changed" ? 4 : 5;
        if (scenario == "bag_full") second["could_inventory_accept"] = false;
        if (scenario == "stock_gone") shop["entries"]!.AsArray().RemoveAt(1);
        Assert.Equal(keepOpen, QueueReplanFilter.CanShareCounter(items[0], items[1], items[2], items[3], receipt, after));
    }
}
