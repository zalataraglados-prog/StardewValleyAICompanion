using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

internal sealed record ManagedContactArrival(JsonObject Move, JsonObject Contact, bool Corrected,
    string BeforePath, string StateHash, string? ScheduleLeg)
{
    public static ManagedContactArrival? Read(JsonObject evidence, string beforePath)
    {
        if (evidence["managed_contact_approach"] is not JsonObject value) return null;
        return new(value["move"]!.AsObject(), value["contact"]!.AsObject(),
            value["correction"]!.GetValue<bool>(), beforePath, evidence["state_hash"]!.GetValue<string>(),
            (string?)value["schedule_leg"]);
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
            if (!review.Stop && review.Reason is not null && arrival.ScheduleLeg is not null &&
                objective is not null && items is [var wait] && ReadString(wait, "option_id") == "executor.wait_ticks" &&
                MatchesStagedWait(wait, objective, snapshot, arrival.ScheduleLeg))
                return null;
            if (review.Stop || review.Reason is null ||
                !QueueReplanFilter.MatchesApproachedContact(arrival.Contact, items, current,
                    review.AllowCorrection && arrival.ScheduleLeg is null))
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
                ManagedContactTerminalStep(plan, contact, current) is not { } terminalStep ||
                queue["items"] is not JsonArray { Count: 1 } ||
                ReadString(queue, "status") != "pending")
                throw new InvalidDataException("Managed terminal no longer matches its selected contact.");
            foreach (var name in new[] { "npc_name", "target_location", "slot_index", "qualified_item_id",
                         "partnership_action_kind", "quest_candidate_id" })
                if (ReadString(objective, name) is { Length: > 0 } bound && ReadString(local, name) != bound)
                    throw new InvalidDataException("Managed terminal changed its bound " + name + ".");
            return await CompileManagedContactStepAsync(http, options, snapshot, plan, terminalStep,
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
        steps.RemoveAt(1);
        var step = steps[0]!.AsObject();
        var stand = !correction && options.UseManagedCropTeacher && QueueReplanFilter.IsGlobalBaselineTeacher(options)
            ? ScheduledTalkApproach(snapshot, candidate, objective, items[0], items[1]) : null;
        if (stand is not null) BindScheduledStand(step, stand);
        var prefix = await CompileManagedContactStepAsync(http, options, snapshot, plan, step,
            items[0], objective, current).ConfigureAwait(false);
        var record = new JsonObject
        {
            ["move"] = items[0].DeepClone(), ["contact"] = items[1].DeepClone(), ["correction"] = correction
        };
        if (stand is not null)
        {
            var staged = ExecutableQueueItems(prefix).Single();
            VerifyScheduledStand(staged, stand, objective);
            record["move"] = staged.DeepClone();
            record["schedule_leg"] = stand.Leg;
        }
        evidence["managed_contact_approach"] = record;
        return prefix;
    }

    private static void VerifyScheduledStand(JsonObject staged, SocialCandidateBuilder.ScheduledStand stand,
        JsonObject objective)
    {
        if (ReadQueueParameterInt(staged, "target_tile_x") != stand.X ||
            ReadQueueParameterInt(staged, "target_tile_y") != stand.Y ||
            ReadQueueParameterInt(staged, "max_movement_tiles") != stand.Distance ||
            ReadQueueParameterString(staged, "target_location") != ReadString(objective, "target_location"))
            throw new InvalidDataException("Recompiled staging walk changed its verified stand.");
    }

    private static void BindScheduledStand(JsonObject step, SocialCandidateBuilder.ScheduledStand stand)
    {
        // Retain the accepted full budget and live contact. Only the separately
        // recompiled walk may point at the cheaper, unoccupied staging tile.
        step["target_tile_x"] = stand.X;
        step["target_tile_y"] = stand.Y;
        step["estimated_minutes"] = stand.WalkMinutes;
        step["expected_effects"] = new JsonArray($"player.tile={stand.X},{stand.Y}");
        step["parameters"]!.AsArray().OfType<JsonObject>().Single(p =>
            ReadString(p, "name") == "max_movement_tiles")["value"] = stand.Distance.ToString();
    }

    private static int ContactRetries(JsonObject objective) => ReadString(objective, "retry_count") switch
    {
        "" => 0,
        var value when int.TryParse(value, out var count) && count is >= 0 and < int.MaxValue => count,
        _ => -1
    };

    private static SocialCandidateBuilder.ScheduledStand? ScheduledTalkApproach(SnapshotEnvelope snapshot,
        SelectedQueueCandidateLock candidate, JsonObject objective, JsonObject move, JsonObject contact,
        bool allowFirstDeparture = false)
    {
        if (candidate.ExactLocalContact || candidate.OptionId != "social.talk_npc" ||
            ReadQueueParameterString(contact, "social_action_kind") != "talk" ||
            ReadQueueParameterInt(move, "target_tile_x") is not int x ||
            ReadQueueParameterInt(move, "target_tile_y") is not int y ||
            ReadQueueParameterInt(move, "max_movement_tiles") is not int distance ||
            ReadQueueParameterInt(move, PlannedDayClose.ReserveParameter) is not int reserve)
            return null;
        return SocialCandidateBuilder.ShorterTalkApproach(snapshot, ReadString(objective, "npc_name"),
            ReadString(objective, "target_location"), x, y, distance, reserve, ContactRetries(objective), allowFirstDeparture);
    }

    private static bool MatchesStagedWait(JsonObject wait, JsonObject objective, SnapshotEnvelope snapshot, string leg)
    {
        var count = ContactRetries(objective);
        if (count < 0 || ReadString(objective, "option_id") != "social.talk_npc" ||
            QueueReplanFilter.ReadObjectiveContinuation(wait) is not { } next ||
            ReadQueueParameterInt(wait, "wait_ticks") is not int ticks || ticks <= 0 ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            SocialCandidateBuilder.CurrentLegStand(snapshot, ReadString(objective, "npc_name"),
                ReadString(objective, "target_location")) is not { Distance: 0 } stand ||
            leg != stand.Leg || GameClockBudgetPolicy.TicksToGameMinutes(ticks) >= stand.WindowMinutes)
            return false;
        var expected = objective.DeepClone().AsObject();
        expected["retry_count"] = (count + 1).ToString();
        expected["retry_game_time"] = now.ToString();
        return JsonNode.DeepEquals(expected, next);
    }

    // The compiler omits a move to the current stand. The source plan retains
    // both steps, and the interaction still refers to its original step ID.
    private static JsonObject? ManagedContactTerminalStep(JsonObject plan, JsonObject contact, JsonObject current)
    {
        var source = ReadString(contact, "source_action_id");
        var location = ReadQueueParameterString(contact, "target_location");
        var transfer = ReadString(contact, "option_id") == "executor.transfer_material";
        if (plan["steps"] is not JsonArray { Count: 1 or 2 } steps || steps[^1] is not JsonObject terminal ||
            string.IsNullOrWhiteSpace(source) || ReadString(terminal, "step_id") != source ||
            "executor." + ReadString(terminal, "kind") != ReadString(contact, "option_id") ||
            ReadString(terminal, "target_location") != location ||
            (int?)terminal["target_tile_x"] != ReadQueueParameterInt(contact, transfer ? "target_tile_x" : "npc_tile_x") ||
            (int?)terminal["target_tile_y"] != ReadQueueParameterInt(contact, transfer ? "target_tile_y" : "npc_tile_y"))
            return null;
        if (steps.Count == 1) return terminal;
        if (steps[0] is not JsonObject move || ReadString(move, "kind") != "move_to_tile" ||
            string.IsNullOrWhiteSpace(ReadString(move, "step_id")) || ReadString(move, "step_id") == source ||
            ReadString(move, "target_location") != location || current["state"]?["player"] is not JsonObject player ||
            (string?)player["location_id"]?["value"] != location ||
            (int?)move["target_tile_x"] is not int x || (int?)move["target_tile_y"] is not int y ||
            x != (int?)player["tile_x"]?["value"] || y != (int?)player["tile_y"]?["value"] ||
            x != ReadQueueParameterInt(contact, "stand_tile_x") || y != ReadQueueParameterInt(contact, "stand_tile_y"))
            return null;
        return terminal;
    }

    private static async Task<JsonObject> CompileManagedContactStepAsync(HttpClient http, LiveTrainingOptions options,
        SnapshotEnvelope snapshot, JsonObject plan, JsonObject step, JsonObject original, JsonObject objective, JsonObject current)
    {
        var move = ReadString(original, "option_id") == "executor.move_to_tile";
        var transfer = ReadString(objective, "kind") == QueueReplanFilter.ManagedTransfer;
        plan["plan_id"] = ReadString(plan, "plan_id") + (move ? ":approach" : transfer ? ":transfer" : ":contact");
        var parameters = step["parameters"]!.AsArray();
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
            !move && !(transfer ? QueueReplanFilter.MatchesBoundArrival(original, [only],
                ReadString(objective, "transfer_candidate_id"), snapshot.StateHash, "inventory.transfer_item")
                : QueueReplanFilter.MatchesApproachedContact(original, [only], current, false)) ||
            !JsonNode.DeepEquals(QueueReplanFilter.ReadObjectiveContinuation(only), objective))
            throw new InvalidDataException("Recompiled step lost its selected interaction or exact typed continuation.");
        return prefix;
    }
}
