using System;
using System.Collections.Generic;
using System.Linq;

namespace StardewAI.Core.Infrastructure;

internal sealed record MachineWindowCapacity(
    int CycleMinutes, int Capacity, int Deficit, int Additional, int Lead,
    bool OutsideHorizon = false, bool Unresolved = false)
{
    public static MachineWindowCapacity Measure(
        IEnumerable<MachineCycle> cycles, MachineProcessingWindow window, int[] fleet, int owned,
        bool workshop = false, bool calculateLead = true)
    {
        var work = cycles.Where(job => job.Cycles > 0 && job.Minutes > 0).ToArray();
        var available = window.NextLoad(window.Minutes);
        var jobs = work.Where(job => job.Minutes <= available).ToArray();
        if (jobs.Length == 0)
        {
            // Slow workshop work can outlive the diagnostic day. Preserve that
            // signal without crediting a completed batch or missing a firm deadline.
            var count = work.Sum(job => job.Cycles);
            var need = workshop ? Math.Max(0, count - owned) : 0;
            return new(work.Length == 0 ? 0 : work.Max(job => job.Minutes), 0, count, need, 0,
                OutsideHorizon: count > 0 && !workshop);
        }

        var total = jobs.Sum(job => job.Cycles);
        var duration = jobs[0].Minutes;
        if (jobs.All(job => job.Minutes == duration))
        {
            var capacity = fleet.Sum(m => window.CompleteLoads(m, duration));
            var perMachine = window.CompleteLoads(window.Minutes, duration);
            var deficit = Math.Max(0, total - capacity);
            var unmet = Math.Max(0L, deficit - (long)owned * perMachine);
            var additional = unmet == 0 ? 0 : 1 + (int)((unmet - 1) / perMachine);
            var fixedLead = Lead(additional, remaining => window.CompleteLoads(remaining, duration, unmet) == unmet);
            return new(duration, capacity, deficit, additional, fixedLead.GetValueOrDefault(),
                OutsideHorizon: jobs.Length < work.Length);
        }

        // For mixed loads, capacity is the number of actual jobs that fit.
        // There is no single cycle length to extrapolate beyond this inventory.
        var schedule = MachineLoadSchedule.Create(jobs, window);
        if (schedule?.Best(fleet, 0) is not long installed) return Unknown();
        var low = 0;
        var high = total;
        while (low < high)
        {
            var added = (low + high) / 2;
            if (schedule.Best(fleet, Math.Min(owned, total) + added) is not long done) return Unknown();
            if (done == total) high = added;
            else low = added + 1;
        }
        var lead = Lead(low, remaining => schedule.Best(fleet, owned, remaining) is long done ? done == total : null);
        return lead.HasValue
            ? new(0, (int)installed, total - (int)installed, low, lead.Value, OutsideHorizon: jobs.Length < work.Length)
            : Unknown();

        // If one more machine cannot clear the backlog even now, do not defer the first craft.
        int? Lead(int count, Func<int, bool?> possible) =>
            !calculateLead || count == 0 ? 0 : count > 1 ? window.Minutes : window.LatestBuildLead(possible);

        MachineWindowCapacity Unknown() => new(0, 0, total, 0, 0, Unresolved: true);
    }
}
