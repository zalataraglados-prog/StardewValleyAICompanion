using System;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Infrastructure;

// Native machines advance through the night. Only starting a fresh load needs the player.
internal readonly record struct MachineProcessingWindow(int Minutes, int? StartMinute)
{
    internal const int FullGameDayMinutes = 1600;
    private const int Morning = 600;
    private static readonly int AwakeMinutes =
        GameClockBudgetPolicy.ClockMinutesBetween(Morning, GameClockBudgetPolicy.DayEndTime);

    public static MachineProcessingWindow Create(int? clock, int daysToHarvest, bool hasBacklog)
    {
        int? start = clock.HasValue
            ? GameClockBudgetPolicy.ClockMinutesBetween(Morning, clock.Value)
            : null;
        var length = daysToHarvest switch
        {
            > 0 => (int)Math.Min(int.MaxValue, (long)daysToHarvest * FullGameDayMinutes - (start ?? 0)),
            < 0 when hasBacklog => FullGameDayMinutes,
            _ => 0
        };
        return new(length, start);
    }

    // All fleet slots use the same deadline. Keep the remaining minutes after a
    // busy period or completed batch, waiting for morning only if another load is needed.
    public int NextLoad(int remaining)
    {
        if (StartMinute is null || remaining <= 0) return 0;
        var phase = Phase(remaining);
        return phase < AwakeMinutes ? remaining : Math.Max(0, remaining - (FullGameDayMinutes - phase));
    }

    public int CompleteLoads(int remaining, int duration, long limit)
    {
        var count = 0;
        remaining = NextLoad(remaining);
        while (remaining >= duration && count < limit)
        {
            // Count all starts before 02:00 at once. The last may finish asleep.
            var starts = 1 + (AwakeMinutes - 1 - Phase(remaining)) / duration;
            var loads = (int)Math.Min(limit - count, Math.Min(starts, remaining / duration));
            count += loads;
            remaining = NextLoad(remaining - loads * duration);
        }
        return count;
    }

    private int Phase(int remaining) =>
        (int)(((long)StartMinute.GetValueOrDefault() + Minutes - remaining) % FullGameDayMinutes);
}
