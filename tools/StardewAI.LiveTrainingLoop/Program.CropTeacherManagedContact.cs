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
        var objective = candidate.ObjectiveContinuation;
        var terminal = objective is not null && items is [var single] &&
            ReadString(single, "option_id") is "executor.social_interact" or "executor.quest_npc_interact";
        if (!approach && !correction && !terminal) return null;

        var current = JsonSerializer.SerializeToNode(snapshot, JsonOptions)!.AsObject();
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
        }

        // A local interaction may be compiled without a cursor even when its
        // retained route or verified walk already owns one. Keep the accepted
        // cursor (including retries), never reconstruct it from the new NPC row.
        if (terminal)
        {
            var contact = items[0];
            var local = QueueReplanFilter.LocalContactObjective(contact, candidate.OptionId);
            if (local is null || ReadString(local, "kind") != ReadString(objective, "kind") ||
                ReadString(objective, "option_id") != candidate.OptionId ||
                !QueueReplanFilter.CompletesObjectiveContinuation(contact, objective, "applied") ||
                !QueueReplanFilter.MatchesApproachedContact(contact, items, current, false) ||
                plan["steps"] is not JsonArray { Count: 1 } terminalSteps ||
                ReadString(queue, "status") != "pending")
                throw new InvalidDataException("Managed terminal no longer matches its selected contact.");
            foreach (var name in new[] { "npc_name", "target_location", "slot_index", "qualified_item_id",
                         "partnership_action_kind", "quest_candidate_id" })
                if (ReadString(objective, name) is { Length: > 0 } bound && ReadString(local, name) != bound)
                    throw new InvalidDataException("Managed terminal changed its bound " + name + ".");
            return await CompileManagedContactStepAsync(http, options, snapshot, plan, terminalSteps,
                contact, objective!, current).ConfigureAwait(false);
        }
        if (!approach) return null;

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
        return await CompileManagedContactStepAsync(http, options, snapshot, plan, steps,
            items[0], objective, current).ConfigureAwait(false);
    }

    private static async Task<JsonObject> CompileManagedContactStepAsync(HttpClient http, LiveTrainingOptions options,
        SnapshotEnvelope snapshot, JsonObject plan, JsonArray steps, JsonObject original, JsonObject objective, JsonObject current)
    {
        var move = ReadString(original, "option_id") == "executor.move_to_tile";
        plan["plan_id"] = ReadString(plan, "plan_id") + (move ? ":approach" : ":contact");
        var parameters = steps[0]!["parameters"]!.AsArray();
        foreach (var field in ContinuationRequestParameters(objective))
        {
            var existing = parameters.OfType<JsonObject>()
                .Where(p => ReadString(p, "name") == ReadString(field!.AsObject(), "name")).ToArray();
            if (existing.Length == 0) parameters.Add(field!.DeepClone());
            else if (existing.Length != 1 || ReadString(existing[0], "value") != ReadString(field!.AsObject(), "value"))
                throw new InvalidDataException("Conflicting managed contact continuation.");
        }
        var prefix = await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/small-model/plan/action-queue/compile",
            plan.ToJsonString(JsonOptions)).ConfigureAwait(false);
        if (ReadString(prefix, "state_hash") != snapshot.StateHash || ReadString(prefix, "status") != "pending" ||
            prefix["items"] is not JsonArray { Count: 1 } || ExecutableQueueItems(prefix) is not [var only] ||
            ReadString(only, "option_id") != ReadString(original, "option_id") ||
            ReadString(only, "source_action_id") != ReadString(original, "source_action_id") ||
            !move && !QueueReplanFilter.MatchesApproachedContact(original, [only], current, false) ||
            !JsonNode.DeepEquals(QueueReplanFilter.ReadObjectiveContinuation(only), objective))
            throw new InvalidDataException("Recompiled step lost its selected contact or exact typed continuation.");
        return prefix;
    }
}
