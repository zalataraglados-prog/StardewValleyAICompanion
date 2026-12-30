using System.Text.Json;
using StardewAI.Contracts.State;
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
            ReadQueueParameterString(trip, "connector_kind") is not ("warp" or "locked_door_warp") ||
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
            string.Equals(person, original, StringComparison.OrdinalIgnoreCase)) return null;

        // The displaced visit must still have a later opening today.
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

        // Once introductions have left the log, a fresh, independently bound
        // greeting can use an already open door. Only release the old wait.
        // An unreadable log or a pending introduction keeps the stricter rule.
        if (OnlyNonIntroductionQuests(quests))
        {
            var id = EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(trip);
            if (arrival >= opens || string.IsNullOrWhiteSpace(id) ||
                destination == ReadQueueParameterString(wait, "continuation.target_location") ||
                resolution["bound_candidate_ids"] is not JsonArray bound ||
                bound.Count(n => (string?)n == id) != 1 ||
                candidates.Where(r => ReadString(r, "candidate_id") == id).Take(2).ToArray() is not [var row] ||
                ReadString(row, "option_id") != "social.talk_npc" || Param(row, "npc_name") != person ||
                (bool?)row["allowed_now"] != true || (bool?)row["allowed_today"] != true ||
                (bool?)row["available"] != true || ReadString(row, "timeline_status") != "ready_now" ||
                row["gate_reasons"] is not JsonArray { Count: 0 } || row["block_reasons"] is not JsonArray { Count: 0 } ||
                (int?)row["tile_x"] != x || (int?)row["tile_y"] != y ||
                !SameEntrance(row)) return null;
            return person;
        }

        if (ReadQueueParameterString(trip, "connector_kind") != "warp" ||
            !quests.OfType<JsonObject>().Any(q => ActiveIntroductionNames(q) is { } names &&
                names.Any(n => (string?)n == person) && !names.Any(n => (string?)n == original))) return null;

        // During introductions require an actual first hop shared with an event.
        return candidates.Any(r => ReadString(r, "option_id") == "quest.advance" && (bool?)r["available"] == true &&
            (bool?)r["allowed_now"] == true && ReadString(r, "timeline_status") == "ready_now" &&
            r["block_reasons"] is JsonArray { Count: 0 } && r["gate_reasons"] is JsonArray { Count: 0 } &&
            Param(r, "quest_next_action") == "trigger_location_event" && Param(r, "quest_target_location") == destination &&
            Param(r, "quest_event_id").Length > 0 && int.TryParse(Param(r, "quest_event_start_time_inclusive"), out var start) &&
            int.TryParse(Param(r, "quest_event_end_time_inclusive"), out var end) && start <= now && end >= arrival &&
            (int?)r["tile_x"] == x && (int?)r["tile_y"] == y &&
            SameEntrance(r)) ? person : null;

        bool SameEntrance(JsonObject row) =>
            new[] { "connector_kind", "expected_target_location", "expected_arrival_tile_x", "expected_arrival_tile_y" }
                .All(key => Param(row, key) is { Length: > 0 } v && v == ReadQueueParameterString(trip, key));
    }

    // Board quests can be active without a native ID. Use the same typed
    // identity as quest progress, solely to rule out pending introductions.
    private static bool OnlyNonIntroductionQuests(JsonArray quests)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in quests)
        {
            if (node is not JsonObject entry ||
                entry["quest_type"] is not JsonValue number || !number.TryGetValue<int>(out var type) || type == 5 ||
                entry["runtime_type"] is not JsonValue name || !name.TryGetValue<string>(out var runtime) ||
                string.IsNullOrWhiteSpace(runtime) || runtime == "SocializeQuest") return false;
            if (entry["id"] is JsonValue native && native.TryGetValue<string>(out var id) &&
                !string.IsNullOrWhiteSpace(id))
            {
                if (!seen.Add(id)) return false;
                continue;
            }
            if (entry["day_quest_accepted"] is null ||
                entry["completed"] is null || entry["destroy"] is null) return false;
            try
            {
                if (entry.Deserialize<QuestProgressRef>() is not { DailyQuest: true, Accepted: true } daily ||
                    QuestLogIdentity.For(daily) is not { } key || !seen.Add(key)) return false;
            }
            catch (JsonException)
            {
                return false;
            }
        }
        return true;
    }
}
