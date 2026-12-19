using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)?>
        TryResumeSpecialOrderBoardAsync(
            SpecialOrderBoardContinuation board, HttpClient http, LiveTrainingOptions options,
            JsonObject snapshot, string stateHash, IReadOnlyCollection<JsonObject> suppressed)
    {
        var kind = board.NextKind(snapshot);
        if (kind is null)
            return null;

        // Re-rank from the actual visible board. Only one side may be accepted per cycle.
        var plan = await BuildQueueFromDailyPlanAsync(http, options, stateHash, suppressed,
            candidateOptionIdsOverride: new[] { SpecialOrderBoardContinuation.Option },
            candidateKindOverride: kind, maxCandidatesOverride: 1);
        var expected = kind == "accept_special_order" ? "executor.accept_special_order" : "executor.close_menu";
        if (ReadString(plan.Queue, "status") != "pending" ||
            plan.Queue["items"] is not JsonArray { Count: 1 } items ||
            items[0] is not JsonObject item || ReadString(item, "status") != "pending" ||
            ReadString(item, "option_id") != expected)
            return null;
        return plan;
    }
}
