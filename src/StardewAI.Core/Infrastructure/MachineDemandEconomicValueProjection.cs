using System;
using System.Collections.Generic;
using System.Linq;

namespace StardewAI.Core.Infrastructure;

internal sealed record PotentialMachineDemandInput(
    string QualifiedItemId,
    string ItemId,
    int Stack,
    bool UnitSalePriceKnown,
    int UnitSalePrice,
    PredictedMachineDemandOutput[] Outputs,
    int? StorePrice = null)
{
    // A native drop-in uses one stack. Remainders in other slots or grades
    // are not an authorized load, even when the item id is identical.
    public int BatchSize => Outputs.Length > 0 && Outputs[0].RequiredCount > 0 &&
        Outputs.All(o => o.RequiredCount == Outputs[0].RequiredCount) ? Outputs[0].RequiredCount : 0;
    public int Cycles => BatchSize is > 0 and var size ? Stack / size : 0;
}

internal sealed record PredictedMachineDemandOutput(
    string QualifiedItemId,
    string ItemId,
    string PreserveType,
    string PreservedItemId,
    string[] ContextTags,
    int ProcessMinutes,
    int AdditionalConsumedItemCount,
    string TrainingEligibilityStatus,
    bool SalePriceKnown,
    int UnitSalePrice,
    int Stack,
    int RequiredCount,
    int? StorePrice = null);

internal sealed record MachineDemandEconomicValue(
    string Status,
    int BacklogNetValue,
    int CapacityDeficitNetValue);

internal static class MachineDemandEconomicValueProjection
{
    public static MachineDemandEconomicValue Evaluate(
        IReadOnlyCollection<PotentialMachineDemandInput> inputs,
        MachineProcessingWindow window,
        int[] fleetMinutes,
        int inventoryMachines,
        bool noAdditionalConsumedItems,
        bool useStorePrices = false)
    {
        if (!noAdditionalConsumedItems)
        {
            return new(
                "incomplete_additional_consumed_material_value",
                0,
                0);
        }

        if (inputs.Count == 0)
        {
            return new(
                "not_applicable_no_current_input_backlog",
                0,
                0);
        }

        var rows = new List<EconomicInputRow>();
        foreach (var input in inputs)
        {
            if (useStorePrices ? input.StorePrice is null : !input.UnitSalePriceKnown)
            {
                return new(
                    "incomplete_input_sale_value",
                    0,
                    0);
            }
            if (input.Outputs.Length == 0 ||
                input.Outputs.Any(output =>
                    (useStorePrices ? output.StorePrice is null : !output.SalePriceKnown) ||
                    output.Stack <= 0 ||
                    output.RequiredCount <= 0 || output.AdditionalConsumedItemCount > 0))
            {
                return new(
                    "incomplete_output_sale_value_or_ambiguous_context",
                    0,
                    0);
            }

            var outcomes = input.Outputs
                .Select(output => new
                {
                    OutputTotalValue =
                        (long)(useStorePrices ? output.StorePrice!.Value : output.UnitSalePrice) * output.Stack,
                    InputTotalValue =
                        (long)(useStorePrices ? input.StorePrice!.Value : input.UnitSalePrice) *
                        output.RequiredCount,
                    output.RequiredCount,
                    output.ProcessMinutes
                })
                .Distinct()
                .ToArray();
            if (outcomes.Length != 1)
            {
                return new(
                    "incomplete_output_sale_value_or_ambiguous_context",
                    0,
                    0);
            }

            var outcome = outcomes[0];
            rows.Add(new EconomicInputRow(
                input.Cycles,
                outcome.ProcessMinutes,
                outcome.OutputTotalValue -
                outcome.InputTotalValue));
        }

        long backlogNet = 0;
        try
        {
            foreach (var row in rows)
            {
                backlogNet = checked(
                    backlogNet +
                    checked(row.NetValuePerCycle * row.Cycles));
            }
        }
        catch (OverflowException)
        {
            return Overflow();
        }

        // Keep the complete backlog diagnostic. Only the additional feasible
        // return of ONE machine may support the single craft being compiled.
        long deficitNet;
        try
        {
            if (window.StartMinute is null)
                return new("incomplete_machine_clock", checked((int)backlogNet), 0);
            var jobs = rows.Where(r => r.Cycles > 0 && r.NetValuePerCycle > 0 &&
                r.Minutes > 0 && r.Minutes <= window.Minutes).OrderByDescending(r => r.NetValuePerCycle).ToArray();
            if (Marginal(jobs, window, fleetMinutes, inventoryMachines) is not long gain)
                return new("incomplete_mixed_cycle_schedule", checked((int)backlogNet), 0);
            deficitNet = gain;
        }
        catch (OverflowException)
        {
            return Overflow();
        }

        if (backlogNet is > int.MaxValue or < int.MinValue ||
            deficitNet is > int.MaxValue or < int.MinValue)
        {
            return Overflow();
        }

        return new(
            deficitNet > 0
                ? "bounded_current_backlog_positive"
                : "bounded_current_backlog_nonpositive",
            (int)backlogNet,
            (int)deficitNet);
    }

    private static MachineDemandEconomicValue Overflow() => new(
        "blocked_economic_value_overflow",
        0,
        0);

    private sealed record EconomicInputRow(int Cycles, int Minutes, long NetValuePerCycle);

    private static long? Marginal(EconomicInputRow[] jobs, MachineProcessingWindow window, int[] fleet, int owned)
    {
        if (jobs.Length == 0) return 0;
        var count = jobs.Sum(j => (long)j.Cycles);
        var duration = jobs[0].Minutes;
        if (jobs.All(j => j.Minutes == duration))
        {
            var additional = window.CompleteLoads(window.Minutes, duration, count);
            long covered = fleet.Sum(m => (long)window.CompleteLoads(m, duration, count)) + (long)owned * additional;
            long gain = 0;
            foreach (var job in jobs)
            {
                var prior = Math.Min(covered, job.Cycles);
                covered -= prior;
                var take = (int)Math.Min(additional, job.Cycles - prior);
                gain = checked(gain + checked(take * job.NetValuePerCycle));
                additional -= take;
                if (additional == 0) break;
            }
            return gain;
        }

        // Mixed durations cannot be priced by sorting profits per cycle. Solve
        // the two small packing problems exactly or decline the support claim.
        var available = window.NextLoad(window.Minutes);
        if (available == 0 || owned + (long)fleet.Count(m => m >= window.Minutes) >= count) return 0;
        if (count > 32) return null;
        var tasks = jobs.SelectMany(j => Enumerable.Repeat(j, j.Cycles)).ToArray();
        var slots = fleet.Select(window.NextLoad).Concat(Enumerable.Repeat(available, owned)).OrderByDescending(m => m)
            .Take(tasks.Length).ToArray();
        var pending = uint.MaxValue >> (32 - tasks.Length);
        var memo = new Dictionary<(uint, string), long>();
        long? Best(uint pendingLoads, int[] remaining)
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
        return Best(pending, [available, .. slots]) - Best(pending, slots);
    }
}
