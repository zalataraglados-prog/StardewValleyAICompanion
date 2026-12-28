using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<ComposedCropDispatch> ReviewCropTeacherDayCloseAsync(
        HttpClient http, LiveTrainingOptions options, int iteration, CropTeacherManagedSeedOwner owner,
        SnapshotEnvelope snapshot, CropTeacherRunStep next, CropTeacherDailySelection? exhausted,
        IReadOnlyCollection<JsonObject> suppressed)
    {
        var inputs = new CropSeedRuntimeArtifacts(new Dictionary<string, string>());
        var source = owner.CurrentSnapshotPath;
        inputs.Pin(source);
        var ledger = inputs.Read<StrategyCommitmentLedger>(owner.CurrentLedgerPath);
        if (ledger.SourceStateHash != snapshot.StateHash || ledger.SaveId != snapshot.SaveId.Value ||
            ledger.PlayerId != snapshot.PlayerId.Value)
            throw new InvalidDataException("Managed close review requires the current same-actor ledger.");

        var excluded = FreshManagedSuppressions(snapshot, exhausted?.SuppressedForeignContinuations ?? []);
        var built = await BuildManagedClosePlanAsync(http, options, snapshot, next,
            suppressed.Concat(excluded).ToArray()).ConfigureAwait(false);
        inputs.Validate();
        if (built is null) return new(null, true, excluded.Count > 0 ? exhausted : null);

        var (plan, ranking, lease) = built.Value;
        var prefix = Path.Combine(options.SnapshotDir, $"crop-joint-daily-{iteration:D4}");
        var planPath = prefix + "-plan.json";
        var rankingPath = prefix + "-ranking.json";
        await WritePortfolioJournalFileAsync(planPath, plan.ToJsonString(JsonOptions)).ConfigureAwait(false);
        await WritePortfolioJournalFileAsync(rankingPath, ranking.ToJsonString(JsonOptions)).ConfigureAwait(false);
        var decision = new CropTeacherDailySelection(next.TotalDay, ReadString(plan, "goal_id"), lease,
            new HashSet<string>(StringComparer.Ordinal), planPath, rankingPath)
        {
            SourceSnapshotPath = source, SuppressedForeignContinuations = excluded,
            DecisionReference = await owner.SaveDailyDecisionAsync(iteration, source, planPath, rankingPath, []).ConfigureAwait(false)
        };
        inputs.Validate();
        return await PrepareCropTeacherSelectedOtherGoalAsync(http, options, iteration, snapshot, decision,
            lease.CandidateAt(0), owner).ConfigureAwait(false);
    }

    private static async Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>
        BuildManagedClosePlanAsync(HttpClient http, LiveTrainingOptions options, SnapshotEnvelope snapshot,
            CropTeacherRunStep next, IReadOnlyCollection<JsonObject> suppressed)
    {
        if (!CropTeacherRunPlanner.CanReviewDayClose(next, options) ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            GameClockBudgetPolicy.RecoveryWindowStarted(now)) return null;

        // Compare with the global calendar without binding a mixed queue or opening
        // a second crop owner. Only the locked shared-source path may compile work.
        var built = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, snapshot.StateHash,
            suppressed, managedCloseReview: true).ConfigureAwait(false);
        var resolution = built.Ranking["goal_resolution"]?.AsObject();
        if (ReadString(built.Plan, "state_hash") != snapshot.StateHash ||
            ReadString(resolution, "source_state_hash") != snapshot.StateHash ||
            built.Response["action_queue"] is not null)
            throw new InvalidDataException("Managed close review changed the source or compiled a mixed queue.");
        if (ReadString(resolution, "status") is not ("resolved" or "no_actionable_direction") ||
            built.Plan["steps"] is not JsonArray { Count: > 0 } ||
            built.Ranking["objective_continuation_filter"]?["exclusive_recovery_override"]?.GetValue<bool>() == true)
            return null;

        var plan = built.Plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!;
        var lease = SelectedQueueDecisionLease.CreateFromPlan(plan, built.Ranking);
        if (lease.Candidates.Any(row => row.OptionId == "recovery.stabilize_day")) return null;
        return (built.Plan, built.Ranking, lease);
    }
}
