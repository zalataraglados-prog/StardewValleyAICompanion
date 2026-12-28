using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class QueueExecutionReceiptValidator
{
    private const string AttemptLimit = "max_queue_item_attempts_reached";

    // The item cap stops the loop before refresh. A single deferred purchase wait
    // can still prove clock progress, never a retry, payment or completed decision.
    private static bool IsLimitedSeedPurchaseWait(QueueExecutionReceiptEnvelope receipt,
        ContinuationState? state, SnapshotEnvelope before, SnapshotEnvelope after) =>
        receipt is { Status: "applied", Success: false, SelectedCandidateCompleted: false,
            AfterSnapshotFresh: true, MaxQueueItemAttempts: 1, ExecutedItemCount: 1,
            PlannedItemCount: 1, StepResults: [{ OptionId: "executor.wait_ticks", QueueItemCount: 1 }] } &&
        state is { QueueProgressVerified: true, PrimitiveVerificationStatus: "verified",
            RetryNextIteration: false, QueueReplanStopReason: AttemptLimit,
            HasActiveObjectiveContinuation: true, ObjectiveCompleted: false, DecisionComplete: false,
            CompletedObjectiveCount: 0, ResumeIndex: 0, BoundLimitedPurchaseWait: true } &&
        WaitBoundary(before) is { } start && WaitBoundary(after) is { } end &&
        start.Position == end.Position && end.Time > start.Time;

    private static ((string Map, int X, int Y) Position, int Time)? WaitBoundary(SnapshotEnvelope snapshot)
    {
        int? Number(string domain, string field) =>
            SnapshotValueReader.TryReadStrictStateFieldValue(snapshot, domain, field, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

        return SnapshotValueReader.TryReadStrictStateFieldValue(snapshot, "player", "location_id", out var location) &&
            location.ValueKind == JsonValueKind.String && location.GetString() is { } map &&
            !string.IsNullOrWhiteSpace(map) && Number("player", "tile_x") is int x &&
            Number("player", "tile_y") is int y && Number("time", "time") is int time &&
            snapshot.InGameTime.Status == FieldStatus.Available && snapshot.InGameTime.Value == time
            ? ((map, x, y), time) : null;
    }

    private static bool MatchesLimitedPurchaseWait(JsonElement root, JsonElement active, ActionQueueEnvelope queue)
    {
        static bool False(JsonElement element, string name) => TryBool(element, name, out var flag) && !flag;
        static bool AbsentOrFalse(JsonElement element, string name) =>
            !element.TryGetProperty(name, out _) || False(element, name);

        static bool NoInterrupt(JsonElement element) =>
            False(element, "queue_replan_applied") && AbsentOrFalse(element, "selected_queue_redecision_required") &&
            AbsentOrFalse(element, "selected_queue_candidate_completed") &&
            AbsentOrFalse(element, "product_replan_required") &&
            AbsentOrFalse(element, "selected_queue_continuation_retry_next_iteration");

        if (queue.Items is not [{ OptionId: "executor.wait_ticks", NormalizedCommand:
                { OptionId: "executor.wait_ticks", Parameters: { } parameters } }] ||
            !TryString(root, "selected_candidate_id", out var selected) ||
            !TryString(root, "selected_queue_resume_candidate_id", out var resume) || resume != selected ||
            !TryInt(root, "selected_queue_candidate_count", out var count) || count != 1 ||
            !False(root, "success") || !False(root, "selected_candidate_completed") ||
            !NoInterrupt(root) || !False(root, "objective_continuation_suppressed_until_day_change") ||
            !root.TryGetProperty("step_results", out var steps) || steps.ValueKind != JsonValueKind.Array ||
            steps.GetArrayLength() != 1 || steps[0].ValueKind != JsonValueKind.Object)
            return false;

        var step = steps[0];
        if (!TryString(step, "effective_queue_id", out var queueId) || queueId != queue.QueueId ||
            step.TryGetProperty("queue_id", out _) && (!TryString(step, "queue_id", out var original) || original != queueId) ||
            !TryString(step, "effective_selected_candidate_id", out var candidate) || candidate != selected ||
            !TryInt(step, "effective_selected_queue_index", out var index) || index != 0 ||
            !TryString(step, "queue_replan_stop_reason", out var reason) || reason != AttemptLimit ||
            !NoInterrupt(step) ||
            !TryString(active, "kind", out var kind) || kind != "economy_purchase" ||
            !TryString(active, "option_id", out var option) || option != "economy.buy_supplies")
            return false;

        // Compare the actual lease with the compiled command, including the final
        // destination (which need not equal either the origin or the next hop).
        string[] fields = ["option_id", "target_location", "shop_id", "item_id", "qualified_item_id",
            "stock_id", "output_stack_per_purchase", "output_quality", "max_unit_price", "quantity"];
        return active.EnumerateObject().Count() == fields.Length + 1 &&
            parameters.Any(p => p.Name == "precondition" && p.Value == "candidate_id:" + selected) &&
            parameters.Any(p => p.Name == "precondition" && p.Value == "timeline_status:deferred") &&
            fields.All(name => TryString(active, name, out var value) &&
                parameters.Where(p => p.Name == "continuation." + name).Select(p => p.Value).SequenceEqual([value]));
    }
}
