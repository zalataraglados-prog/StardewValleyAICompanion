using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

internal sealed record ManagedContactArrival(JsonObject Move, JsonObject Contact, bool Corrected,
    string BeforePath, string StateHash)
{
    public static ManagedContactArrival? Read(JsonObject evidence, string beforePath)
    {
        if (evidence["managed_contact_approach"] is not JsonObject value) return null;
        return new(value["move"]!.AsObject(), value["contact"]!.AsObject(),
            value["correction"]!.GetValue<bool>(), beforePath, evidence["state_hash"]!.GetValue<string>());
    }

    internal QueueReplanFilter.ContactReview Review(JsonObject current, JsonObject? objective, bool confirmed)
    {
        var before = JsonNode.Parse(ContentAddressedJsonArtifactReader.ReadAllText(BeforePath))!.AsObject();
        if (before["state_hash"]!.GetValue<string>() != StateHash ||
            !SnapshotHash.MatchesStateHash(before["state"]!.Deserialize<Dictionary<string, JsonElement>>()!, StateHash))
            throw new InvalidDataException("Original approach snapshot changed before contact.");
        if (!QueueReplanFilter.AtContactStand(Move, current))
            return new("contact_stand_no_longer_occupied", Stop: true);
        return QueueReplanFilter.ReviewNpcApproach(Move, Contact, before, current, objective, Corrected, confirmed);
    }
}

static partial class Program
{
    private static async Task<JsonObject?> PrepareManagedContactAsync(HttpClient http, LiveTrainingOptions options,
        SnapshotEnvelope snapshot, CropTeacherDailySelection selection, SelectedQueueCandidateLock candidate,
        JsonObject plan, JsonObject queue, JsonObject evidence)
    {
        var items = ExecutableQueueItems(queue);
        var approach = items is [var move, var last] && ReadString(move, "option_id") == "executor.move_to_tile" &&
            ReadString(last, "option_id") is "executor.social_interact" or "executor.quest_npc_interact";
        var correction = selection.ContactArrivals.TryGetValue(candidate.CandidateId, out var arrival);
        if (!approach && !correction) return null;

        var current = JsonSerializer.SerializeToNode(snapshot, JsonOptions)!.AsObject();
        var objective = candidate.ObjectiveContinuation;
        if (arrival is not null)
        {
            var review = arrival.Review(current, objective, options.DailyPlanExplicitConfirmationGranted);
            if (review.Stop || review.Reason is null ||
                !QueueReplanFilter.MatchesApproachedContact(arrival.Contact, items, current, review.AllowCorrection))
            {
                evidence["contact_arrival_filter"] = new JsonObject
                {
                    ["active"] = true, ["selected_candidate_count"] = 0,
                    ["reason"] = review.Stop ? review.Reason : "contact_no_longer_matches_approach"
                };
                return null;
            }
            if (!approach) return null;
        }

        // Keep the full candidate quote and clearance checks, but admit only the
        // approach to this immutable native operation. Never truncate its receipt.
        var check = QueueReplanFilter.ReviewNpcApproach(items[0], items[1], current, current,
            objective, false, options.DailyPlanExplicitConfirmationGranted);
        if (check.Stop || check.Reason is null || objective is null || QueueReplanFilter.AtContactStand(items[0], current) ||
            !QueueReplanFilter.CompletesObjectiveContinuation(items[1], objective, "applied") ||
            plan["steps"] is not JsonArray steps || steps.Count != 2 ||
            ReadString(steps[0] as JsonObject, "kind") != "move_to_tile" ||
            ReadString(queue, "status") != "pending")
            throw new InvalidDataException("Managed approach requires its exact authorized contact and original move.");
        evidence["managed_contact_approach"] = new JsonObject
        {
            ["move"] = items[0].DeepClone(), ["contact"] = items[1].DeepClone(), ["correction"] = correction
        };
        steps.RemoveAt(1);
        plan["plan_id"] = ReadString(plan, "plan_id") + ":approach";
        var parameters = steps[0]!["parameters"]!.AsArray();
        foreach (var field in ContinuationRequestParameters(objective))
            parameters.Add(field!.DeepClone());
        var prefix = await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/small-model/plan/action-queue/compile",
            plan.ToJsonString(JsonOptions)).ConfigureAwait(false);
        if (ReadString(prefix, "state_hash") != snapshot.StateHash || ReadString(prefix, "status") != "pending" ||
            prefix["items"] is not JsonArray { Count: 1 } || ExecutableQueueItems(prefix) is not [var only] ||
            ReadString(only, "option_id") != "executor.move_to_tile" ||
            ReadString(only, "source_action_id") != ReadString(items[0], "source_action_id") ||
            !JsonNode.DeepEquals(QueueReplanFilter.ReadObjectiveContinuation(only), objective))
            throw new InvalidDataException("Recompiled approach lost its selected contact or exact typed continuation.");
        return prefix;
    }
}
