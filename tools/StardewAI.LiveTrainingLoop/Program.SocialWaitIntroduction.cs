using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private sealed record WaitIntroduction(SelectedQueueCandidateLock Contact, JsonObject[] Items,
        EffectiveDecisionArtifactTracker Artifacts, string Goal, string Person, int Start, int LatestContactStart);

    private static bool PendingIntroductions(JsonObject snapshot, string original, string other)
    {
        var quests = snapshot["state"]?["quests"]?["active_quests"];
        if ((string?)quests?["status"] != "available" || quests?["value"] is not JsonArray rows ||
            string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(other) ||
            string.Equals(original, other, StringComparison.OrdinalIgnoreCase)) return false;
        return rows.OfType<JsonObject>().Any(q => ActiveIntroductionNames(q) is { } names &&
            names.Any(n => (string?)n == original) && names.Any(n => (string?)n == other));
    }

    private static JsonArray? ActiveIntroductionNames(JsonObject q) =>
            ReadString(q, "runtime_type") == "SocializeQuest" && (int?)q["quest_type"] == 5 && (bool?)q["completed"] == false &&
            QuestProgressRef.IsActiveLogEntry(ReadString(q, "id"), "SocializeQuest", 5,
                (bool?)q["accepted"], (bool?)q["completed"], (bool?)q["destroy"], (bool?)q["daily_quest"]) &&
            (bool?)q["per_type_fields"]?["available"] == true &&
            q["per_type_fields"]?["who_to_greet"] is JsonArray names &&
            (int?)q["per_type_fields"]?["total_to_greet"] >= names.Count ? names : null;

    private static int? GreetingWaitWindow(LiveTrainingOptions options, JsonObject wait,
        JsonObject objective, JsonObject snapshot, string hash, Func<JsonObject, string, string, bool> sameTask)
    {
        var start = ReadInGameTime(snapshot);
        var original = ReadString(objective, "npc_name");
        var map = (string?)snapshot["state"]?["player"]?["location_id"]?["value"];
        if (objective["wait_introduction"] is not null ||
            !QueueReplanFilter.IsGlobalBaselineTeacher(options) || !options.SkipTraining ||
            !options.UseProductExecutor || !options.RequireExecutorFeedback || options.UseTeacherPreferenceQueue ||
            options.UsePrecompiledQueue || options.UseOwnedSupportingQueueBoundary ||
            !string.IsNullOrWhiteSpace(options.ExecutorOptionId) || HasPriorityStoryEventInterrupt(snapshot) ||
            ReadString(objective, "kind") != "social" || ReadString(objective, "option_id") != "social.talk_npc" ||
            string.IsNullOrWhiteSpace(map) || ReadString(objective, "target_location") != map ||
            ReadString(snapshot, "state_hash") != hash || (string?)wait["normalized_command"]?["state_hash"] != hash ||
            QueueReplanFilter.ReadSocialContinuation(wait) is not { } next ||
            ReadString(next, "option_id") != "social.talk_npc" || ReadString(next, "npc_name") != original ||
            ReadString(next, "target_location") != map ||
            !int.TryParse(ReadString(next, "retry_game_time"), out var clock) || clock != start ||
            !int.TryParse(ReadString(next, "retry_count"), out var retry) || retry <= 0 ||
            (ReadString(objective, "retry_count") != (retry - 1).ToString() &&
                !(retry == 1 && ReadString(objective, "retry_count") == "")) ||
            ReadQueueParameterInt(wait, "budget.candidate_minutes") is not int window || window <= 0 ||
            ReadQueueParameterInt(wait, "wait_ticks") is not int ticks || ticks <= 0 ||
            window != GameClockBudgetPolicy.TicksToGameMinutes(ticks) ||
            !PlannedDispatchFits(wait, start, recovery: false) ||
            snapshot["state"]?["npcs"]?["social_interaction"]?["value"] is not JsonArray people ||
            !people.OfType<JsonObject>().Any(p => ReadString(p, "location_id") == map &&
                sameTask(snapshot, original, ReadString(p, "name"))))
            return null;

        return window;
    }

    private static async Task<WaitIntroduction?> ReviewSocialWaitAsync(
        HttpClient http, LiveTrainingOptions options, JsonObject wait, JsonObject objective,
        JsonObject snapshot, string snapshotPath, string hash, IReadOnlyCollection<JsonObject> suppressed,
        int attemptsLeft, int iteration)
    {
        if (GreetingWaitWindow(options, wait, objective, snapshot, hash, PendingIntroductions) is not int window) return null;
        var start = ReadInGameTime(snapshot);
        var original = ReadString(objective, "npc_name");
        var map = (string?)snapshot["state"]?["player"]?["location_id"]?["value"];
        var free = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, hash, suppressed,
            introductionReview: true);
        if (ReadString(free.Queue, "status") != "pending" || ReadString(free.Queue, "state_hash") != hash) return null;
        var items = ExecutableQueueItems(free.Queue);
        if (items.Length is not (1 or 2) || attemptsLeft < items.Length ||
            items.Length == 2 && ReadString(items[0], "option_id") != "executor.move_to_tile" ||
            ReadString(items[^1], "option_id") != "executor.social_interact" ||
            ReadQueueParameterString(items[^1], "social_action_kind") != "talk" ||
            ReadQueueParameterString(items[^1], "target_location") != map ||
            !QueueReplanFilter.MatchesApproachedContact(items[^1], [items[^1]], snapshot, false) ||
            SelectedQueueDecisionLease.Create(free.Queue, free.Ranking).Candidates is not [var contact] ||
            ReadQueueParameterInt(items[^1], "budget.candidate_minutes") is not int minutes ||
            ReadQueueParameterInt(items[^1], "estimated_minutes") is not int interaction ||
            contact.RankedCandidate["estimated_ticks"]?.GetValue<int>() is not int estimate || estimate <= 0 ||
            minutes < interaction || interaction <= 0 || minutes >= window) return null;
        var person = ReadQueueParameterString(items[^1], "npc_name");
        if (!PendingIntroductions(snapshot, original, person)) return null;

        // Budget the full standalone approach, the native contact estimate, a return
        // along the same route and one ordinary menu close. Never spend the retry itself.
        var walk = minutes - interaction;
        var contactMinutes = Math.Max(interaction, GameClockBudgetPolicy.TicksToGameMinutes(estimate));
        var returnMinutes = walk + 1; // TimeBudgetValidator: native_close_menu_rule.v1
        var total = walk + contactMinutes + returnMinutes;
        if (total >= window ||
            !PlannedDispatchFits(wait, GameClockBudgetPolicy.AddClockMinutes(start, total), recovery: false) ||
            !PlannedDispatchFits(items[0], start, recovery: false)) return null;

        string PathFor(string name) => Path.Combine(options.SnapshotDir, $"wait-introduction-{iteration:D4}-{name}.json");
        free.Ranking["wait_introduction_review"] = new JsonObject
        {
            ["held_objective"] = objective.DeepClone(), ["window_minutes"] = window,
            ["approach_minutes"] = walk, ["contact_minutes"] = contactMinutes,
            ["return_and_close_minutes"] = returnMinutes
        };
        await File.WriteAllTextAsync(PathFor("plan"), free.Plan.ToJsonString(JsonOptions));
        await File.WriteAllTextAsync(PathFor("ranking"), free.Ranking.ToJsonString(JsonOptions));
        await File.WriteAllTextAsync(PathFor("queue"), free.Queue.ToJsonString(JsonOptions));
        var artifacts = new EffectiveDecisionArtifactTracker(PathFor("plan"), PathFor("ranking"), PathFor("queue"), hash, snapshotPath);
        artifacts.SelectCandidate(contact.CandidateId, contact.QueueIndex);
        foreach (var item in items)
        {
            item["runtime_queue_id"] = ReadString(free.Queue, "queue_id");
            item["mechanical_compiled_queue_path"] = PathFor("queue");
            QueueReplanFilter.StampSelectedQueueIdentity(item, contact.CandidateId, contact.QueueIndex);
        }
        return new(contact, items, artifacts, ReadString(free.Queue, "goal_id"), person, start,
            window - contactMinutes - returnMinutes);
    }

    private static async Task<JsonObject?> ConfirmWaitIntroductionAsync(HttpClient http, LiveTrainingOptions options,
        WaitIntroduction review, JsonObject objective, JsonObject before, JsonObject after, string hash,
        IReadOnlyCollection<JsonObject> suppressed, int iteration)
    {
        var now = ReadInGameTime(after);
        var elapsed = GameClockBudgetPolicy.ClockMinutesBetween(review.Start, now);
        if (elapsed < 0 || elapsed >= review.LatestContactStart ||
            HasPriorityStoryEventInterrupt(after) ||
            !PendingIntroductions(after, ReadString(objective, "npc_name"), review.Person) ||
            QueueReplanFilter.ReviewNpcApproach(review.Items[0], review.Items[1], before, after,
                null, alreadyCorrected: true, confirmed: false).Reason != "confirm_contact_at_arrival")
            return null;

        // A newly reachable original contact wins. Do not chase a moving detour.
        var (original, _) = await RefreshLocalContactAsync(http, options, hash, objective, suppressed);
        if (ReadString(original, "kind") != "social_continuation_retry_wait") return null;
        var fresh = await BuildQueueFromSelectedCandidateAsync(http, options, hash, review.Goal, review.Contact);
        if (ReadString(fresh.Queue, "status") != "pending" || ReadString(fresh.Queue, "state_hash") != hash ||
            ExecutableQueueItems(fresh.Queue) is not [var contact] ||
            !QueueReplanFilter.MatchesApproachedContact(review.Items[1], [contact], after, false) ||
            !PlannedDispatchFits(contact, now, recovery: false)) return null;
        var path = Path.Combine(options.SnapshotDir, $"wait-introduction-{iteration:D4}-arrival.json");
        await File.WriteAllTextAsync(path, fresh.Queue.ToJsonString(JsonOptions));
        contact["runtime_queue_id"] = ReadString(fresh.Queue, "queue_id");
        contact["mechanical_compiled_queue_path"] = path;
        QueueReplanFilter.StampSelectedQueueIdentity(contact, review.Contact.CandidateId, review.Contact.QueueIndex);
        return contact;
    }
}
