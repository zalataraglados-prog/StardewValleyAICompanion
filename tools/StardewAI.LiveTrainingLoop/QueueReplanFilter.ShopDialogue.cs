using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    // Called only after a resumed selection has no executable items. Opening
    // the right shop is not a completed purchase. Don't reopen the same offer.
    public static bool ReleaseUnavailableSupply(JsonObject? refresh, JsonObject snapshot,
        ICollection<JsonObject> suppressed)
    {
        if (refresh?["objective"] is not JsonObject purchase ||
            ReadString(purchase, "kind") != "economy_purchase" ||
            !CrabPotSupplyIdentity.Matches(ReadString(purchase, "option_id"), ReadString(purchase, "shop_id"),
                ReadString(purchase, "qualified_item_id"), ReadString(purchase, "crab_pot_supply_kind")) ||
            ReadString(purchase, "stock_id").Length == 0 ||
            ReadString(refresh, "state_hash").Length == 0 ||
            ReadString(refresh, "state_hash") != ReadString(snapshot, "state_hash"))
            return false;

        var menu = snapshot["state"]?["menus"]?["menu_specific_state"] as JsonObject;
        if (ReadString(menu, "status") != "available" || menu?["value"] is not JsonObject current ||
            ReadString(current, "kind") != "shop" ||
            ReadString(current, "shop_id") != ReadString(purchase, "shop_id"))
            return false;

        AddSuppressedContinuation(suppressed, purchase);
        return true;
    }

    private static bool SameSelectedShopCandidate(JsonObject first, JsonObject next)
    {
        var index = ReadAcceptedCandidateIndex(first);
        var id = EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(first);
        return index >= 0 && index == ReadAcceptedCandidateIndex(next) &&
            !string.IsNullOrWhiteSpace(id) && id == EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(next);
    }

    public static bool WouldSplitShopTransaction(JsonObject transaction, JsonObject? next, int remainingAttempts) =>
        next is not null &&
        ReadString(transaction, "option_id") is "executor.buy_shop_item" or "executor.sell_shop_item" &&
        (remainingAttempts == 1 && ReadString(next, "option_id") == "executor.close_menu" ||
         remainingAttempts < 3 && IsFirstUseSupply(next)) &&
        ReadString(next, "status") == "pending" && SameSelectedShopCandidate(transaction, next);

    public static bool CanContinuePlannedShopResponse(
        JsonObject interaction, JsonObject response, JsonObject freshSnapshot)
    {
        var shop = ReadParameter(response, "expected_shop_id");
        var question = ReadParameter(response, "expected_dialogue_key");
        var answer = ReadParameter(response, "dialogue_response_key");
        var location = ReadParameter(response, "continuation.target_location");
        if (ReadString(interaction, "option_id") != "executor.interact" ||
            ReadString(response, "option_id") != "executor.choose_dialogue_response" ||
            ReadString(response, "status") != "pending" || !SameSelectedShopCandidate(interaction, response) ||
            string.IsNullOrWhiteSpace(shop) || string.IsNullOrWhiteSpace(question) ||
            string.IsNullOrWhiteSpace(answer) || string.IsNullOrWhiteSpace(location) ||
            ReadParameter(response, "continuation.option_id") is not ("economy.buy_supplies" or "economy.sell_items") ||
            ReadParameter(interaction, "continuation.option_id") != ReadParameter(response, "continuation.option_id") ||
            ReadParameter(interaction, "continuation.shop_id") != shop ||
            ReadParameter(response, "continuation.shop_id") != shop)
            return false;

        var state = freshSnapshot["state"] as JsonObject;
        var menus = state?["menus"] as JsonObject;
        if (menus?["active_menu"]?["status"]?.GetValue<string>() != "available" ||
            menus["menu_specific_state"]?["status"]?.GetValue<string>() != "available" ||
            menus["active_menu"]?["value"] is not JsonObject menu ||
            ReadString(menu, "type") != "DialogueBox" ||
            !HasBoolean(menu, "is_open", true) || !HasBoolean(menu, "dialogue_is_question", true) ||
            !HasBoolean(menu, "event_up", false) ||
            ReadString(menu, "last_question_key") != question ||
            ReadSnapshotField(state?["player"] as JsonObject, "location_id") != location ||
            menus["menu_specific_state"]?["value"]?["responses"] is not JsonArray responses)
            return false;

        // Retain the already compiled answer, not a new choice or a generic menu close.
        // The original native executor still validates the exact question/shop whitelist.
        return responses.OfType<JsonObject>().Count(row => ReadString(row, "response_key") == answer) == 1;
    }

    private static bool HasBoolean(JsonObject value, string name, bool expected) =>
        value[name] is JsonValue scalar && scalar.TryGetValue<bool>(out var actual) && actual == expected;
}
