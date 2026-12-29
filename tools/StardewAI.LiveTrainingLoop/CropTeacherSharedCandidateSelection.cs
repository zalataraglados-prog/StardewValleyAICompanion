using System.Text.Json.Nodes;

namespace StardewAI.LiveTrainingLoop;

// Joint consumption keeps the original choice; fresh physical endpoints still come from the old planner.
public static class CropTeacherSharedCandidateSelection
{
    internal static bool IsHomeRepair(SelectedQueueCandidateLock selected) =>
        selected.OptionId == "recovery.stabilize_day" &&
        Text(selected.RankedCandidate, "availability_class") == "recovery_route_repair_clearable_obstacle";

    public static JsonArray FilterMaterializedCandidates(JsonArray materialized, SelectedQueueCandidateLock selected)
    {
        var matches = SelectedQueueCandidateMatcher.FilterMaterializedCandidates(materialized, selected);
        // Recovery reuses one candidate id for a clear, a connector and sleep.
        // This lease owns just the quoted obstacle, approach and home entrance.
        if (IsHomeRepair(selected))
            return matches is [JsonObject row] &&
                Text(row, "kind") == "clear_obstacle_tile" &&
                Text(row, "location_id") == Text(selected.RankedCandidate, "location_id") &&
                JsonNode.DeepEquals(row["parameters"], selected.RankedCandidate["parameters"]) ? matches : [];
        // A fresh budget may expose a protected unit for collection only. A
        // previously selected money sale cannot acquire that exception on refresh.
        if (selected.OptionId == "economy.ship_items" &&
            Parameter(selected.RankedCandidate, "grandpa_direction_id") != "complete_full_shipment")
            return new JsonArray(matches.OfType<JsonObject>()
                .Where(row => Parameter(row, "teacher_first_shipment_only") != "true")
                .Select(row => row.DeepClone()).ToArray());
        if (matches.Count > 0 || selected.ObjectiveContinuation is not null ||
            Text(selected.RankedCandidate, "kind") != "route_connector_tile" ||
            !selected.OptionId.StartsWith("quest.", StringComparison.Ordinal)) return matches;
        var questId = Parameter(selected.RankedCandidate, "quest_candidate_id");
        if (string.IsNullOrWhiteSpace(questId)) return matches;
        // Legacy quest routes need no typed execution cursor. Reuse the canonical quest identity matcher,
        // without stamping a made-up continuation into the actual queue or claiming the parent quest done.
        return QueueReplanFilter.FilterRankedCandidates(materialized, new JsonObject
        {
            ["kind"] = "quest", ["option_id"] = selected.OptionId, ["quest_candidate_id"] = questId
        });
    }

    public static SelectedQueueCandidateLock WithAcceptedContinuation(SelectedQueueCandidateLock selected,
        IReadOnlyDictionary<string, JsonObject> continuations) =>
        continuations.TryGetValue(selected.CandidateId, out var continuation)
            ? selected with { ObjectiveContinuation = ValidateContinuation(selected, continuation) }
            : selected;

    public static JsonObject ValidateContinuation(SelectedQueueCandidateLock selected, JsonObject continuation)
    {
        if (selected.ObjectiveContinuation is null ||
            Text(continuation, "kind") != Text(selected.ObjectiveContinuation, "kind") ||
            Text(continuation, "option_id") != selected.OptionId ||
            QueueReplanFilter.FilterRankedCandidates(new JsonArray(selected.RankedCandidate.DeepClone()), continuation).Count != 1)
            throw new InvalidDataException("Accepted shared continuation belongs to another original selected objective.");
        return continuation.DeepClone().AsObject();
    }

    private static string Text(JsonObject row, string key) => row[key]?.GetValue<string>() ?? string.Empty;
    private static string Parameter(JsonObject row, string name) => (row["parameters"] as JsonArray)?
        .OfType<JsonObject>().FirstOrDefault(parameter => Text(parameter, "name") == name)?["value"]?.GetValue<string>() ?? string.Empty;
}
