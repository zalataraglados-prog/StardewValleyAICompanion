using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

// One joint compilation, not a persistent prediction about tomorrow's map.
// Compare each prefix plus its own escape. Only elapsed work is debited.
public sealed partial class PlannedDayClose(SnapshotEnvelope snapshot, int clock, StrategyCommitmentLedger? ledger = null)
{
    public const string ReserveParameter = "budget.planned_close_reserve";
    private const int SleepDebtStart = 2400;
    internal int MinutesUntilSleepDebt => GameClockBudgetPolicy.ClockMinutesBetween(clock, SleepDebtStart);

    public const string DispatchParameter = "budget.planned_close_latest_start";
    public const string EarliestDispatchParameter = "budget.route_gate_earliest_start";
    private readonly Dictionary<(string Map, int X, int Y), (int? Minutes, int Adjustment)> returns = new();
    private readonly bool tomorrowCommitted = ledger is not null &&
        ReadableStatus(ReadStateFieldStatus(snapshot, "time", "total_days")) &&
        ReadStateFieldIntOptional(snapshot, "time", "total_days") is int today && today is >= 0 and < int.MaxValue &&
        ledger.CropPlantingCommitments.Any(c => c.Status == StrategyCommitmentStatuses.Active &&
            (c.RequiredWateringTotalDays.Contains(today + 1) || c.HarvestTotalDays.Contains(today + 1)));

    public static bool IsHomeAction(PolicyEventCandidatePrediction row) =>
        row.OptionId == "recovery.stabilize_day" &&
        row.Kind is "recovery_sleep_immediately" or "recovery_return_home" or "recovery_resume_sleep_prompt";

    public static int AvailableMinutes(int time, PolicyEventCandidatePrediction[] rows) =>
        Math.Max(0, GameClockBudgetPolicy.ClockMinutesBetween(time, GameClockBudgetPolicy.DayEndTime) -
            (rows.Length > 0 && rows.All(IsHomeAction) ? 0 : GameClockBudgetPolicy.RecoverySafetyBufferMinutes));

    internal int? Reserve(PolicyEventCandidatePrediction row, List<SmallModelPlanStep> previous,
        SmallModelPlanStep[] work, bool waiting)
    {
        if (IsHomeAction(row)) return 0;
        var here = ReadStateFieldString(snapshot, "player", "location_id");
        var map = here;
        string Value(string name) => row.Parameters.FirstOrDefault(p => p.Name == name)?.Value ?? "";
        int? Number(string name) => int.TryParse(Value(name), out var n) ? n : null;
        (int X, int Y)? end;
        if (!waiting && row.Kind == "route_connector_tile")
        {
            var multi = Number(ConnectorRouteExecutionBudgetPolicy.FollowupMinutes) > 0 ||
                Number(ConnectorRouteExecutionBudgetPolicy.SocialFollowupMinutes) > 0;
            map = Value(multi ? "route.projected_end_map" : "expected_target_location");
            end = Number(multi ? "route.projected_end_x" : "expected_arrival_tile_x") is int ax &&
                Number(multi ? "route.projected_end_y" : "expected_arrival_tile_y") is int ay ? (ax, ay) : null;
        }
        else
        {
            var steps = previous.Concat(work).ToArray();
            end = PlanTileProjection.EndTile(snapshot, steps, steps.Length);
            if (end is null && work.LastOrDefault() is { } lastWork && AdjacentWorkApproach.Applies(lastWork) &&
                AdjacentWorkApproach.Read(lastWork) is { End: null } quote &&
                (quote.RefillWalkTiles is null || WateringRefill.HasSourcesProjection(snapshot))) return null;
            if (end is null && work.LastOrDefault()?.Kind == "interact")
            {
                // These actions stand next to the target; the object tile is not the origin.
                var last = steps[^1];
                var approach = PlanTileProjection.EndTile(snapshot, steps, steps.Length - 1);
                if (approach is { } tile && last.TargetTileX is int x && last.TargetTileY is int y &&
                    PlanTileProjection.Adjacent(tile.X, tile.Y, x, y))
                    end = tile;
            }
        }
        if (end is { } point && !string.IsNullOrWhiteSpace(map))
        {
            var minutes = HomeMinutes(map, point);
            if (minutes.HasValue)
            {
                // Midnight is the start of sleep debt, not a universal quitting time.
                // Keep full rest for a dated commitment, not a guessed crop/weather need.
                var rest = tomorrowCommitted ? GameClockBudgetPolicy.ClockMinutesBetween(SleepDebtStart,
                    GameClockBudgetPolicy.DayEndTime) - GameClockBudgetPolicy.RecoverySafetyBufferMinutes : 0;
                return minutes + Math.Max(0, rest);
            }
        }

        // Sparse historical sources cannot earn extra time. A known unreachable
        // exit is not evidence that a later home trip will become possible.
        if (end.HasValue && map == here && PlanTileProjection.RouteGrid(snapshot) is not null &&
            ReadStateFieldValue(snapshot, "current_location", "home_context") is not null &&
            ReadStateFieldValue(snapshot, "locations", "route_graph") is not null)
            return null;
        return Math.Max(0, AvailableMinutes(clock, []) -
            Math.Max(0, GameClockBudgetPolicy.ClockMinutesBetween(clock, GameClockBudgetPolicy.AutonomousRecoveryStartTime)));
    }

    internal int? HomeMinutes(string map, (int X, int Y) point, bool compareWork = false)
    {
        var key = (map, point.X, point.Y);
        if (!returns.TryGetValue(key, out var quote))
        {
            var minutes = ActionQueueCompiler.HomewardMinutes(snapshot, map, point.X, point.Y, out var adjustment);
            returns[key] = quote = (minutes, adjustment);
        }
        return quote.Minutes + (compareWork ? quote.Adjustment : 0);
    }

    internal static void Stamp(SmallModelPlanStep[] steps, int reserve, int candidateMinutes, bool home,
        (int? Earliest, int Latest) window)
    {
        int left = candidateMinutes;
        var cutoff = Math.Min(window.Latest, GameClockBudgetPolicy.ClockMinutesBetween(0, GameClockBudgetPolicy.DayEndTime)
            - (home ? 0 : GameClockBudgetPolicy.RecoverySafetyBufferMinutes) - reserve);
        foreach (var step in steps)
        {
            step.Parameters = [..step.Parameters,
                new() { Name = ReserveParameter, Value = reserve.ToString() },
                new() { Name = DispatchParameter, Value = (cutoff - left).ToString() }];
            if (window.Earliest is int opens && opens > left)
                step.Parameters = [..step.Parameters,
                    new() { Name = EarliestDispatchParameter, Value = (opens - left).ToString() }];
            left = Math.Max(0, left - (step.EstimatedMinutes ?? 0));
        }
    }
}
