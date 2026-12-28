using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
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

    private static CropTeacherDailySelection? ReleaseBlockedManagedRoute(LiveTrainingOptions options, CropTeacherManagedSeedOwner? owner,
        CropTeacherDailySelection selection, SelectedQueueCandidateLock candidate, JsonObject evidence,
        JsonObject plan, JsonObject queue)
    {
        var id = candidate.CandidateId;
        var state = ReadString(evidence, "state_hash");
        var ownerAdvanced = owner is not null && selection.DecisionReference is not null &&
            !string.IsNullOrWhiteSpace(selection.SourceSnapshotPath) &&
            !SameSharedPath(selection.SourceSnapshotPath, owner.CurrentSnapshotPath);
        if (!options.UseManagedCropTeacher || !options.UseDailyPlan || !QueueReplanFilter.IsGlobalBaselineTeacher(options) ||
            selection.OwnedCandidateIds.Contains(id) || selection.CompletedForeignCandidateIds.Contains(id) ||
            selection.ReleasedRouteCandidateIds.Contains(id) || selection.ContactArrivals.ContainsKey(id) ||
            !JsonNode.DeepEquals(candidate.ObjectiveContinuation, evidence["objective"]) ||
            !QueueReplanFilter.MatchesBlockedManagedRoute(selection.Lease.CandidateAt(candidate.QueueIndex),
                selection.ForeignObjectiveContinuations, ownerAdvanced, state, evidence, plan, queue))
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
        var stop = candidate.ObjectiveContinuation;
        if (filter is JsonObject arrival && ReferenceEquals(filter, evidence["contact_arrival_filter"]) &&
            ReadString(arrival, "reason") is "npc_approach_unverified" or "npc_approach_changed_again" &&
            QueueReplanFilter.IsGreetingApproach(candidate) && stop is not null &&
            !string.IsNullOrWhiteSpace(ReadString(stop, "target_location")))
        {
            stop = stop.DeepClone().AsObject();
            stop["failed_contact_map"] = ReadString(stop, "target_location");
            if (QueueReplanFilter.MatchesGreetingSource(candidate, stop))
                stop["failed_greeting"] = true;
        }
        if (!QueueReplanFilter.AddSuppressedContinuation(suppressed, stop)) return null;
        evidence["joint_candidate_disposition"] = stop?["failed_contact_map"] is null
            ? "unavailable_until_day_change" : "unavailable_until_settled_elsewhere_or_day_change";
        evidence["selected_candidate_completed"] = false;
        evidence["shared_source_return_required"] = false;
        evidence["native_dispatch_performed"] = false;
        return selection with { SuppressedForeignContinuations = suppressed };
    }

    // The original decision already pins its ranking by hash. Keep only the
    // failed walks there, not temporary exclusions used to review a wait.
    private static void RecordFailedGreetings(JsonObject ranking, IReadOnlyCollection<JsonObject> suppressed)
    {
        var failures = suppressed.Where(row => row["failed_greeting"]?.GetValue<bool>() == true)
            .Select(row => row.DeepClone()).ToArray();
        if (failures.Length > 0) ranking["managed_failed_greetings"] = new JsonArray(failures);
    }

    // Only a new decision can reconsider a failed walk. Leave the old lease,
    // completed interactions and the ordinary same-day exclusions untouched.
    private static IReadOnlyCollection<JsonObject> FreshManagedSuppressions(SnapshotEnvelope snapshot,
        IReadOnlyCollection<JsonObject> previous)
    {
        if (!previous.Any(row => row["failed_contact_map"] is not null) ||
            !snapshot.State.TryGetValue("npcs", out var npcs) || npcs.ValueKind != JsonValueKind.Object ||
            !npcs.TryGetProperty("social_interaction", out var field) || field.ValueKind != JsonValueKind.Object ||
            !field.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
            !FieldEnvelopeValidator.IsReadableStatus(status.GetString()!) ||
            !field.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return previous;
        return previous.Where(row => !SettledElsewhere(row)).ToArray();

        bool SettledElsewhere(JsonObject row)
        {
            var map = ReadString(row, "failed_contact_map");
            var name = ReadString(row, "npc_name");
            if (string.IsNullOrWhiteSpace(map) || map != ReadString(row, "target_location") ||
                string.IsNullOrWhiteSpace(name)) return false;
            var found = rows.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object &&
                n.TryGetProperty("name", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == name)
                .Take(2).ToArray();
            if (found is not [var npc]) return false;
            bool Flag(string key, bool value) => npc.TryGetProperty(key, out var v) &&
                v.ValueKind == (value ? JsonValueKind.True : JsonValueKind.False);
            bool Tile(string key) => npc.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
                v.TryGetInt32(out var tile) && tile >= 0;
            return npc.TryGetProperty("location_id", out var at) && at.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(at.GetString()) && at.GetString() != map && Tile("tile_x") && Tile("tile_y") &&
                Flag("current_instance_loaded", true) && Flag("can_socialize_complete", true) && Flag("can_socialize", true) &&
                Flag("has_controller", false) && Flag("is_busy", false) && Flag("is_invisible", false) &&
                Flag("is_sleeping", false) && Flag("talked_to_today", false);
        }
    }
}
