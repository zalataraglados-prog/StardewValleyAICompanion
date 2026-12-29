using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.WorldModel;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)?>
        ReviewLastLegAsync(HttpClient http, LiveTrainingOptions options, string hash, JsonObject current,
            NativeSaveIngressRecovery ingress, IReadOnlyCollection<JsonObject> suppressed, FieldWorkDrop? previousDrop, JsonObject route)
    {
        var state = current["state"];
        var home = state?["current_location"]?["home_context"]?["value"];
        if (!options.UseDailyPlan || options.UseTeacherPreferenceQueue || options.UsePrecompiledQueue ||
            options.UseOwnedSupportingQueueBoundary || !string.IsNullOrWhiteSpace(options.ExecutorOptionId) ||
            (string?)current["state_hash"] != hash || HasPriorityStoryEventInterrupt(current) ||
            (string?)home?["current_location_id"] is not { Length: > 0 } map ||
            (string?)home["home_location_id"] is not { Length: > 0 } target ||
            (string?)state?["menus"]?["active_menu"]?["status"] != "available" ||
            (bool?)state?["menus"]?["active_menu"]?["value"]?["is_open"] != false ||
            current.Deserialize<SnapshotEnvelope>(JsonOptions) is not { } snapshot ||
            !SnapshotHash.MatchesStateHash(snapshot.State, hash) ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int clock || clock != ReadInGameTime(current) ||
            GameClockBudgetPolicy.RecoveryWindowStarted(clock) ||
            CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(snapshot, planDayClose: true) ||
            !ActionQueueCompiler.HasDirectHomeRoute(snapshot, target)) return null;

        var work = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, hash, suppressed, homeboundMap: map);
        if (ReadString(work.Queue, "status") != "pending" || ReadString(work.Queue, "state_hash") != hash ||
            work.Queue["items"] is not JsonArray { Count: > 0 } items ||
            items.Any(node => node is not JsonObject row || ReadString(row, "status") != "pending") ||
            !PlannedDispatchFits(items[0]!.AsObject(), clock, recovery: false) ||
            SelectedQueueDecisionLease.Create(work.Queue, work.Ranking).Candidates is not [var selected]) return null;
        var plan = work.Plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!;
        var row = selected.RankedCandidate.Deserialize<PolicyEventCandidatePrediction>(JsonOptions)!;
        var placement = row.Kind == "place_storage_item";
        if (placement)
        {
            if (route["ranked_event_candidates"] is not JsonArray { Count: 1 } candidates ||
                candidates[0]?.Deserialize<PolicyEventCandidatePrediction>(JsonOptions) is not { } leg ||
                !DailyPlanCompiler.IsHomeboundPlacement(snapshot, plan, row, leg)) return null;
        }
        else if (!DailyPlanCompiler.IsHomeboundWork(snapshot, plan, row)) return null;

        // Retain the existing one-frame, verified, affordable pickup before further work.
        if (!placement && previousDrop is not null && await ReviewFieldWorkDropAsync(http, options, previousDrop, current,
            work.Plan, work.Queue, work.Ranking) is { } pickup)
        {
            work = pickup;
            if (SelectedQueueDecisionLease.Create(work.Queue, work.Ranking).Candidates is not [var drop]) return null;
            selected = drop;
        }
        if (work.Queue["items"] is not JsonArray { Count: > 0 } actions ||
            (string?)actions[^1]?["option_id"] is not { Length: > 0 } terminal ||
            placement && terminal != "executor.place_storage" ||
            !ingress.BindWork(hash, selected.CandidateId, terminal, placement ? (map, row.TileX!.Value, row.TileY!.Value) : null)) return null;
        work.Ranking["homebound_work_review"] = new JsonObject
        {
            ["resume_native_save"] = true, ["source_state_hash"] = hash,
            ["selected_candidate_id"] = selected.CandidateId, ["home"] = target
        };
        return work;
    }
}
