using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class LiveTrainingLoopShopDialogueTests
{
    [Theory]
    [InlineData("same_counter", true)]
    [InlineData("filtered", false)]
    [InlineData("not_bound", false)]
    [InlineData("other_goal", false)]
    [InlineData("other_exit", false)]
    [InlineData("same_slot", false)]
    [InlineData("other_shop", false)]
    [InlineData("unverified", false)]
    [InlineData("short_payment", false)]
    [InlineData("closing", false)]
    [InlineData("price_drift", false)]
    [InlineData("missing_close", false)]
    public void CounterVisitRequiresBoundDistinctSalesExactReceiptAndFreshRecompile(string scenario, bool continues)
    {
        static JsonObject P(string name, string value) => new() { ["name"] = name, ["value"] = value };
        static JsonObject Offer(string id, string product, int slot) => new()
        {
            ["candidate_id"] = id, ["option_id"] = "economy.sell_items", ["kind"] = "route_connector_tile",
            ["available"] = true, ["allowed_now"] = true, ["timeline_status"] = "ready_now",
            ["location_id"] = "Farm", ["shop_id"] = "FishShop", ["slot_index"] = slot, ["quantity"] = 1, ["unit_price"] = 50,
            ["qualified_item_id"] = product, ["closes_at"] = 1700,
            ["parameters"] = new JsonArray(P("continuation.option_id", "economy.sell_items"),
                P("continuation.shop_id", "FishShop"), P("continuation.target_location", "FishShop"),
                P("continuation.qualified_item_id", product), P("continuation.item_id", product[3..]),
                P("continuation.slot_index", slot.ToString()), P("continuation.quantity", "1"),
                P("continuation.expected_unit_price", "50"), P("route.connector_resolved", "true"),
                P("connector_kind", "warp"), P("expected_target_location", "BusStop"), P("target_tile_x", "80"),
                P("target_tile_y", "15"), P("expected_arrival_tile_x", "0"), P("expected_arrival_tile_y", "23"))
        };
        static JsonObject Item(string id, string kind, params JsonObject[] parameters)
        {
            var args = new JsonArray(P("precondition", "candidate_id:" + id), P("budget.accepted_candidate_index", "0"));
            foreach (var p in parameters) args.Add(p);
            return new JsonObject { ["option_id"] = "executor." + kind, ["status"] = "pending",
                ["normalized_command"] = new JsonObject { ["parameters"] = args } };
        }
        static JsonObject Sale(string id, string product, string slot, string price) =>
            Item(id, "sell_shop_item", P("expected_shop_id", "FishShop"), P("qualified_item_id", product),
                P("slot_index", slot), P("quantity", "1"), P("expected_unit_price", price));

        var first = Offer("one", "(O)146", 10);
        var second = Offer("two", "(O)723", scenario == "same_slot" ? 10 : 11);
        if (scenario == "other_exit") second["parameters"]!.AsArray().Last()!["value"] = "22";
        var route = Item("one", "traverse_connector", first["parameters"]!.AsArray()
            .Select(p => p!.DeepClone().AsObject()).ToArray());
        var ranking = new JsonObject
        {
            ["ranked_event_candidates"] = new JsonArray(first, second),
            ["goal_resolution"] = new JsonObject { ["status"] = "resolved",
                ["direction_id"] = scenario == "other_goal" ? "other" : "earn_money",
                ["bound_candidate_ids"] = scenario == "not_bound" ? new JsonArray("one") : new JsonArray("one", "two") },
            ["goal_resolution_binding_filter"] = new JsonObject { ["active"] = true,
                ["primary_candidate_ids"] = scenario == "filtered" ? new JsonArray("one") : new JsonArray("one", "two") }
        };
        var lease = SelectedQueueDecisionLease.Create(new JsonObject { ["items"] = new JsonArray(route) }, ranking);
        var receipt = JsonNode.Parse("""
            {"option_id":"executor.sell_shop_item","status":"applied","primitive_verification_status":"verified",
             "changed_facts":[{"path":"player.money","before":100,"after":150},
             {"path":"player.inventory.(O)146.count","before":1,"after":0}]}
            """)!.AsObject();
        var snapshot = JsonNode.Parse("""
            {"state":{"menus":{"sell_context":{"status":"available","value":{"shop_id":"FishShop"}}}}}
            """)!.AsObject();
        if (scenario == "other_shop") snapshot["state"]!["menus"]!["sell_context"]!["value"]!["shop_id"] = "SeedShop";
        if (scenario == "unverified") receipt["primitive_verification_status"] = "unverified";
        if (scenario == "short_payment") receipt["changed_facts"]![0]!["after"] = 149;
        var next = QueueReplanFilter.NextCounterSale(lease.CounterSales, Sale("one", "(O)146", "10", "50"),
            Item("one", "close_menu"), receipt, snapshot, scenario == "closing" ? 1659 : 1210);
        var sale = Sale("two", "(O)723", "11", scenario == "price_drift" ? "49" : "50");
        Assert.Equal(continues, next is not null && QueueReplanFilter.IsExactCounterSale(
            scenario == "missing_close" ? [sale] : [sale, Item("two", "close_menu")], next));
    }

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
