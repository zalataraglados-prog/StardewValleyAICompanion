using System.Text.Json.Nodes;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    // The journey changes candidate IDs (connector, approach, accept).
    // Only the native offer identity survives. Leave existing leases untouched.
    public static JsonObject? DailyBoardTrip(JsonObject item, JsonObject fresh)
    {
        var fingerprint = ReadParameter(item, "quest_offer_fingerprint");
        if (fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigit) ||
            !BoardCommand(item, fingerprint) || !LiveOffer(fresh, fingerprint, accepted: false))
            return null;

        var raw = EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(item);
        var travel = ReadString(item, "option_id") switch
        {
            "executor.traverse_connector" => ReadParameter(item, "continuation.option_id") == "quest.accept_daily" &&
                ReadParameter(item, "continuation.target_location") == "Town" &&
                raw.StartsWith("quest.accept_daily:route:" + fingerprint + ":", StringComparison.Ordinal),
            "executor.move_to_tile" => ReadParameter(item, "target_location") == "Town" &&
                raw == "quest.accept_daily:approach:" + fingerprint,
            _ => false
        };
        return travel ? new JsonObject
        {
            ["kind"] = "quest", ["option_id"] = "quest.accept_daily",
            ["quest_candidate_id"] = "daily_quest_offer:" + fingerprint,
            ["quest_offer_fingerprint"] = fingerprint, ["target_location"] = "Town"
        } : null;
    }

    private static bool BoardCommand(JsonObject item, string fingerprint) =>
        ReadParameter(item, "quest_interaction_kind") == "accept_daily" &&
        ReadParameter(item, "quest_candidate_id") == "daily_quest_offer:" + fingerprint &&
        ReadParameter(item, "quest_offer_fingerprint") == fingerprint;

    private static bool LiveOffer(JsonObject state, string fingerprint, bool accepted) =>
        state["state"]?["quests"]?["daily_quest_offer"] is JsonObject field &&
        ReadString(field, "status") == "available" && field["value"] is JsonObject offer &&
        ReadString(offer, "offer_fingerprint") == fingerprint &&
        HasBoolean(offer, "accepted_daily_quest", accepted) &&
        (accepted || (HasBoolean(offer, "available", true) && HasBoolean(offer, "can_accept", true) &&
            ReadString(offer, "board_action_raw") == "Billboard 3"));

    private static bool IsBoardTrip(JsonObject? objective) =>
        ReadString(objective, "kind") == "quest" && ReadString(objective, "option_id") == "quest.accept_daily" &&
        ReadString(objective, "quest_offer_fingerprint") is { Length: 64 } id &&
        ReadString(objective, "quest_candidate_id") == "daily_quest_offer:" + id;

    private static bool SameBoardPair(JsonObject open, JsonObject? next) =>
        next is not null && ReadString(open, "option_id") == "executor.interact" &&
        ReadParameter(open, "expected_action_type") == "Billboard" &&
        ReadString(next, "option_id") == "executor.accept_daily_quest" &&
        ReadString(next, "status") == "pending" && SameSelectedCandidate(open, next);

    public static bool WouldSplitBoardAcceptance(JsonObject open, JsonObject? next, int remainingAttempts) =>
        remainingAttempts == 1 && SameBoardPair(open, next);

    // Opening the board makes its world interaction unavailable. Retain only the
    // originally compiled click for this same offer while that exact board is open.
    public static bool CanContinueBoardAcceptance(JsonObject? objective, JsonObject open, JsonObject next, JsonObject fresh)
    {
        if (!IsBoardTrip(objective) || !SameBoardPair(open, next)) return false;

        var id = ReadString(objective, "quest_offer_fingerprint");
        var menus = fresh["state"]?["menus"];
        return BoardCommand(open, id) && BoardCommand(next, id) && LiveOffer(fresh, id, accepted: false) &&
            ReadSnapshotField(fresh["state"]?["player"] as JsonObject, "location_id") == "Town" &&
            menus?["active_menu"] is JsonObject active && ReadString(active, "status") == "available" &&
            active["value"] is JsonObject menu && ReadString(menu, "type") == "Billboard" && HasBoolean(menu, "is_open", true) &&
            menus["menu_specific_state"] is JsonObject details && ReadString(details, "status") == "available" &&
            details["value"] is JsonObject board && ReadString(board, "kind") == "billboard" &&
            HasBoolean(board, "daily_quest_board", true) && HasBoolean(board, "accepted_daily_quest", false);
    }
}
