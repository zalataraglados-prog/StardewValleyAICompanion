using System.Text.Json.Nodes;
using StardewAI.Core.Execution;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static string WithPlannedDayClose(string json, bool compareOptionalWork = false)
    {
        var request = JsonNode.Parse(json)!.AsObject();
        request["plan_day_close"] = true;
        if (compareOptionalWork) request["compare_optional_local_work"] = true;
        return request.ToJsonString(JsonOptions);
    }

    private static bool IsAutonomousHomeAction(JsonObject row) =>
        ReadString(row, "option_id") == "recovery.stabilize_day" &&
        ReadString(row, "kind") is "recovery_sleep_immediately" or "recovery_return_home" or "recovery_resume_sleep_prompt";

    private static bool ExhaustedDay(JsonObject plan) =>
        plan["candidate_audit"] is JsonArray audit && audit.All(node =>
            node?["reasons"] is JsonArray { Count: > 0 } reasons && reasons.All(r => r?.ToString() is
                "aggregate_time_budget_exceeded" or "aggregate_energy_budget_exceeded" or
                "aggregate_calendar_window_missed" or "aggregate_calendar_day_end_exceeded" or
                "aggregate_route_gate_window_missed" or "projected_social_schedule_conflict" or
                "optional_local_yield_no_space" or "optional_local_detour_deferred" or "planned_return_unverified" or "mine_stone_energy_cost_unavailable"));

    // No goal or continuation owns a speculative excursion. Keep real local
    // work (including unbound maintenance) but not travel just to fill time.
    private static bool HasWorkPurpose(JsonObject row, string[]? primary)
    {
        if (primary?.Contains(ReadString(row, "candidate_id"), StringComparer.Ordinal) == true) return true;
        if (ReadString(row, "option_id").StartsWith("minigame.", StringComparison.Ordinal)) return false;
        // The joint compiler owns dependencies such as a shop counter interaction
        // and the ready mail departure shared with a deferred purchase.
        if (primary is { Length: > 0 }) return true;
        return ReadString(row, "kind") is not ("route_connector_tile" or "move_to_tile" or "wait_ticks" or "interact_endpoint");
    }

    private static bool PlannedDispatchFits(JsonObject item, int time, bool recovery)
    {
        if (time < 600 || time >= (recovery ? GameClockBudgetPolicy.DayEndTime : 2400) || time % 100 >= 60 ||
            item["normalized_command"]?["parameters"] is not JsonArray parameters) return false;
        var bounds = parameters.OfType<JsonObject>()
            .Where(p => ReadString(p, "name") == PlannedDayClose.DispatchParameter).ToArray();
        var lower = parameters.OfType<JsonObject>()
            .Where(p => ReadString(p, "name") == PlannedDayClose.EarliestDispatchParameter).ToArray();
        var now = GameClockBudgetPolicy.ClockMinutesBetween(0, time);
        if (lower.Length > 0 && (lower.Length != 1 || !int.TryParse(ReadString(lower[0], "value"), out var opens) ||
            now < opens)) return false;
        return bounds is [var bound] && int.TryParse(ReadString(bound, "value"), out var lastStart) &&
            lastStart <= GameClockBudgetPolicy.ClockMinutesBetween(0, GameClockBudgetPolicy.DayEndTime)
                - (recovery ? 0 : GameClockBudgetPolicy.RecoverySafetyBufferMinutes) &&
            now <= lastStart;
    }
}
