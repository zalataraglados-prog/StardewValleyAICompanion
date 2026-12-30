using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;

namespace StardewAI.LiveTrainingLoop;

// The comparison is spent at selection, even if no command gets dispatched.
// Only the immediately following observation can earn another comparison.
public sealed class SocialGateWorkReview
{
    private sealed record Attempt(int Iteration, string Day, string Source, string Candidate, bool Managed);
    private sealed record Progress(string Save, string Player, int StartTime, long EndTick, string EndHash, string? AfterPath);

    private Attempt? attempt;
    private Progress? progress;

    public void Restore(string day, string source, string candidate)
    {
        // Reopening a lease is not a completion. Keep proof only when this
        // process just accepted this exact selection.
        if (attempt is not { Managed: true } job || job.Day != day || job.Source != source || job.Candidate != candidate)
            Select(day, -1, source, candidate, managed: true);
    }

    public void Select(string day, int iteration, string source, string candidate, bool managed)
    {
        attempt = new(iteration, day, source, candidate, managed);
        progress = null;
    }

    public bool CanCompare(string day, int iteration, JsonObject frame, int clock, string? managedHead = null)
    {
        if (string.IsNullOrWhiteSpace(day)) return false;
        if (attempt is null || attempt.Day != day) return true;
        if (progress is not { } done || iteration != attempt.Iteration + 1 || clock <= done.StartTime ||
            Field(frame, "save_id") != done.Save || Field(frame, "player_id") != done.Player) return false;
        if (attempt.Managed) return managedHead == done.EndHash;
        return managedHead is null && frame["state_hash"]?.ToString() is { Length: > 0 } hash &&
            hash != attempt.Source && Tick(frame, "game_tick") is long tick &&
            (tick > done.EndTick || tick == done.EndTick && (hash == done.EndHash || SameObservation(done, frame)));
    }

    // The next read can refresh terrain speed without advancing a game tick.
    // Only reopen the comparison. The plan still uses the new observation.
    private static bool SameObservation(Progress done, JsonObject frame)
    {
        if (string.IsNullOrEmpty(done.AfterPath)) return false;
        try
        {
            return frame.Deserialize<SnapshotEnvelope>() is { } live &&
                NativeSaveIngressRecovery.SameWorkFrame(done.EndHash, done.AfterPath, live);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public void Observe(int iteration, JsonObject source, int clock, JsonObject queue, JsonObject receipt, bool managed)
    {
        if (attempt is not { } job || job.Iteration != iteration || job.Managed != managed ||
            job.Candidate.Length == 0 || job.Source.Length == 0 || clock <= 0 ||
            source["state_hash"]?.ToString() != job.Source || QueueReplanFilter.SnapshotDayKey(source) != job.Day ||
            Field(source, "save_id") is not { Length: > 0 } save || Field(source, "player_id") is not { Length: > 0 } player ||
            queue["state_hash"]?.ToString() != job.Source || queue["queue_id"]?.ToString() is not { Length: > 0 } id ||
            queue["items"] is not JsonArray { Count: > 0 } items) return;

        if (receipt["objective_continuation"] is not null || receipt["status"]?.ToString() != "applied" ||
            receipt["selected_queue_candidate_completed"]?.GetValue<bool>() != true ||
            receipt["dispatch_gate_replan_count"]?.GetValue<int>() is > 0 ||
            receipt["step_results"] is not JsonArray results || results.Count != items.Count ||
            receipt["after_state_hash"]?.ToString() is not { Length: > 0 } end || end == job.Source ||
            Tick(source, "game_tick") is not long start || Tick(receipt, "after_game_tick") is not long tick || tick <= start)
            return;

        // Ordinary execution can omit the aggregate receipt. The managed
        // owner always requires it in addition to the physical step journal.
        if ((managed || receipt["schema_version"]?.ToString() == "queue_execution_receipt.v1") &&
            (receipt["queue_id"]?.ToString() != id || receipt["source_state_hash"]?.ToString() != job.Source ||
             receipt["selected_candidate_id"]?.ToString() != job.Candidate || receipt["success"]?.GetValue<bool>() != true ||
             receipt["after_snapshot_fresh"]?.GetValue<bool>() != true || receipt["queue_progress_verified"]?.GetValue<bool>() != true ||
             receipt["selected_candidate_completed"]?.GetValue<bool>() != true)) return;

        var steps = results.OfType<JsonObject>().ToArray();
        if (steps.Length != items.Count || !QueueExecutionReceiptClassifier.Classify(steps).Success ||
            steps[^1]["after_state_hash"]?.ToString() != end || steps[^1]["option_id"]?.ToString() == "executor.move_to_tile")
            return;
        var expected = job.Source;
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (items[i] is not JsonObject item || item["queue_item_id"]?.ToString() is not { Length: > 0 } key ||
                step["queue_id"]?.ToString() != id || step["queue_item_id"]?.ToString() != key ||
                step["compiled_command_state_hash"]?.ToString() != job.Source ||
                step["effective_selected_candidate_id"]?.ToString() != job.Candidate ||
                step["option_id"]?.ToString() is not { Length: > 0 } option || option != item["option_id"]?.ToString() ||
                step["before_state_hash"]?.ToString() != expected ||
                step["after_state_hash"]?.ToString() is not { Length: > 0 } next || next == expected ||
                step["queue_replan_applied"]?.GetValue<bool>() == true) return;
            expected = next;
        }
        progress = new(save, player, clock, tick, end, managed ? null : receipt["after_snapshot_path"]?.ToString());
    }

    private static string? Field(JsonObject frame, string name) => frame[name]?["value"]?.ToString();
    private static long? Tick(JsonObject row, string name) =>
        long.TryParse(row[name]?.ToString(), out var value) ? value : null;
}
