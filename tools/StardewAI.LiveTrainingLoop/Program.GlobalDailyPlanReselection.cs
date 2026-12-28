using System.Text.Json.Nodes;
using StardewAI.Contracts.Goals;
using StardewAI.Core.Goals;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static string[]? NextGlobalDailyExcludedDirections(
        LiveTrainingOptions options, string stateHash, JsonObject? resolution,
        string[]? primary, JsonObject plan, JsonObject? queue, bool allSuppressed,
        string[] excluded)
    {
        if (!options.ContinueGlobalDailyPlanAfterCropTeacherRun || !options.UseJointDailyCalendar ||
            !GrandpaEvaluationGoalDefinition.IsMaximumScoreGoal(options.Goal) || primary is null ||
            ReadString(resolution, "status") != "resolved" ||
            ReadString(resolution, "source_state_hash") != stateHash ||
            !(queue is null
                ? !string.IsNullOrEmpty(stateHash) && ReadString(plan, "state_hash") == stateHash &&
                    plan["steps"] is JsonArray { Count: 0 }
                : IsPinnedEmptyDailyCompile(stateHash, plan, queue)))
            return null;
        var direction = ReadString(resolution, "direction_id");
        if (excluded.Contains(direction, StringComparer.Ordinal) ||
            !GrandpaDirectionCatalog.Entries.Any(entry => entry.DirectionId == direction))
            return null;
        var exhausted = primary.Length == 0 && allSuppressed;
        if (primary.Length > 0 && plan["candidate_audit"] is JsonArray audit)
        {
            exhausted = primary.All(id =>
            {
                var rows = audit.OfType<JsonObject>().Where(row => ReadString(row, "candidate_id") == id).ToArray();
                return rows is [var row] && ReadString(row, "decision") == "skipped" &&
                    row["reasons"] is JsonArray { Count: > 0 } reasons &&
                    reasons.All(reason => reason?.ToString() is
                        "aggregate_time_budget_exceeded" or "aggregate_energy_budget_exceeded" or
                        "aggregate_calendar_window_missed" or "aggregate_route_gate_window_missed" or
                        "projected_social_schedule_conflict" or "planned_return_unverified");
            });
        }
        // Each direction is considered at most once on this exact snapshot.
        return exhausted ? excluded.Append(direction).ToArray() : null;
    }
}
