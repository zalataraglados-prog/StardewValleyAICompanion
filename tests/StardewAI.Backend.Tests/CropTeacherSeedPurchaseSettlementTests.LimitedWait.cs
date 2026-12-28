using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Strategy;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.Testing;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Fact]
    public void LimitedPurchaseWaitRebindsOnceWithoutPayingOrFinishing()
    {
        using var f = LimitedWaitSource();
        var support = f.Open();
        var marker = f.Mark(support);
        var transition = LimitedWait(f);
        Assert.NotEmpty(MoneyCropTeacherFixture.Create<string[]>("ValidateSeedProgressFixture", transition, false));
        Assert.Empty(MoneyCropTeacherFixture.Create<string[]>("ValidateSeedProgressFixture", transition, true));
        var context = f.Verify(support, marker, transition);
        Assert.Equal("supporting_route_or_shop", context.Proof.Stage);
        Assert.Null(context.Proof.ExpectedUnitPrice);
        Assert.Empty(context.SettlementRequest.CurrencyConsumptions);
        Assert.Equal(marker.Ledger!.Revision, context.SettlementRequest.ExpectedLedgerRevision);
        var hash = context.SettlementRequest.SupportingTransitionReceiptSha256;
        var resumed = support.ResumeTransition(marker, transition, f.ProofPath, hash);
        var result = f.Settle(resumed, marker);
        var custody = resumed.VerifySettlementReply(result);
        Assert.Equal(marker.Ledger.Revision + 1, custody.Ledger.Revision);
        Assert.Equal(80, custody.Ledger.CurrencyReservations.Single(r => r.ReservationId == Id + ":seed-purchase:money").Amount);
        Assert.Throws<InvalidDataException>(() => custody.AcquiredSeedRequest);
        AssertOtherRootsUnchanged(f.Ledger, custody.Ledger);
        var duplicate = new ReservationPortfolioLedgerService()
            .SettleSupportingTransition(custody.Ledger, f.After, context.SettlementRequest, RecordedAt);
        Assert.False(duplicate.Accepted);
        Assert.Contains("supporting_transition_portfolio_already_settled", duplicate.Errors);
        File.AppendAllText(transition.ExecutionReceiptPath, " ");
        Assert.Throws<InvalidDataException>(() => support.ResumeTransition(marker, transition, f.ProofPath, hash));
    }

    [Theory]
    [InlineData("missing-progress")]
    [InlineData("more-attempts")]
    [InlineData("retry")]
    [InlineData("step-retry")]
    [InlineData("wrong-stop")]
    [InlineData("step-stop")]
    [InlineData("product-replan")]
    [InlineData("redecision")]
    [InlineData("aggregate-completion")]
    [InlineData("suppressed")]
    [InlineData("success")]
    [InlineData("objective")]
    [InlineData("step-completed")]
    [InlineData("completed")]
    [InlineData("finished")]
    [InlineData("missing-lease")]
    [InlineData("slot")]
    [InlineData("selected")]
    [InlineData("wrong-resume")]
    [InlineData("wrong-candidate")]
    [InlineData("wrong-option")]
    [InlineData("wrong-kind")]
    [InlineData("shop")]
    [InlineData("price")]
    [InlineData("item")]
    [InlineData("stock")]
    [InlineData("destination")]
    [InlineData("quantity")]
    [InlineData("step-stale")]
    [InlineData("stale")]
    [InlineData("no-facts")]
    [InlineData("bad-after")]
    [InlineData("wrong-command")]
    [InlineData("no-advance")]
    [InlineData("inconsistent-time")]
    [InlineData("missing-position")]
    [InlineData("moved")]
    [InlineData("cash")]
    public void LimitedPurchaseWaitRejectsUnprovenProgress(string fault)
    {
        using var f = LimitedWaitSource();
        var support = f.Open();
        var marker = f.Mark(support);
        var transition = LimitedWait(f, fault);
        Assert.Throws<InvalidDataException>(() => f.Verify(support, marker, transition));
    }

    private static Fixture LimitedWaitSource() => new(configureSource: snapshot =>
    {
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        foreach (var axis in new[] { "tile_x", "tile_y" })
            player[axis] = new JsonObject { ["status"] = "available", ["value"] = 4 };
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
    });

    private static MoneyRevenueCropNativeLifecycleTransitionRequest LimitedWait(Fixture f, string? fault = null)
    {
        var t = f.Transition(quantity: 0,
            supportingOptionId: fault == "wrong-command" ? "executor.traverse_connector" : "executor.wait_ticks",
            afterChange: after =>
            {
                var player = JsonNode.Parse(after.State["player"].GetRawText())!;
                if (fault == "cash") player["money"]!["value"] = 429;
                if (fault == "moved") player["tile_y"]!["value"] = 3;
                if (fault == "no-advance")
                {
                    after.InGameTime.Value = f.Before.InGameTime.Value;
                    after.State["time"] = f.Before.State["time"];
                }
                if (fault == "inconsistent-time") after.InGameTime.Value = 620;
                if (fault == "missing-position") player.AsObject().Remove("tile_x");
                after.State["player"] = JsonSerializer.SerializeToElement(player);
                after.StateHash = SnapshotHash.ComputeStateHash(after.State);
            });
        var queue = JsonNode.Parse(File.ReadAllText(t.QueuePath))!;
        var raw = JsonNode.Parse(File.ReadAllText(t.ExecutionReceiptPath))!;
        var step = raw["step_results"]![0]!;
        var item = queue["items"]![0]!;
        var parameters = item["normalized_command"]!["parameters"]!.AsArray();
        var lease = new JsonObject { ["kind"] = "economy_purchase" };
        parameters.Add(new JsonObject { ["name"] = "continuation.target_location", ["value"] = "SeedShop" });
        parameters.Add(new JsonObject { ["name"] = "continuation.item_id", ["value"] = "745" });
        parameters.Add(new JsonObject { ["name"] = "precondition", ["value"] = "candidate_id:" + t.SelectedCandidateId });
        parameters.Add(new JsonObject { ["name"] = "precondition", ["value"] = "timeline_status:deferred" });
        foreach (var p in parameters)
        {
            var name = p!["name"]!.GetValue<string>();
            if (name.StartsWith("continuation.", StringComparison.Ordinal))
                lease[name["continuation.".Length..]] = p["value"]!.DeepClone();
        }
        step["effective_queue_item"] = item.DeepClone();
        raw["queue_progress_verified"] = true;
        raw["success"] = false;
        raw["selected_candidate_completed"] = false;
        raw["primitive_verification_status"] = "verified";
        raw["objective_continuation"] = lease;
        raw["objective_continuation_completed"] = false;
        raw["objective_continuation_suppressed_until_day_change"] = false;
        raw["completed_objective_continuations"] = new JsonArray();
        raw["selected_queue_decision_complete"] = false;
        raw["selected_queue_candidate_count"] = 1;
        raw["selected_queue_resume_index"] = 0;
        raw["selected_queue_resume_candidate_id"] = t.SelectedCandidateId;
        step["selected_queue_candidate_completed"] = false;
        step["effective_selected_candidate_id"] = t.SelectedCandidateId;
        step["effective_selected_queue_index"] = 0;
        foreach (var row in new[] { raw, step })
        {
            row["queue_replan_applied"] = false;
            row["queue_replan_stop_reason"] = "max_queue_item_attempts_reached";
        }
        switch (fault)
        {
            case "missing-progress": raw.AsObject().Remove("queue_progress_verified"); break;
            case "more-attempts": raw["max_queue_item_attempts"] = 2; break;
            case "retry": raw["selected_queue_continuation_retry_next_iteration"] = true; break;
            case "step-retry": step["selected_queue_continuation_retry_next_iteration"] = true; break;
            case "wrong-stop": raw["queue_replan_stop_reason"] = "other"; break;
            case "step-stop": step["queue_replan_stop_reason"] = "other"; break;
            case "product-replan": raw["product_replan_required"] = true; break;
            case "redecision": step["selected_queue_redecision_required"] = true; break;
            case "aggregate-completion": raw["selected_queue_candidate_completed"] = true; break;
            case "suppressed": raw["objective_continuation_suppressed_until_day_change"] = true; break;
            case "success": raw["success"] = true; break;
            case "objective": raw["objective_continuation_completed"] = true; break;
            case "step-completed": step["selected_queue_candidate_completed"] = true; break;
            case "completed": raw["completed_objective_continuations"] = new JsonArray(lease.DeepClone()); break;
            case "finished": raw["selected_queue_decision_complete"] = true; break;
            case "missing-lease": raw["objective_continuation"] = null; break;
            case "slot": raw["selected_queue_resume_index"] = 1; break;
            case "selected": step["effective_selected_queue_index"] = 1; break;
            case "wrong-resume": raw["selected_queue_resume_candidate_id"] = "another"; break;
            case "wrong-candidate": step["effective_selected_candidate_id"] = "another"; break;
            case "wrong-option": lease["option_id"] = "economy.sell_items"; break;
            case "wrong-kind": lease["kind"] = "economy_sale"; break;
            case "shop": lease["shop_id"] = "another"; break;
            case "price": lease["max_unit_price"] = "1"; break;
            case "item": lease["qualified_item_id"] = "(O)472"; break;
            case "stock": lease["stock_id"] = "another"; break;
            case "destination": lease["target_location"] = "another"; break;
            case "quantity": lease["quantity"] = "2"; break;
            case "step-stale": step["after_snapshot_fresh"] = false; break;
            case "stale": raw["after_snapshot_fresh"] = false; break;
            case "no-facts": step["changed_facts"] = new JsonArray(); break;
            case "bad-after": raw["after_state_hash"] = "other"; break;
        }
        Fixture.Save(t.QueuePath, queue);
        Fixture.Save(t.ExecutionReceiptPath, raw);
        return t;
    }
}
