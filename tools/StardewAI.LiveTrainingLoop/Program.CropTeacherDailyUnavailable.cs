using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static CropTeacherDailySelection? ReleaseUnavailableCropTeacherSelection(CropTeacherDailySelection selection,
        SelectedQueueCandidateLock candidate, JsonObject evidence, JsonObject queue)
    {
        if (selection.OwnedCandidateIds.Contains(candidate.CandidateId) || ReadString(queue, "status") == "pending" ||
            ExecutableQueueItems(queue).Length != 0) return null;
        return SuppressUnavailableSelection(selection, candidate, evidence, evidence["selected_candidate_filter"]);
    }

    private static CropTeacherDailySelection? ReleaseBlockedManagedRoute(LiveTrainingOptions options,
        CropTeacherDailySelection selection, SelectedQueueCandidateLock candidate, JsonObject evidence,
        JsonObject plan, JsonObject queue)
    {
        var id = candidate.CandidateId;
        var state = ReadString(evidence, "state_hash");
        if (!options.UseManagedCropTeacher || !options.UseDailyPlan || !QueueReplanFilter.IsGlobalBaselineTeacher(options) ||
            selection.OwnedCandidateIds.Contains(id) || selection.CompletedForeignCandidateIds.Contains(id) ||
            selection.ReleasedRouteCandidateIds.Contains(id) || selection.ContactArrivals.ContainsKey(id) ||
            !selection.ForeignObjectiveContinuations.TryGetValue(id, out var accepted) ||
            !JsonNode.DeepEquals(accepted, candidate.ObjectiveContinuation) || !JsonNode.DeepEquals(accepted, evidence["objective"]) ||
            evidence["blocked_route_candidates"] is not JsonArray { Count: 1 } routes ||
            routes[0] is not JsonObject route || ReadString(route, "kind") != "route_connector_tile" ||
            !IsPinnedEmptyDailyCompile(state, plan, queue) ||
            !JsonNode.DeepEquals(plan["candidate_audit"], queue["candidate_audit"]) ||
            queue["candidate_audit"] is not JsonArray { Count: 1 } audit ||
            audit[0] is not JsonObject row || ReadString(row, "kind") != "route_connector_tile" ||
            !QueueReplanFilter.MatchesTimeBlockedCompile(accepted, queue, state, routes, 1))
            return null;

        // The live calendar may make a later trip legal. Skip this original
        // choice on refresh, without claiming completion or a day-long veto.
        evidence["joint_candidate_disposition"] = "route_window_released";
        evidence["selected_candidate_completed"] = false;
        evidence["shared_source_return_required"] = false;
        return selection with
        {
            ReleasedRouteCandidateIds = new HashSet<string>(selection.ReleasedRouteCandidateIds, StringComparer.Ordinal) { id }
        };
    }

    private static CropTeacherDailySelection? SuppressUnavailableSelection(CropTeacherDailySelection selection,
        SelectedQueueCandidateLock candidate, JsonObject evidence, JsonNode? filter)
    {
        // Adapt only the refresh metadata view to the old loop's release contract.
        // Actual availability, compiled queue, original choice and completion are untouched.
        var ranking = new JsonObject { ["objective_continuation_filter"] = filter?.DeepClone() };
        if (!QueueReplanFilter.ShouldReleaseUnavailableContinuation(candidate.ObjectiveContinuation, ranking)) return null;
        var suppressed = selection.SuppressedForeignContinuations.Select(row => row.DeepClone().AsObject()).ToList();
        if (!QueueReplanFilter.AddSuppressedContinuation(suppressed, candidate.ObjectiveContinuation)) return null;
        evidence["joint_candidate_disposition"] = "unavailable_until_day_change";
        evidence["selected_candidate_completed"] = false;
        evidence["shared_source_return_required"] = false;
        evidence["native_dispatch_performed"] = false;
        return selection with { SuppressedForeignContinuations = suppressed };
    }
}
