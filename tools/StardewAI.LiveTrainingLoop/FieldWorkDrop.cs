using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.LiveTrainingLoop
{
    // A verified job can precede another job with one pickup. An empty or same-stack
    // homeward leg may reprice its remainder. Retain evidence, never a queue.
    public sealed class FieldWorkDrop
    {
        private readonly JsonObject before;
        private readonly string afterHash;
        private readonly ActionQueueItem terminal;

        private sealed record Pickup(SnapshotEnvelope Produced, SnapshotEnvelope Before, ActionQueueItem Item);
        private readonly Pickup? pickup;
        private readonly string? afterPath;
        private FieldWorkDrop(JsonObject before, string afterHash, ActionQueueItem terminal, string? afterPath,
            Pickup? pickup = null) =>
            (this.before, this.afterHash, this.terminal, this.afterPath, this.pickup) =
                (before, afterHash, terminal, afterPath, pickup);

        public static FieldWorkDrop? Capture(JsonObject before, JsonObject receipt, string? recordedAfterPath = null,
            FieldWorkDrop? previous = null)
        {
            if ((string?)receipt["option_id"] is not ("executor.clear_obstacle" or "executor.harvest_tree_product" or
                    "executor.harvest_fruit_tree" or "executor.pickup_debris") || (string?)receipt["status"] != "applied" ||
                receipt["objective_continuation"] is not null || (bool?)receipt["selected_queue_decision_complete"] != true ||
                (bool?)receipt["selected_candidate_completed"] != true || (bool?)receipt["queue_progress_verified"] != true ||
                receipt["step_results"] is not JsonArray { Count: > 0 } steps ||
                steps[^1] is not JsonObject last || (string?)last["option_id"] != (string?)receipt["option_id"] ||
                last["effective_queue_item"]?.Deserialize<ActionQueueItem>() is not { } item ||
                item.OptionId != (string?)last["option_id"] || string.IsNullOrWhiteSpace(item.QueueItemId) ||
                item.QueueItemId != (string?)last["queue_item_id"] ||
                (string?)before["state_hash"] is not { Length: > 0 } state || state != (string?)receipt["source_state_hash"])
                return null;
            foreach (var node in steps)
            {
                if (node is not JsonObject step || !QueueReplanFilter.IsTrainingVerifiedExecution(step) ||
                    (bool?)step["after_snapshot_fresh"] != true || (string?)step["before_state_hash"] != state ||
                    (string?)step["after_state_hash"] is not { Length: > 0 } next)
                    return null;
                state = next;
            }
            if (state != (string?)receipt["after_state_hash"]) return null;
            if (item.OptionId != "executor.pickup_debris") return new(before, state, item, recordedAfterPath);

            // Never make a pickup its own producer or retain an unbounded receipt chain.
            if (previous is null || steps.Count != 1 || (bool?)receipt["after_snapshot_fresh"] != true ||
                !QueueReplanFilter.IsTrainingVerifiedExecution(receipt) ||
                (bool?)last["selected_queue_candidate_completed"] != true ||
                (string?)receipt["selected_candidate_id"] is not { Length: > 0 } id ||
                EffectiveDecisionArtifactTracker.ReadCandidateId(last) != id ||
                before.Deserialize<SnapshotEnvelope>() is not { } frame || item.NormalizedCommand.StateHash != frame.StateHash ||
                !NativeSaveIngressRecovery.SameWorkFrame(previous.afterHash, previous.afterPath, frame)) return null;
            return new(previous.before, state, previous.terminal, recordedAfterPath,
                new(previous.pickup?.Produced ?? frame, frame, item));
        }

        public EventCandidate? Match(SnapshotEnvelope current, string? home = null)
        {
            if (pickup is not null && home is null ||
                !NativeSaveIngressRecovery.SameWorkFrame(afterHash, afterPath, current)) return null;
            var origin = before.Deserialize<SnapshotEnvelope>()!;
            return pickup is null
                ? CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(origin, current, terminal)
                : CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(origin, pickup.Produced, terminal,
                    pickup.Before, pickup.Item, current, home!);
        }
    }
}

static partial class Program
{
    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)?>
        ReviewFieldWorkDropAsync(HttpClient http, LiveTrainingOptions options, FieldWorkDrop work,
            JsonObject current, JsonObject plan, JsonObject queue, JsonObject ranking, string? depositHome = null)
    {
        if (!QueueReplanFilter.IsGlobalBaselineTeacher(options) || !options.UseDailyPlan ||
            options.UseTeacherPreferenceQueue || options.UsePrecompiledQueue || options.UseOwnedSupportingQueueBoundary ||
            !string.IsNullOrWhiteSpace(options.ExecutorOptionId) || ReadString(queue, "status") != "pending" ||
            QueueContainsRecoveryWork(queue) || ranking["native_festival_exit_wait"] is not null ||
            ranking["global_primary_budget_recovery"] is not null ||
            ranking["goal_resolution"] is not JsonObject resolution ||
            ReadString(resolution, "status") is not ("resolved" or "no_actionable_direction") ||
            ReadString(current, "state_hash") is not { Length: > 0 } hash || hash != ReadString(plan, "state_hash") ||
            hash != ReadString(queue, "state_hash") || hash != ReadString(resolution, "source_state_hash") ||
            (bool?)ranking["objective_continuation_filter"]?["active"] == true ||
            (bool?)ranking["objective_continuation_filter"]?["exclusive_recovery_override"] == true ||
            current.Deserialize<SnapshotEnvelope>(JsonOptions) is not { } snapshot || work.Match(snapshot, depositHome) is not { } drop)
            return null;
        var lease = SelectedQueueDecisionLease.Create(queue, ranking);
        return await CompileLocalDropAsync(http, options, snapshot, drop, plan, lease, beforeDeposit: depositHome is not null).ConfigureAwait(false);
    }
}
