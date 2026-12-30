using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    // Review only an uncommitted, no-work sleep. An accepted trip home, a
    // mandatory recovery or a selected objective never reopens the day here.
    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)>
        ReviewFarmDepartureAsync(HttpClient http, LiveTrainingOptions options, JsonObject current,
            NativeSaveIngressRecovery ingress, (JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking) proposed)
    {
        var hash = ReadString(current, "state_hash");
        if (!options.RequireNativeSaveBoundary || !options.UseDailyPlan || !QueueReplanFilter.IsGlobalBaselineTeacher(options) ||
            options.UseTeacherPreferenceQueue || options.UsePrecompiledQueue || options.UseOwnedSupportingQueueBoundary ||
            !string.IsNullOrWhiteSpace(options.ExecutorOptionId) || HasPriorityStoryEventInterrupt(current) ||
            proposed.Ranking["global_primary_budget_recovery"] is not JsonObject recovery ||
            ReadString(recovery, "reason") != NativeSaveIngressRecovery.NoWorkReason ||
            recovery["blocked_resolution"] is not JsonObject resolution ||
            ReadString(resolution, "status") != "no_actionable_direction" ||
            ReadString(resolution, "source_state_hash") != hash ||
            !SingleArrivalAction(proposed.Queue, hash, "executor.sleep", out _) ||
            (string?)current["state"]?["menus"]?["active_menu"]?["status"] != "available" ||
            (bool?)current["state"]?["menus"]?["active_menu"]?["value"]?["is_open"] != false ||
            current.Deserialize<SnapshotEnvelope>(JsonOptions) is not { } snapshot ||
            !SnapshotHash.MatchesStateHash(snapshot.State, hash) ||
            DailyPlanResourceBudget.JointEnergyBudget(snapshot) is not > 0 ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int clock || clock != ReadInGameTime(current) ||
            GameClockBudgetPolicy.RecoveryWindowStarted(clock) ||
            CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(snapshot, planDayClose: true) ||
            new CandidateOptionAvailabilityEvaluator().HomeHarvestDeparture(snapshot) is not { } trip ||
            !ingress.TakeHarvestDeparture(QueueReplanFilter.SnapshotDayKey(current))) return proposed;

        var route = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, hash, [],
            ["exploration.visit_location"], [], candidateKindOverride: "route_connector_tile",
            candidateIdOverride: trip.Candidate, maxCandidatesOverride: 1, homeWorkReview: true);
        if (!SingleArrivalAction(route.Queue, hash, "executor.traverse_connector", out var step) ||
            EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(step) != trip.Candidate ||
            ReadQueueParameterString(step, "expected_target_location") != trip.Farm ||
            !QueueReplanFilter.RequiresFreshSnapshotReplan(step) || !PlannedDispatchFits(step, clock, recovery: false) ||
            ReadQueueParameterInt(step, PlannedDayClose.ReserveParameter) is not > 0 ||
            ReadQueueParameterInt(step, PlannedDayClose.DispatchParameter) is not int latest ||
            GameClockBudgetPolicy.ClockMinutesBetween(0, clock) + trip.WorkMinutes > latest ||
            route.Plan["steps"] is not JsonArray { Count: 1 } steps ||
            (int?)steps[0]?["estimated_minutes"] is not > 0 ||
            (int)steps[0]!["estimated_minutes"]! + trip.WorkMinutes >
                GameClockBudgetPolicy.ClockMinutesBetween(clock, GameClockBudgetPolicy.AutonomousRecoveryStartTime))
            return proposed;

        route.Ranking["farm_harvest_departure"] = new JsonObject
        {
            ["source_state_hash"] = hash, ["review_after_arrival"] = true,
            ["work_minutes"] = trip.WorkMinutes, ["deferred_sleep"] = recovery.DeepClone()
        };
        return route;
    }
}
