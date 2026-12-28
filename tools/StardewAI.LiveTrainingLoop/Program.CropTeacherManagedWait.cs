using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<CropTeacherDailySelection?> ReviewManagedWaitAsync(HttpClient http,
        LiveTrainingOptions options, int iteration, CropTeacherManagedSeedOwner owner, SnapshotEnvelope snapshot,
        CropTeacherDailySelection selection, SelectedQueueCandidateLock candidate, JsonObject queue)
    {
        if (await BuildManagedGreetingAsync(http, options, snapshot, selection, candidate, queue)
                .ConfigureAwait(false) is not { } review) return null;

        // A proposed wait is not a receipt. Only a continuation recovered from the
        // owner's accepted history can yield to a separate single-contact decision.
        var retained = await RestoreCropTeacherDailySelectionAsync(owner, selection.TotalDay, null).ConfigureAwait(false);
        if (retained?.DecisionReference != review.Resume.Decision ||
            retained.ReviewedWait == review.Resume || retained.ContactArrivals.ContainsKey(candidate.CandidateId) ||
            !retained.ForeignObjectiveContinuations.TryGetValue(candidate.CandidateId, out var accepted) ||
            !JsonNode.DeepEquals(accepted, candidate.ObjectiveContinuation))
            throw new InvalidDataException("Managed greeting lost its accepted waiting objective.");

        var prefix = Path.Combine(options.SnapshotDir, $"crop-joint-daily-{iteration:D4}-greeting");
        var plan = prefix + "-plan.json";
        var ranking = prefix + "-ranking.json";
        RecordFailedGreetings(review.Ranking, selection.SuppressedForeignContinuations);
        await WritePortfolioJournalFileAsync(plan, review.Plan.ToJsonString(JsonOptions)).ConfigureAwait(false);
        await WritePortfolioJournalFileAsync(ranking, review.Ranking.ToJsonString(JsonOptions)).ConfigureAwait(false);
        var source = owner.CurrentSnapshotPath;
        return new CropTeacherDailySelection(selection.TotalDay, selection.GoalId, review.Lease,
            new HashSet<string>(StringComparer.Ordinal), plan, ranking)
        {
            SourceSnapshotPath = source,
            DecisionReference = await owner.SaveDailyDecisionAsync(iteration, source, plan, ranking, []).ConfigureAwait(false),
            PausedSelection = selection with { ReviewedWait = review.Resume },
            SuppressedForeignContinuations = selection.SuppressedForeignContinuations
        };
    }

    private static async Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease,
        ManagedWaitResume Resume)?> BuildManagedGreetingAsync(HttpClient http, LiveTrainingOptions options,
        SnapshotEnvelope snapshot, CropTeacherDailySelection selection, SelectedQueueCandidateLock candidate, JsonObject queue)
    {
        if (!options.UseManagedCropTeacher || !options.UseDailyPlan || options.DailyPlanExplicitConfirmationGranted ||
            selection.GoalId != "goal.social.raise_friendships" || selection.PausedSelection is not null ||
            selection.DecisionReference is not { } reference || !candidate.BoundToSourceGoal ||
            candidate.OptionId != "social.talk_npc" || selection.ContactArrivals.ContainsKey(candidate.CandidateId) ||
            candidate.ObjectiveContinuation is not { } objective ||
            !selection.ForeignObjectiveContinuations.TryGetValue(candidate.CandidateId, out var prior) ||
            !JsonNode.DeepEquals(prior, objective) || !int.TryParse(ReadString(prior, "retry_count"), out var retries) ||
            retries <= 0 || !int.TryParse(ReadString(prior, "retry_game_time"), out var last) ||
            ReadString(queue, "status") != "pending" || ReadString(queue, "state_hash") != snapshot.StateHash ||
            ExecutableQueueItems(queue) is not [var wait] || ReadString(wait, "option_id") != "executor.wait_ticks")
            return null;
        var resume = new ManagedWaitResume(reference, candidate.CandidateId, ReadString(prior, "retry_count"));
        var current = JsonSerializer.SerializeToNode(snapshot, JsonOptions)!.AsObject();
        if (selection.ReviewedWait == resume || last >= ReadInGameTime(current) ||
            GreetingWaitWindow(options, wait, prior, current, snapshot.StateHash, SameManagedGreetingTask) is null) return null;

        // Reprice one independent primary with the normal calendar and return
        // reserve. No prior or future wait contributes minutes to this plan.
        var built = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, snapshot.StateHash,
            selection.SuppressedForeignContinuations.Append(prior).ToArray(),
            introductionReview: true, managedCloseReview: true).ConfigureAwait(false);
        if (built.Response["action_queue"] is not null || ReadString(built.Plan, "state_hash") != snapshot.StateHash ||
            ReadString(built.Plan, "goal_id") != selection.GoalId ||
            built.Plan["steps"] is not JsonArray { Count: > 0 } ||
            !FriendshipResolution(built.Ranking, snapshot.StateHash)) return null;
        var plan = built.Plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!;
        var lease = SelectedQueueDecisionLease.CreateFromPlan(plan, built.Ranking);
        if (lease.Candidates is not [{ OptionId: "social.talk_npc", BoundToSourceGoal: true }] ||
            plan.Steps is not ([{ Kind: "social_interact" }] or [{ Kind: "move_to_tile" }, { Kind: "social_interact" }]))
            return null;
        var other = plan.Steps[^1].Parameters.FirstOrDefault(p => p.Name == "npc_name")?.Value ?? "";
        var original = ReadString(prior, "npc_name");
        if (plan.Steps[^1].Parameters.FirstOrDefault(p => p.Name == "target_location")?.Value != ReadString(prior, "target_location") ||
            !SameManagedGreetingTask(current, original, other) ||
            !OriginalFriendshipTargets(selection, reference, candidate.CandidateId, other)) return null;
        built.Ranking["managed_wait_resume"] = JsonSerializer.SerializeToNode(resume, JsonOptions);
        return (built.Plan, built.Ranking, lease, resume);
    }

    // Introductions keep their original priority. A pair of known villagers
    // can instead advance the same daily friendship goal without quest credit.
    private static bool SameManagedGreetingTask(JsonObject snapshot, string original, string other)
    {
        if (PendingIntroductions(snapshot, original, other)) return true;
        var quests = snapshot["state"]?["quests"]?["active_quests"];
        var friends = snapshot["state"]?["npcs"]?["friendships"];
        if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(other) ||
            string.Equals(original, other, StringComparison.OrdinalIgnoreCase) ||
            (string?)quests?["status"] != "available" || quests?["value"] is not JsonArray rows ||
            (string?)friends?["status"] != "available" || friends?["value"] is not JsonArray list) return false;
        foreach (var quest in rows.OfType<JsonObject>().Where(q => ReadString(q, "runtime_type") == "SocializeQuest"))
            if (ActiveIntroductionNames(quest) is not { } names ||
                names.Any(n => (string?)n == original || (string?)n == other)) return false;

        bool Untalked(string name) => list.OfType<JsonObject>().Where(f => ReadString(f, "npc_name") == name)
            .Take(2).ToArray() is [var person] && (bool?)person["talked_to_today"] == false;
        return Untalked(original) && Untalked(other);
    }

    private static bool FriendshipResolution(JsonObject ranking, string stateHash) =>
        ranking["goal_resolution"] is JsonObject goal && ReadString(goal, "source_state_hash") == stateHash &&
        ReadString(goal, "status") == "resolved" && ReadString(goal, "effective_goal_id") == "goal.social.raise_friendships";

    private static bool OriginalFriendshipTargets(CropTeacherDailySelection selection,
        CropTeacherDailyDecisionReference reference, string originalId, string other)
    {
        var record = new CropSeedRuntimeArtifacts(new Dictionary<string, string> { [reference.Path] = reference.Sha256 });
        var metadata = record.Read<JsonObject>(reference.Path);
        var inputs = new CropSeedRuntimeArtifacts(metadata["input_artifact_hashes"]!.Deserialize<Dictionary<string, string>>(JsonOptions)!);
        if (!SameSharedPath(selection.PlanPath, ReadString(metadata, "decision_plan_path")) ||
            !SameSharedPath(selection.RankingPath, ReadString(metadata, "decision_ranking_path")) ||
            !inputs.Hashes.ContainsKey(Path.GetFullPath(selection.PlanPath)) ||
            !inputs.Hashes.ContainsKey(Path.GetFullPath(selection.RankingPath)))
            throw new InvalidDataException("Managed waiting decision lost its original plan or ranking.");
        var plan = inputs.Read<SmallModelPlanEnvelope>(selection.PlanPath);
        var ranking = inputs.Read<JsonObject>(selection.RankingPath);
        return plan.GoalId == selection.GoalId && FriendshipResolution(ranking, plan.StateHash) &&
            plan.PrimaryCandidateIds is { } primary &&
            primary.Contains(originalId) &&
            ranking["ranked_event_candidates"] is JsonArray ranked && ranked.OfType<JsonObject>().Any(row =>
                ReadString(row, "option_id") == "social.talk_npc" && primary.Contains(ReadString(row, "candidate_id")) &&
                row["parameters"] is JsonArray parameters && parameters.OfType<JsonObject>().Any(p =>
                    ReadString(p, "name") == "npc_name" && ReadString(p, "value") == other));
    }

    private static CropTeacherDailySelection ResumeAfterManagedGreeting(CropTeacherDailySelection selection)
    {
        if (selection.PausedSelection is not { ReviewedWait: { } resume } paused) return selection;
        var contact = selection.Lease.Candidates.Single();
        // Restore only the old cursor. A completion or a failed approach belongs
        // to the intervening choice, never to the person we were waiting for.
        if (!paused.ForeignObjectiveContinuations.TryGetValue(resume.CandidateId, out var held) ||
            ReadString(held, "retry_count") != resume.RetryCount ||
            selection.CompletedForeignCandidateIds.Contains(contact.CandidateId)) return paused;
        return QueueReplanFilter.FilterSuppressedContinuations(new JsonArray(contact.RankedCandidate.DeepClone()),
            selection.SuppressedForeignContinuations).Count == 0
            ? paused with { SuppressedForeignContinuations = selection.SuppressedForeignContinuations }
            : selection;
    }
}
