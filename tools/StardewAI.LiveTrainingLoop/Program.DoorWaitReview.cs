using System.Text.Json.Nodes;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    // Only re-open an autonomous, ordinary greeting after reaching a closed door.
    // The query does not take ownership of the proposed trip or credit either task.
    private static async Task<string?> ReviewDoorWaitAsync(HttpClient http, LiveTrainingOptions options,
        JsonObject snapshot, JsonObject objective, JsonObject wait, IReadOnlyCollection<JsonObject> suppressed)
    {
        if (!QueueReplanFilter.IsGlobalBaselineTeacher(options) || !options.SkipTraining ||
            !options.UseProductExecutor || !options.RequireExecutorFeedback ||
            !string.IsNullOrWhiteSpace(options.ExecutorOptionId) || HasPriorityStoryEventInterrupt(snapshot) ||
            ReadString(objective, "option_id") != "social.talk_npc" || objective["wait_introduction"] is not null ||
            ReadQueueParameterString(wait, "continuation.npc_name") != ReadString(objective, "npc_name") ||
            ReadQueueParameterString(wait, "continuation.target_location") != ReadString(objective, "target_location") ||
            ReadQueueParameterInt(wait, "route_wait_until_time") is not int opens || opens <= ReadInGameTime(snapshot) ||
            !PlannedDispatchFits(wait, ReadInGameTime(snapshot), recovery: false)) return null;

        var fresh = await BuildQueueFromDailyPlanExcludingDirectionsAsync(
            http, options, ReadString(snapshot, "state_hash"), suppressed, doorWaitReview: true);
        return DoorWaitAlternative(snapshot, wait, fresh.Ranking, fresh.Queue);
    }

    private static string? DoorWaitAlternative(JsonObject snapshot, JsonObject wait, JsonObject ranking, JsonObject queue)
    {
        var hash = ReadString(snapshot, "state_hash");
        var now = ReadInGameTime(snapshot);
        var original = ReadQueueParameterString(wait, "continuation.npc_name");
        if (string.IsNullOrWhiteSpace(hash) || ReadString(queue, "state_hash") != hash ||
            ReadString(wait, "option_id") != "executor.wait_ticks" ||
            (string?)wait["normalized_command"]?["state_hash"] != hash ||
            ReadQueueParameterInt(wait, "route_wait_until_time") is not int opens ||
            ReadQueueParameterString(wait, "continuation.option_id") != "social.talk_npc" ||
            ReadString(queue, "status") != "pending" || ReadString(queue, "goal_id") != "goal.social.raise_friendships" ||
            ExecutableQueueItems(queue) is not [var trip] || ReadString(trip, "option_id") != "executor.traverse_connector" ||
            (string?)trip["normalized_command"]?["state_hash"] != hash ||
            ReadQueueParameterInt(trip, "target_tile_x") is not int x ||
            ReadQueueParameterInt(trip, "target_tile_y") is not int y ||
            ReadQueueParameterString(trip, "connector_kind") != "warp" ||
            ReadQueueParameterString(trip, "continuation.option_id") != "social.talk_npc" ||
            !PlannedDispatchFits(trip, now, recovery: false) ||
            ReadQueueParameterInt(trip, "budget.candidate_minutes") is not int minutes || minutes <= 0 ||
            ranking["ranked_event_candidates"] is not JsonArray rows ||
            ranking["goal_resolution"] is not JsonObject resolution ||
            ReadString(resolution, "source_state_hash") != hash || ReadString(resolution, "direction_id") != "raise_friendships" ||
            snapshot["state"]?["quests"]?["active_quests"] is not JsonObject log ||
            ReadString(log, "status") != "available" || log["value"] is not JsonArray quests)
            return null;

        var person = ReadQueueParameterString(trip, "continuation.npc_name");
        var destination = ReadQueueParameterString(trip, "expected_target_location");
        var arrival = GameClockBudgetPolicy.AddClockMinutes(now, minutes);
        if (arrival > opens || string.IsNullOrWhiteSpace(person) || string.IsNullOrWhiteSpace(original) ||
            string.IsNullOrWhiteSpace(destination) || destination != ReadQueueParameterString(trip, "continuation.target_location") ||
            !quests.OfType<JsonObject>().Any(q => ActiveIntroductionNames(q) is { } names &&
                names.Any(n => (string?)n == person) && !names.Any(n => (string?)n == original))) return null;

        // Require an actual first hop shared with a currently available event quest,
        // and a still-open later opportunity for the displaced visit.
        static string Param(JsonObject row, string key) =>
            row["parameters"] is JsonArray ps && ps.OfType<JsonObject>().Where(p => ReadString(p, "name") == key)
                .Take(2).ToArray() is [var p] ? ReadString(p, "value") : "";
        var candidates = rows.OfType<JsonObject>().Where(r => ReadString(r, "kind") == "route_connector_tile" &&
            ReadString(r, "location_id") == ReadQueueParameterString(trip, "target_location")).ToArray();
        if (!candidates.Any(r => ReadString(r, "option_id") == "social.talk_npc" &&
            Param(r, "npc_name") == original && Param(r, "expected_target_location") == ReadQueueParameterString(wait, "continuation.target_location") &&
            ReadString(r, "timeline_status") == "deferred" && (bool?)r["allowed_today"] == true &&
            (int?)r["next_open_time"] == opens && (int?)r["closes_at"] > opens &&
            r["block_reasons"] is JsonArray { Count: 1 } block && (string?)block[0] == "connector_gate_closed"))
            return null;

        return candidates.Any(r => ReadString(r, "option_id") == "quest.advance" && (bool?)r["available"] == true &&
            (bool?)r["allowed_now"] == true && ReadString(r, "timeline_status") == "ready_now" &&
            r["block_reasons"] is JsonArray { Count: 0 } && r["gate_reasons"] is JsonArray { Count: 0 } &&
            Param(r, "quest_next_action") == "trigger_location_event" && Param(r, "quest_target_location") == destination &&
            Param(r, "quest_event_id").Length > 0 && int.TryParse(Param(r, "quest_event_start_time_inclusive"), out var start) &&
            int.TryParse(Param(r, "quest_event_end_time_inclusive"), out var end) && start <= now && end >= arrival &&
            (int?)r["tile_x"] == x && (int?)r["tile_y"] == y &&
            new[] { "connector_kind", "expected_target_location", "expected_arrival_tile_x", "expected_arrival_tile_y" }
                .All(key => Param(r, key) is { Length: > 0 } v && v == ReadQueueParameterString(trip, key)))
            ? person : null;
    }
}
