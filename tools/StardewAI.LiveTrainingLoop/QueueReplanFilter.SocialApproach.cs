using System.Globalization;
using System.Text.Json.Nodes;
using StardewAI.Core.Training;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    private enum NpcApproach { None, Stationary, Moved, Unverified }

    internal readonly record struct ContactReview(string? Reason, bool Stop = false, bool AllowCorrection = false);

    private static string? GreetingTarget(JsonObject row) =>
        row["parameters"] is JsonArray parameters
            ? DailyGreeting.Target(ReadString(row, "option_id"), ReadString(row, "kind"), ReadString(row, "candidate_id"),
                parameters.OfType<JsonObject>().Select(p => (ReadString(p, "name"), ReadString(p, "value"))))
            : null;

    internal static bool MatchesGreetingSource(SelectedQueueCandidateLock selected, JsonObject objective)
    {
        var row = selected.RankedCandidate;
        return ReadString(row, "option_id") == selected.OptionId && ReadString(row, "candidate_id") == selected.CandidateId &&
            GreetingTarget(row) == ReadString(objective, "npc_name") &&
            ReadCandidateParameter(row, "quest_candidate_id") == ReadString(objective, "quest_candidate_id") &&
            ReadCandidateParameter(row, "target_location") == ReadString(objective, "target_location");
    }

    private static bool MatchesSuppression(JsonObject row, JsonObject stop)
    {
        if (ReadString(stop, "kind") == DoorGreeting)
            return ReadString(row, "kind") == "route_connector_tile" &&
                GreetingTarget(row) == ReadString(stop, "npc_name") &&
                ReadCandidateParameter(row, "target_location") == ReadString(stop, "target_location");
        if (MatchesContinuation(row, stop)) return true;
        // Only a failed, bound walk is shared across the two owners, never
        // an ordinary release, a completed objective or a paused wait.
        return stop["failed_greeting"] is JsonValue flag && flag.TryGetValue<bool>(out var failed) && failed &&
            ReadString(stop, "failed_contact_map") is { Length: > 0 } map && map == ReadString(stop, "target_location") &&
            (ReadString(stop, "option_id"), ReadString(row, "option_id")) is
                ("social.talk_npc", "quest.advance") or ("quest.advance", "social.talk_npc") &&
            GreetingTarget(row) == ReadString(stop, "npc_name");
    }

    internal static bool IsGreetingApproach(SelectedQueueCandidateLock candidate)
    {
        var objective = candidate.ObjectiveContinuation;
        if (objective is null || ReadString(objective, "option_id") != candidate.OptionId ||
            string.IsNullOrWhiteSpace(ReadString(objective, "npc_name")) ||
            ReadString(objective, "slot_index") != "" || ReadString(objective, "qualified_item_id") != "" ||
            ReadString(objective, "partnership_action_kind") != "") return false;
        return (ReadString(objective, "kind"), candidate.OptionId) switch
        {
            ("social", "social.talk_npc") => true,
            ("quest", "quest.advance") => ReadCandidateParameter(candidate.RankedCandidate, "quest_runtime_type") == "SocializeQuest" &&
                ReadCandidateParameter(candidate.RankedCandidate, "quest_next_action") == "greet_npcs",
            _ => false
        };
    }

    internal static bool AtContactStand(JsonObject move, JsonObject current) =>
        current["state"]?["player"] is JsonObject player &&
        ReadParameter(move, "target_location") == ReadSnapshotField(player, "location_id") &&
        ReadParameter(move, "target_tile_x") == ReadSnapshotField(player, "tile_x") &&
        ReadParameter(move, "target_tile_y") == ReadSnapshotField(player, "tile_y");

    internal static JsonObject? LocalContactObjective(JsonObject contact, string option)
    {
        var quest = option == "quest.advance";
        if (!quest && option is not ("social.talk_npc" or "social.gift_npc" or "social.advance_partnership") ||
            ReadParameter(contact, "npc_name").Length == 0 ||
            quest && ReadParameter(contact, "quest_candidate_id").Length == 0) return null;
        var result = new JsonObject { ["kind"] = quest ? "quest" : "social", ["option_id"] = option };
        foreach (var key in new[] { "npc_name", "target_location", "slot_index", "qualified_item_id", "partnership_action_kind" })
            result[key] = ReadParameter(contact, key);
        if (quest) result["quest_candidate_id"] = ReadParameter(contact, "quest_candidate_id");
        else { result["retry_count"] = ""; result["retry_game_time"] = ""; }
        return result;
    }

    public static bool NeedsMovedNpcApproachRebind(
        JsonObject move, JsonObject? next, JsonObject freshSnapshot) =>
        InspectNpcApproach(move, next, freshSnapshot) == NpcApproach.Moved;

    private static NpcApproach InspectNpcApproach(JsonObject move, JsonObject? next, JsonObject freshSnapshot)
    {
        if (ReadString(move, "option_id") != "executor.move_to_tile" ||
            ReadString(next, "option_id") is not ("executor.social_interact" or "executor.quest_npc_interact"))
            return NpcApproach.None;

        var selectedIndex = ReadAcceptedCandidateIndex(move);
        var candidateId = EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(move);
        if (selectedIndex < 0 || selectedIndex != ReadAcceptedCandidateIndex(next) ||
            string.IsNullOrWhiteSpace(candidateId) ||
            candidateId != EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(next))
            return NpcApproach.None;

        return InspectContact(next!, freshSnapshot);
    }

    internal static ContactReview ReviewNpcApproach(JsonObject move, JsonObject contact, JsonObject before,
        JsonObject after, JsonObject? objective, bool alreadyCorrected, bool confirmed)
    {
        var approach = InspectNpcApproach(move, contact, after);
        if (approach == NpcApproach.None) return default;
        if (approach == NpcApproach.Unverified || SnapshotDayKey(before) != SnapshotDayKey(after))
            return new("npc_approach_unverified", Stop: true);
        if (approach == NpcApproach.Moved && alreadyCorrected)
            return new("npc_approach_changed_again", Stop: true);
        if (!confirmed && ReadParameter(contact, "partnership_action_kind").Length > 0)
            return new("npc_approach_partnership_confirmation_required", Stop: true);

        // A cross-map quest lock may identify several possible NPCs or inventory slots.
        if (objective is not null)
        {
            foreach (var key in new[] { "npc_name", "slot_index", "qualified_item_id", "partnership_action_kind", "quest_candidate_id" })
                if (ReadString(objective, key) is { Length: > 0 } bound && ReadParameter(contact, key) != bound)
                    return new("npc_approach_objective_drifted", Stop: true);
        }

        // Even at the original tile, the NPC's availability, task or supply can
        // change during the walk. Recompile the locked contact on the arrival frame.
        if (!SameContactItem(contact, before, after))
            return new("npc_approach_item_drifted", Stop: true);
        return approach == NpcApproach.Moved
            ? new("npc_moved_before_interaction_dispatch", AllowCorrection: true)
            : new("confirm_contact_at_arrival");
    }

    private static NpcApproach InspectContact(JsonObject next, JsonObject freshSnapshot)
    {
        var kind = ReadParameter(next, "social_action_kind");
        var known = (ReadString(next, "option_id"), kind) switch
        {
            ("executor.quest_npc_interact", "gift" or "report" or "offer_item") =>
                ReadParameter(next, "quest_interaction_kind") == kind && ReadParameter(next, "quest_candidate_id").Length > 0,
            ("executor.social_interact", "talk" or "gift") => true,
            ("executor.social_interact", "bouquet" or "propose_marriage" or "propose_roommate") =>
                ReadParameter(next, "partnership_action_kind") == kind,
            _ => false
        };
        if (!known ||
            !int.TryParse(ReadParameter(next, "npc_tile_x"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
            !int.TryParse(ReadParameter(next, "npc_tile_y"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
            return NpcApproach.Unverified;

        var state = freshSnapshot["state"] as JsonObject;
        var location = ReadSnapshotField(state?["player"] as JsonObject, "location_id");
        var npcName = ReadParameter(next, "npc_name");
        if (string.IsNullOrWhiteSpace(npcName) || string.IsNullOrWhiteSpace(location) ||
            location != ReadParameter(next, "target_location") ||
            state?["npcs"]?["social_interaction"]?["value"] is not JsonArray rows)
            return NpcApproach.Unverified;

        var matches = rows.OfType<JsonObject>().Where(row =>
            ReadString(row, "name") == npcName && ReadString(row, "location_id") == location &&
            row["current_instance_loaded"] is JsonValue loaded && loaded.TryGetValue<bool>(out var isLoaded) && isLoaded)
            .Take(2).ToArray();
        if (matches is not [var npc] || !TryReadInt(npc, "tile_x", out var xNow) || !TryReadInt(npc, "tile_y", out var yNow))
            return NpcApproach.Unverified;

        return x != xNow || y != yNow ? NpcApproach.Moved : NpcApproach.Stationary;
    }

    // A route lock can identify just the quest, and even a local gift ID omits quality.
    // Only geometry may change here; never inherit the selection for another terminal.
    internal static bool MatchesApproachedContact(JsonObject original, JsonObject[] replacement,
        JsonObject after, bool allowCorrection)
    {
        if (replacement.Length is not (1 or 2) ||
            replacement.Length == 2 && (!allowCorrection || ReadString(replacement[0], "option_id") != "executor.move_to_tile"))
            return false;
        var contact = replacement[^1];
        if (ReadString(original, "option_id") != ReadString(contact, "option_id") ||
            InspectContact(contact, after) != NpcApproach.Stationary)
            return false;

        foreach (var key in new[] { "npc_name", "target_location", "social_action_kind", "partnership_action_kind",
                     "slot_index", "qualified_item_id", "item_quality", "item_stack_before", "gift_taste",
                     "quest_interaction_kind", "quest_candidate_id", "quest_family", "quest_id", "quest_key",
                     "quest_runtime_type", "quest_objective_index", "quest_next_action",
                     "quest_expected_current_count", "quest_expected_target_count",
                     "quest_gift_minimum_like_level", "quest_gift_acceptable_context_tag_sets_json" })
            if (ReadParameter(original, key) != ReadParameter(contact, key))
                return false;
        return true;
    }

    private static bool SameContactItem(JsonObject original, JsonObject before, JsonObject after)
    {
        if (ReadParameter(original, "social_action_kind") is "talk" or "report") return true;
        var itemId = ReadParameter(original, "qualified_item_id");
        if (!int.TryParse(ReadParameter(original, "slot_index"), out var slot) || slot < 0 ||
            !int.TryParse(ReadParameter(original, "item_stack_before"), out var stack) || stack <= 0 ||
            string.IsNullOrEmpty(itemId))
            return false;

        // Partnership and quest deliveries may not carry item_quality on the command.
        int? Quality(JsonObject snapshot)
        {
            var field = snapshot["state"]?["player"]?["inventory"] as JsonObject;
            if (ReadString(field, "status") != "available" || field?["value"] is not JsonArray inventory)
                return null;
            var rows = inventory.OfType<JsonObject>()
                .Where(i => TryReadInt(i, "slot_index", out var index) && index == slot).Take(2).ToArray();
            return rows is [var item] && ReadString(item, "qualified_item_id") == itemId &&
                TryReadInt(item, "stack", out var count) && count == stack &&
                TryReadInt(item, "quality", out var quality) && quality >= 0 ? quality : null;
        }

        var quoted = ReadParameter(original, "item_quality");
        return Quality(before) is int bound && Quality(after) == bound &&
            (quoted.Length == 0 || quoted == bound.ToString(CultureInfo.InvariantCulture));
    }
}
