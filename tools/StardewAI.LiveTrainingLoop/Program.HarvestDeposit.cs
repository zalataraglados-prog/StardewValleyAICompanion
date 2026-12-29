using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    // The compiler omits the walk if the player is already at the quoted stand.
    private static bool IsHarvestDepositQueue(JsonObject queue) =>
        ExecutableQueueItems(queue).Select(item => ReadString(item, "option_id")).ToArray() is
            ["executor.transfer_material"] or ["executor.move_to_tile", "executor.transfer_material"];

    // The harvest owner already chose its objective. A greeting or another
    // unrelated opportunity must not consume the only place in this comparison.
    private static JsonArray HarvestSlotRelease(JsonArray candidates, JsonObject ranking, string map)
    {
        var matches = candidates.OfType<JsonObject>().Where(row =>
            ReadString(row, "option_id") == "inventory.transfer_item" &&
            ReadString(row, "kind") == "transfer_inventory_item" &&
            ReadString(row, "location_id") == map).Take(2).ToArray();
        if (matches is not [var slot]) return new();
        var only = slot.DeepClone().AsObject();
        only["rank"] = 1;
        if (!DailyPlanCompiler.CanQuoteHomeboundWork(only.Deserialize<PolicyEventCandidatePrediction>(JsonOptions)!, map))
            return new();
        ranking["unscoped_ranked_event_candidates"] = ranking["ranked_event_candidates"]?.DeepClone();
        ranking["ranked_event_candidates"] = new JsonArray(only.DeepClone());
        return new JsonArray(only);
    }

    // Reuse the single-job comparison, never adopt a return trip or a different goal.
    // The same owner will rebind this deposit and require the actual transfer receipt.
    private static async Task<StageOneCollectionTeacherQueueBuildResult?> TryQuoteHarvestDepositAsync(
        HttpClient http, LiveTrainingOptions options, SnapshotEnvelope snapshot,
        string snapshotPath, string planPath, string rankingPath, string queuePath)
    {
        if (DailyPlanResourceBudget.KnownEmptySlots(snapshot) != 0 ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            GameClockBudgetPolicy.RecoveryWindowStarted(now) ||
            CurrentWorkMap(snapshot) is not { } map) return null;

        var built = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, snapshot.StateHash,
            Array.Empty<JsonObject>(), managedCloseReview: true, homeboundMap: map, harvestDepositOnly: true).ConfigureAwait(false);
        if (built.Response["action_queue"] is not null || built.Plan["steps"] is not JsonArray { Count: 2 } ||
            built.Ranking["goal_resolution"] is not JsonObject resolution ||
            ReadString(resolution, "source_state_hash") != snapshot.StateHash ||
            ReadString(resolution, "status") is not ("resolved" or "no_actionable_direction") ||
            (bool?)built.Ranking["objective_continuation_filter"]?["exclusive_recovery_override"] == true)
            return null;

        var plan = built.Plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!;
        var lease = SelectedQueueDecisionLease.CreateFromPlan(plan, built.Ranking);
        if (lease.Candidates is not [{ OptionId: "inventory.transfer_item" } selected] ||
            selected.RankedCandidate.Deserialize<PolicyEventCandidatePrediction>(JsonOptions) is not
                { Kind: "transfer_inventory_item" } row || !DailyPlanCompiler.IsHomeboundWork(snapshot, plan, row))
            return null;

        var prepared = await BuildQueueFromSelectedCandidateAsync(http, options, snapshot.StateHash, plan.GoalId,
            selected, sharedCropSelection: true).ConfigureAwait(false);
        if (ReadString(prepared.Queue, "state_hash") != snapshot.StateHash ||
            ReadString(prepared.Queue, "status") != "pending" ||
            !IsHarvestDepositQueue(prepared.Queue)) return null;

        await WriteJsonAsync(planPath, built.Plan);
        await WriteJsonAsync(rankingPath, built.Ranking);
        await WriteJsonAsync(queuePath, prepared.Queue);
        return new(true, prepared.Queue, built.Ranking, snapshotPath, planPath, rankingPath, queuePath,
            selected.CandidateId, "ready_inventory_capacity_recovery", "harvest_capacity_whole_stack_deposit");
    }
}
