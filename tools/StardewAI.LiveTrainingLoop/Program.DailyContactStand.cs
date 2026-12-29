using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private sealed record DailyContactWalk(JsonObject Move, string Leg);

    // The original plan still describes live contact. Only its first ordinary
    // walk may be replaced, and only by a separately compiled, cheaper walk.
    private static async Task<DailyContactWalk?> ReviewDailyContactWalkAsync(
        HttpClient http, LiveTrainingOptions options, int iteration, JsonObject current,
        string stateHash, string planPath, SelectedQueueCandidateLock selected, JsonObject[] items)
    {
        if (!QueueReplanFilter.IsGlobalBaselineTeacher(options) || !options.UseDailyPlan ||
            options.UseTeacherPreferenceQueue || options.UsePrecompiledQueue || options.UseOwnedSupportingQueueBoundary ||
            !string.IsNullOrWhiteSpace(options.ExecutorOptionId) || selected.QueueIndex != 0 ||
            selected.OptionId != "social.talk_npc" || selected.ObjectiveContinuation is not null ||
            ReadString(selected.RankedCandidate, "kind") != "social_talk_current" ||
            items is not [var move, var contact, ..] || ReadString(move, "option_id") != "executor.move_to_tile" ||
            ReadString(contact, "option_id") != "executor.social_interact" ||
            ReadQueueParameterString(contact, "social_action_kind") != "talk" ||
            ReadString(current, "state_hash") != stateHash ||
            QueueReplanFilter.AtContactStand(move, current) ||
            QueueReplanFilter.LocalContactObjective(contact, selected.OptionId) is not { } objective ||
            !QueueReplanFilter.MatchesGreetingSource(selected, objective) ||
            current["state"]?["npcs"]?["social_interaction"]?["value"] is not JsonArray people ||
            !people.OfType<JsonObject>().Any(row => ReadString(row, "name") == ReadString(objective, "npc_name") &&
                row["has_controller"] is JsonValue c && c.TryGetValue<bool>(out var walking) && walking) ||
            QueueReplanFilter.ReviewNpcApproach(move, contact, current, current, objective, false,
                options.DailyPlanExplicitConfirmationGranted) is not { Reason: "confirm_contact_at_arrival", Stop: false })
            return null;

        var snapshot = current.Deserialize<SnapshotEnvelope>(JsonOptions)!;
        if (ScheduledTalkApproach(snapshot, selected, objective, move, contact, allowFirstDeparture: true)
                is not { } stand) return null;
        if (!SnapshotHash.MatchesStateHash(snapshot.State, stateHash))
            throw new InvalidDataException("Changed observation for a scheduled walk.");

        var plan = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        if (ReadString(plan, "state_hash") != stateHash ||
            plan["steps"] is not JsonArray { Count: >= 2 } steps ||
            steps[0] is not JsonObject step || ReadString(step, "kind") != "move_to_tile" ||
            ReadString(step, "step_id") != ReadString(move, "source_action_id") ||
            ReadString(steps[1] as JsonObject, "step_id") != ReadString(contact, "source_action_id") ||
            ReadString(step, "target_location") != ReadString(objective, "target_location") ||
            (int?)step["target_tile_x"] != ReadQueueParameterInt(move, "target_tile_x") ||
            (int?)step["target_tile_y"] != ReadQueueParameterInt(move, "target_tile_y"))
            return null;

        while (steps.Count > 1) steps.RemoveAt(steps.Count - 1);
        BindScheduledStand(step, stand);
        var queue = await CompileManagedContactStepAsync(http, options, snapshot, plan, step, move, objective, current);
        var staged = ExecutableQueueItems(queue).Single();
        VerifyScheduledStand(staged, stand, objective);
        if (EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(staged) != selected.CandidateId ||
            QueueReplanFilter.ReadAcceptedCandidateIndex(staged) != selected.QueueIndex)
            throw new InvalidDataException("Scheduled walk changed the selected stand or contact.");
        var prefix = Path.Combine(options.SnapshotDir, $"scheduled-walk-{iteration:D4}");
        await WritePortfolioJournalFileAsync(prefix + "-plan.json", plan.ToJsonString(JsonOptions));
        await WritePortfolioJournalFileAsync(prefix + "-queue.json", queue.ToJsonString(JsonOptions));
        staged["runtime_queue_id"] = ReadString(queue, "queue_id");
        staged["mechanical_compiled_queue_path"] = prefix + "-queue.json";
        QueueReplanFilter.StampSelectedQueueIdentity(staged, selected.CandidateId, selected.QueueIndex);
        return new(staged, stand.Leg);
    }
}
