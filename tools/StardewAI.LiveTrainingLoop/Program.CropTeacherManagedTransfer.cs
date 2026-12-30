using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<JsonObject> PrepareManagedTransferAsync(HttpClient http, LiveTrainingOptions options,
        SnapshotEnvelope snapshot, CropTeacherDailySelection selection, SelectedQueueCandidateLock candidate,
        JsonObject plan, JsonObject queue, JsonObject evidence)
    {
        JsonObject Release(string reason)
        {
            evidence["transfer_arrival_filter"] = new JsonObject
            {
                ["active"] = true, ["selected_candidate_count"] = 0, ["reason"] = reason
            };
            return queue;
        }

        var cursor = candidate.ObjectiveContinuation!;
        var items = ExecutableQueueItems(queue);
        if (ReadString(queue, "status") != "pending" || items.Length == 0)
            return Release("selected_transfer_unavailable");
        if (queue["items"] is not JsonArray all || all.Count != items.Length ||
            items.Length > 2 || !QueueReplanFilter.TransferMatchesCursor(items[^1], cursor) ||
            plan["steps"] is not JsonArray steps)
            throw new InvalidDataException("Managed transfer lost its unique selected inventory interaction.");
        var current = new JsonObject { ["state"] = new JsonObject
            { ["player"] = snapshot.State["player"].Deserialize<JsonObject>() } };
        if (items.Length == 2)
        {
            // An accepted walk cannot authorize another approach. Return the
            // first frame before binding the transfer for actual dispatch.
            if (selection.ForeignObjectiveContinuations.ContainsKey(candidate.CandidateId))
                return Release("selected_transfer_stand_changed");
            if (steps is not [JsonObject move, JsonObject transfer] ||
                ReadString(move, "kind") != "move_to_tile" || ReadString(transfer, "kind") != "transfer_material" ||
                ReadString(move, "step_id") != ReadString(items[0], "source_action_id") ||
                ReadString(transfer, "step_id") != ReadString(items[1], "source_action_id") ||
                !QueueReplanFilter.IsBoundApproach(items[0], items[1], candidate.CandidateId, candidate.OptionId))
                throw new InvalidDataException("Unbound managed transfer approach.");
            steps.RemoveAt(1);
            return await CompileManagedContactStepAsync(http, options, snapshot, plan, move, items[0], cursor, current)
                .ConfigureAwait(false);
        }

        var terminal = items[0];
        if (current["state"]?["player"] is not JsonObject player ||
            (string?)player["location_id"]?["value"] != ReadQueueParameterString(terminal, "location_id") ||
            (int?)player["tile_x"]?["value"] != ReadQueueParameterInt(terminal, "stand_tile_x") ||
            (int?)player["tile_y"]?["value"] != ReadQueueParameterInt(terminal, "stand_tile_y"))
            return Release("selected_transfer_stand_changed");
        if (ManagedContactTerminalStep(plan, terminal, current) is not { } final)
            throw new InvalidDataException("Managed transfer terminal lost its selected step.");
        queue = await CompileManagedContactStepAsync(http, options, snapshot, plan, final, terminal, cursor, current)
            .ConfigureAwait(false);

        // Check before claiming an immutable native operation. The executor
        // still performs its own mandatory check immediately before dispatch.
        var ready = await ReadDispatchReadinessAsync(http, options, ExecutableQueueItems(queue).Single(),
            snapshot.StateHash, ReadString(queue, "queue_id")).ConfigureAwait(false);
        if (ready is null || ReadString(ready, "state_hash") != snapshot.StateHash ||
            ReadString(ready, "option_id") != ReadString(terminal, "option_id") ||
            ReadString(ready, "queue_id") != ReadString(queue, "queue_id") ||
            ReadString(ready, "queue_item_id") != ReadString(queue["items"]![0] as JsonObject, "queue_item_id"))
            throw new InvalidDataException("Managed transfer requires current, bound dispatch readiness.");
        evidence["transfer_dispatch_readiness"] = ready;
        return (bool?)ready["ready"] == true ? queue : Release("selected_transfer_dispatch_rejected");
    }
}
