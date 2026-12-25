using System;
using System.Collections.Generic;
using System.Linq;

namespace StardewAI.Core.Infrastructure;

// Unit weights count feasible loads. Monetary weights price the same feasible schedules.
internal readonly record struct MachineCycle(int Cycles, int Minutes, long NetValuePerCycle = 1);

internal sealed class MachineLoadSchedule
{
    private readonly MachineProcessingWindow window;
    private readonly MachineCycle[] tasks;
    private readonly Dictionary<(uint, string), long> memo = new();

    private MachineLoadSchedule(MachineCycle[] tasks, MachineProcessingWindow window)
    {
        this.tasks = tasks;
        this.window = window;
    }

    public static MachineLoadSchedule? Create(MachineCycle[] jobs, MachineProcessingWindow window)
    {
        if (jobs.Sum(job => (long)job.Cycles) > 32) return null;
        var tasks = jobs.OrderByDescending(job => job.NetValuePerCycle)
            .SelectMany(job => Enumerable.Repeat(job, job.Cycles)).ToArray();
        return new(tasks, window);
    }

    public static long? BestReturn(MachineCycle[] jobs, MachineProcessingWindow window,
        int[] fleet, int owned, int extraMinutes = 0)
    {
        if (jobs.Length == 0) return 0;
        var duration = jobs[0].Minutes;
        if (jobs.Any(j => j.Minutes != duration))
            return Create(jobs, window)?.Best(fleet, owned, extraMinutes);

        var count = jobs.Sum(j => (long)j.Cycles);
        long capacity = fleet.Sum(m => (long)window.CompleteLoads(m, duration, count)) +
            (long)owned * window.CompleteLoads(window.Minutes, duration, count) +
            window.CompleteLoads(extraMinutes, duration, count);
        long value = 0;
        foreach (var job in jobs.OrderByDescending(j => j.NetValuePerCycle))
        {
            var take = Math.Min(capacity, job.Cycles);
            value = checked(value + checked(take * job.NetValuePerCycle));
            capacity -= take;
            if (capacity == 0) break;
        }
        return value;
    }

    public long? Best(int[] fleet, int owned, int? extra = null)
    {
        var slots = fleet.Concat(Enumerable.Repeat(window.Minutes, Math.Min(owned, tasks.Length)));
        if (extra.HasValue) slots = slots.Append(extra.Value);
        var remaining = slots.Select(window.NextLoad).Where(m => m > 0)
            .OrderByDescending(m => m).Take(tasks.Length).ToArray();
        var pending = uint.MaxValue >> (32 - tasks.Length);
        return Best(pending, remaining);
    }

    private long? Best(uint pendingLoads, int[] remaining)
    {
        if (pendingLoads == 0 || remaining.Length == 0 || remaining[0] == 0) return 0;
        var key = (pendingLoads, string.Join(",", remaining));
        if (memo.TryGetValue(key, out var found)) return found;
        if (memo.Count >= 4096) return null;
        long best = 0;
        // An earlier free slot never delays a load. Try each duration there:
        // a short batch before a long overnight one can beat profit order.
        var tried = new HashSet<int>();
        for (var i = 0; i < tasks.Length; ++i)
        {
            var bit = 1u << i;
            var task = tasks[i];
            if ((pendingLoads & bit) == 0 || task.Minutes > remaining[0] || !tried.Add(task.Minutes)) continue;
            var after = (int[])remaining.Clone();
            after[0] = window.NextLoad(after[0] - task.Minutes);
            Array.Sort(after, (a, b) => b.CompareTo(a));
            if (Best(pendingLoads ^ bit, after) is not long tail) return null;
            best = Math.Max(best, checked(tail + task.NetValuePerCycle));
        }
        memo[key] = best;
        return best;
    }
}
