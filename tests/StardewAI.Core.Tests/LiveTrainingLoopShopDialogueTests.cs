using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class LiveTrainingLoopShopDialogueTests
{
    [Theory]
    [InlineData("executor.buy_shop_item")]
    [InlineData("executor.sell_shop_item")]
    public void LastAttemptCannotSplitATransactionFromItsOwnCleanup(string option)
    {
        var transaction = new JsonObject { ["option_id"] = option, ["status"] = "pending" };
        var close = new JsonObject { ["option_id"] = "executor.close_menu", ["status"] = "pending" };
        QueueReplanFilter.StampSelectedQueueIdentity(transaction, "selected", 1);
        QueueReplanFilter.StampSelectedQueueIdentity(close, "selected", 1);

        // At the item cap a rebuild starts at the first primitive of the unfinished
        // candidate. Leave both primitives for that rebuild instead of paying twice.
        Assert.False(QueueReplanFilter.CompletesSelectedQueueCandidate("applied", null, "selected", "selected"));
        Assert.True(QueueReplanFilter.WouldSplitShopTransaction(transaction, close, 12 - 11));
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(transaction, close, 12));
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(transaction, close, 2));
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(transaction, null, 1));
        QueueReplanFilter.StampSelectedQueueIdentity(close, "other", 1);
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(transaction, close, 1));
        QueueReplanFilter.StampSelectedQueueIdentity(close, "selected", 2);
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(transaction, close, 1));
        QueueReplanFilter.StampSelectedQueueIdentity(close, "selected", 1);
        close["status"] = "blocked";
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(transaction, close, 1));
        close["status"] = "pending";
        transaction["option_id"] = "executor.wait_ticks";
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(transaction, close, 1));
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("different_candidate", false)]
    [InlineData("different_index", false)]
    [InlineData("different_shop", false)]
    [InlineData("different_location", false)]
    [InlineData("different_question", false)]
    [InlineData("missing_answer", false)]
    [InlineData("duplicate_answer", false)]
    [InlineData("story_event", false)]
    [InlineData("blocked_step", false)]
    [InlineData("unavailable_menu", false)]
    [InlineData("no_continuation", false)]
    public void PreserveOnlyTheSameAlreadyPlannedShopResponse(string change, bool preserve)
    {
        JsonObject Parameter(string name, string value) => new() { ["name"] = name, ["value"] = value };
        var interaction = new JsonObject
        {
            ["option_id"] = "executor.interact",
            ["normalized_command"] = new JsonObject
            {
                ["parameters"] = new JsonArray(Parameter("continuation.option_id", "economy.buy_supplies"),
                    Parameter("continuation.shop_id", "Blacksmith"))
            }
        };
        var response = new JsonObject
        {
            ["option_id"] = "executor.choose_dialogue_response", ["status"] = "pending",
            ["normalized_command"] = new JsonObject
            {
                ["parameters"] = new JsonArray(Parameter("expected_shop_id", change == "different_shop" ? "Other" : "Blacksmith"),
                    Parameter("expected_dialogue_key", "Blacksmith"), Parameter("dialogue_response_key", "Shop"),
                    Parameter("continuation.option_id", change == "no_continuation" ? "" : "economy.buy_supplies"),
                    Parameter("continuation.shop_id", "Blacksmith"), Parameter("continuation.target_location", "Blacksmith"))
            }
        };
        QueueReplanFilter.StampSelectedQueueIdentity(interaction, "original-selected-purchase", 0);
        QueueReplanFilter.StampSelectedQueueIdentity(response,
            change == "different_candidate" ? "unrelated" : "original-selected-purchase", change == "different_index" ? 1 : 0);
        var snapshot = JsonNode.Parse("""
            { "state": { "player": { "location_id": { "value": "Blacksmith" } }, "menus": {
              "active_menu": { "status": "available", "value": { "type": "DialogueBox", "is_open": true,
                "dialogue_is_question": true, "event_up": false, "last_question_key": "Blacksmith" } },
              "menu_specific_state": { "status": "available", "value": { "responses": [
                { "response_key": "Shop" }, { "response_key": "Upgrade" }, { "response_key": "Leave" }
              ] } } } } }
            """)!.AsObject();
        if (change == "different_location") snapshot["state"]!["player"]!["location_id"]!["value"] = "Town";
        if (change == "different_question") snapshot["state"]!["menus"]!["active_menu"]!["value"]!["last_question_key"] = "Sleep";
        if (change == "story_event") snapshot["state"]!["menus"]!["active_menu"]!["value"]!["event_up"] = true;
        if (change == "unavailable_menu") snapshot["state"]!["menus"]!["active_menu"]!["status"] = "unavailable";
        if (change == "blocked_step") response["status"] = "blocked";
        var responses = snapshot["state"]!["menus"]!["menu_specific_state"]!["value"]!["responses"]!.AsArray();
        if (change == "missing_answer") responses.RemoveAt(0);
        if (change == "duplicate_answer") responses.Add(new JsonObject { ["response_key"] = "Shop" });

        var retained = QueueReplanFilter.CanContinuePlannedShopResponse(interaction, response, snapshot);
        Assert.Equal(preserve, retained);
        var decision = QueueReplanFilter.DecideAfterExecution("applied", true, true, false, true, true, !retained);
        Assert.Equal(!preserve, decision.ShouldReplan);
        Assert.False(decision.ShouldStop);
    }
}
