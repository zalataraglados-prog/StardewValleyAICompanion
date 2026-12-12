using System.Text.Json.Nodes;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    public static bool CanContinuePlannedShopResponse(
        JsonObject interaction, JsonObject response, JsonObject freshSnapshot)
    {
        var index = ReadAcceptedCandidateIndex(interaction);
        var candidate = EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(interaction);
        var shop = ReadParameter(response, "expected_shop_id");
        var question = ReadParameter(response, "expected_dialogue_key");
        var answer = ReadParameter(response, "dialogue_response_key");
        var location = ReadParameter(response, "continuation.target_location");
        if (ReadString(interaction, "option_id") != "executor.interact" ||
            ReadString(response, "option_id") != "executor.choose_dialogue_response" ||
            ReadString(response, "status") != "pending" || index < 0 ||
            index != ReadAcceptedCandidateIndex(response) || string.IsNullOrWhiteSpace(candidate) ||
            candidate != EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(response) ||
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
