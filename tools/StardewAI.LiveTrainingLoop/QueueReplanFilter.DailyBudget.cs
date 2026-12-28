using System.Text.Json.Nodes;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    public static bool ShouldReleaseTimeBlockedRouteContinuation(
        JsonObject? continuation, JsonObject? ranking, JsonObject queue)
    {
        if (continuation is null ||
            ranking?["objective_continuation_filter"] is not JsonObject filter ||
            filter["active"] is not JsonValue active || !active.TryGetValue<bool>(out var isActive) || !isActive ||
            !JsonNode.DeepEquals(filter["objective"], continuation) ||
            ranking["candidate_id_filter"] is not JsonObject candidateFilter ||
            !TryReadInt(candidateFilter, "selected_candidate_count", out var count) ||
            ranking["goal_resolution"] is not JsonObject resolution ||
            ranking["ranked_event_candidates"] is not JsonArray rankedCandidates)
        {
            return false;
        }

        return MatchesTimeBlockedCompile(continuation, queue, ReadString(resolution, "source_state_hash"),
            rankedCandidates, count, ReadString(filter, "local_candidate_id"));
    }

    internal static bool MatchesBlockedManagedRoute(SelectedQueueCandidateLock selected,
        IReadOnlyDictionary<string, JsonObject> continuations, bool ownerAdvanced, string state,
        JsonObject evidence, JsonObject plan, JsonObject queue)
    {
        if (ReadString(evidence, "selected_candidate_id") != selected.CandidateId ||
            ReadString(evidence, "selected_option_id") != selected.OptionId ||
            !TryReadInt(evidence, "selected_queue_index", out var index) || index != selected.QueueIndex)
            return false;

        // Another item can consume the travel window before the first connector.
        // Only a later, already leased trip can use its original typed objective.
        // A trip in progress must still match the accepted cursor, never a fallback.
        if (!continuations.TryGetValue(selected.CandidateId, out var objective))
        {
            if (!ownerAdvanced || index <= 0 || ReadString(selected.RankedCandidate, "kind") != "route_connector_tile" ||
                evidence["availability"] is not JsonObject availability || ReadString(availability, "state_hash") != state ||
                !TryReadInt(evidence, "selected_candidate_count", out var count) || count != 1 ||
                selected.ObjectiveContinuation is not { } planned || !MatchesContinuation(selected.RankedCandidate, planned))
                return false;
            objective = planned;
        }
        return JsonNode.DeepEquals(objective, evidence["objective"]) && ReadString(evidence, "state_hash") == state &&
            evidence["blocked_route_candidates"] is JsonArray { Count: 1 } routes &&
            routes[0] is JsonObject route && ReadString(route, "kind") == "route_connector_tile" &&
            ReadString(plan, "state_hash") == state && plan["steps"] is JsonArray { Count: 0 } &&
            JsonNode.DeepEquals(plan["candidate_audit"], queue["candidate_audit"]) &&
            queue["candidate_audit"] is JsonArray { Count: 1 } audit &&
            audit[0] is JsonObject row && ReadString(row, "kind") == "route_connector_tile" &&
            MatchesTimeBlockedCompile(objective, queue, state, routes, 1);
    }

    internal static bool MatchesTimeBlockedCompile(JsonObject continuation, JsonObject queue,
        string stateHash, JsonArray rankedCandidates, int count, string? localId = null)
    {
        if (string.IsNullOrWhiteSpace(stateHash) || stateHash != ReadString(queue, "state_hash") ||
            ReadString(queue, "status") != "blocked" ||
            queue["items"] is not JsonArray { Count: 0 } ||
            !ContainsOnlyReason(queue["compiler_diagnostics"], "empty_action_list") ||
            queue["candidate_audit"] is not JsonArray { Count: > 0 } audit ||
            count != audit.Count)
            return false;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Ordinary terminal actions aren't travel. Only the single explicitly rebound
        // social objective can also exhaust its local approach or retry budget.
        return audit.All(node =>
        {
            if (node is not JsonObject item || !IsExclusiveTimeBudgetSkip(item) &&
                !(ReadString(item, "decision") == "skipped" &&
                    (ContainsOnlyReason(item["reasons"], "planned_return_unverified") ||
                     ContainsOnlyReason(item["reasons"], "aggregate_route_gate_window_missed") ||
                     ContainsOnlyReason(item["reasons"], "projected_social_schedule_conflict"))))
                return false;
            var id = ReadString(item, "candidate_id");
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                return false;
            var matches = rankedCandidates.OfType<JsonObject>()
                .Where(candidate => ReadString(candidate, "candidate_id") == id).ToArray();
            if (matches is not [var candidate] || !MatchesContinuation(candidate, continuation))
                return false;
            var kind = ReadString(candidate, "kind");
            if (kind != "route_connector_tile")
                return count == 1 && localId == id &&
                    ReadString(continuation, "kind") == "social" && ReadString(item, "kind") == kind &&
                    kind is "social_talk_current" or "social_gift_current" or "social_continuation_retry_wait" &&
                    (IsExclusiveTimeBudgetSkip(item) || ContainsOnlyReason(item["reasons"], "planned_return_unverified"));
            var rebound = ReadObjectiveContinuation(new JsonObject
            {
                ["normalized_command"] = new JsonObject { ["parameters"] = candidate["parameters"]?.DeepClone() }
            });
            return rebound is not null && ReadString(rebound, "kind") == ReadString(continuation, "kind") &&
                ReadString(rebound, "option_id") == ReadString(continuation, "option_id") &&
                MatchesContinuation(candidate, rebound);
        });
    }

    internal static bool IsExclusiveTimeBudgetSkip(JsonObject item) =>
        ReadString(item, "decision") == "skipped" &&
        ContainsOnlyReason(item["reasons"], "aggregate_time_budget_exceeded") &&
        TryReadInt(item, "candidate_minutes", out var minutes) &&
        TryReadInt(item, "remaining_minutes_before", out var remaining) &&
        remaining >= 0 && minutes > remaining;

    private static bool ContainsOnlyReason(JsonNode? node, string reason) =>
        node is JsonArray { Count: 1 } values &&
        values[0] is JsonValue entry && entry.TryGetValue<string>(out var value) &&
        value == reason;

    private static bool TryReadInt(JsonObject obj, string name, out int value)
    {
        value = 0;
        return obj[name] is JsonValue node && node.TryGetValue(out value);
    }
}
