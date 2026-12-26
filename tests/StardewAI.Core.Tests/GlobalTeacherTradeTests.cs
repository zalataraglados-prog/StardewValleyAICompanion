using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class GlobalTeacherTradeTests
{
    [Fact]
    public void OnlyVerifiedMatchingPotReleasesDeferredBaitEvenIfFollowingWorkBlocks()
    {
        var order = JsonNode.Parse("""
            {"kind":"economy_purchase","option_id":"fishing.collect_crab_pots","shop_id":"FishShop",
             "qualified_item_id":"(O)685","crab_pot_supply_kind":"bait"}
            """)!.AsObject();
        var ranking = JsonNode.Parse("""
            {"ranked_event_candidates":[{"kind":"collect_crab_pot","option_id":"fishing.collect_crab_pots",
              "candidate_id":"pot-a","available":true,"timeline_status":"ready_now","block_reasons":[]}]}
            """)!.AsObject();
        var execution = JsonNode.Parse("""
            {"status":"blocked","step_results":[{"option_id":"executor.collect_crab_pot","status":"applied",
              "source_planning_option_id":"fishing.collect_crab_pots","effective_selected_candidate_id":"pot-a",
              "selected_queue_candidate_completed":true,"after_snapshot_fresh":true,
              "primitive_verification_status":"verified"},{"status":"blocked"}]}
            """)!.AsObject();
        var day = new List<JsonObject>();
        var row = ranking["ranked_event_candidates"]![0]!;
        row["available"] = false;
        Assert.False(QueueReplanFilter.TryDeferBaitUntilCollection(day, order, ranking));
        row["available"] = true;
        order["shop_id"] = "Other";
        Assert.False(QueueReplanFilter.TryDeferBaitUntilCollection(day, order, ranking));
        order["shop_id"] = "FishShop";
        Assert.True(QueueReplanFilter.TryDeferBaitUntilCollection(day, order, ranking));
        Assert.False(QueueReplanFilter.AddSuppressedContinuation(day, order));
        foreach (var field in new[] { "effective_selected_candidate_id", "after_snapshot_fresh",
            "primitive_verification_status", "source_planning_option_id", "selected_queue_candidate_completed" })
        {
            var invalid = execution.DeepClone().AsObject();
            invalid["step_results"]![0]![field] = "other";
            Assert.Equal(0, QueueReplanFilter.ReleaseBaitAfterCollection(day, invalid));
        }
        Assert.Equal(1, QueueReplanFilter.ReleaseBaitAfterCollection(day, execution));
        Assert.Empty(day);

        // An existing completion can't be downgraded to a temporary deferral.
        Assert.True(QueueReplanFilter.AddSuppressedContinuation(day, order));
        Assert.False(QueueReplanFilter.TryDeferBaitUntilCollection(day, order, ranking));
        Assert.Equal(0, QueueReplanFilter.ReleaseBaitAfterCollection(day, execution));
        Assert.Single(day);
    }

    [Fact]
    public void OpenStockIsNotDemandAndOtherGoalsRemainAvailable()
    {
        var quotes = JsonNode.Parse("""
            [
              {"candidate_id":"coal","option_id":"economy.buy_supplies"},
              {"candidate_id":"seed","option_id":"economy.buy_supplies"},
              {"candidate_id":"bait","option_id":"fishing.collect_crab_pots"},
              {"candidate_id":"letter","option_id":"mail.process_letter"}
            ]
            """)!.AsArray();
        var report = new JsonObject();
        var result = QueueReplanFilter.FilterTeacherTrades(quotes, ["seed"], [], report);
        Assert.Equal(new[] { "seed", "bait", "letter" }, result.Select(r => r!["candidate_id"]!.ToString()));
        Assert.Equal("coal", report["teacher_trade_exclusions"]![0]!["candidate_id"]!.ToString());
        Assert.Equal(4, quotes.Count);
        Assert.Equal(2, QueueReplanFilter.FilterTeacherTrades(quotes, null, [], report).Count);
    }

    [Fact]
    public void VerifiedCostOnlyGuardsTheSameItemBelowItsUnitCostUntilDayReset()
    {
        var purchase = JsonNode.Parse("""
            {"kind":"economy_purchase","option_id":"economy.buy_supplies","qualified_item_id":"(O)382"}
            """)!.AsObject();
        var receipt = JsonNode.Parse("""
            {"option_id":"executor.buy_shop_item","status":"applied","primitive_verification_status":"verified",
             "changed_facts":[{"path":"player.money","before":"500","after":"250"},
                              {"path":"player.inventory.(O)382.count","before":"0","after":"2"}]}
            """)!.AsObject();
        var sales = JsonNode.Parse("""
            [
              {"candidate_id":"loss","option_id":"economy.sell_items","qualified_item_id":"(O)382","unit_price":124},
              {"candidate_id":"equal","option_id":"economy.ship_items","qualified_item_id":"(O)382","unit_price":125},
              {"candidate_id":"other","option_id":"economy.sell_items","qualified_item_id":"(O)378","unit_price":5}
            ]
            """)!.AsArray();
        var day = new List<JsonObject>();
        var copy = purchase.DeepClone().AsObject();
        QueueReplanFilter.RecordVerifiedPurchase(copy, receipt);
        Assert.True(QueueReplanFilter.AddSuppressedContinuation(day, copy));
        Assert.False(QueueReplanFilter.AddSuppressedContinuation(day, purchase));
        var result = QueueReplanFilter.FilterTeacherTrades(sales, ["loss"], day, new());
        Assert.Equal(new[] { "equal", "other" }, result.Select(r => r!["candidate_id"]!.ToString()));
        day.Clear();
        Assert.Equal(3, QueueReplanFilter.FilterTeacherTrades(sales, null, day, new()).Count);
        receipt["primitive_verification_status"] = "failed";
        QueueReplanFilter.RecordVerifiedPurchase(purchase, receipt);
        Assert.Null(purchase["verified_purchase"]);
        receipt["primitive_verification_status"] = "verified";
        receipt["changed_facts"]![1]!["after"] = "0";
        QueueReplanFilter.RecordVerifiedPurchase(purchase, receipt);
        Assert.Null(purchase["verified_purchase"]);
    }

    [Fact]
    public void DoesNotOverrideExplicitRequestsOrModelPolicy()
    {
        var options = new LiveTrainingOptions { ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true };
        Assert.True(QueueReplanFilter.IsGlobalBaselineTeacher(options));
        options.DailyPlanCandidateOptionIds = ["economy.buy_supplies"];
        Assert.False(QueueReplanFilter.IsGlobalBaselineTeacher(options));
        options.DailyPlanCandidateOptionIds = [];
        options.PolicyCheckpointPath = "model";
        Assert.False(QueueReplanFilter.IsGlobalBaselineTeacher(options));
    }
}
