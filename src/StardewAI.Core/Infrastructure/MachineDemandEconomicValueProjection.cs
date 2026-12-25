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
    public int ProcessMinutes => Outputs.Length > 0 ? Outputs.Max(o => o.ProcessMinutes) : 0;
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

        var rows = new List<MachineCycle>();
        foreach (var input in inputs)
        {
            if (input.Cycles == 0 && input.BatchSize > 0) continue;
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
            rows.Add(new MachineCycle(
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

    private static long? Marginal(MachineCycle[] jobs, MachineProcessingWindow window, int[] fleet, int owned)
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
        var schedule = MachineLoadSchedule.Create(jobs, window);
        return schedule?.Best(fleet, owned + 1) - schedule?.Best(fleet, owned);
    }
}
