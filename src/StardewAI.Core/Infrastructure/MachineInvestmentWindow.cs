using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class MachineInvestmentWindow
{
    // Capture the economic proof's original clock before placement changes the source hash.
    public static bool TryBind(MachineSupportIntent intent, MachineSupportIntent? previous,
        SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger)
    {
        if (previous?.InvestmentEndMinute is not null)
        {
            intent.InvestmentStartMinute = previous.InvestmentStartMinute;
            intent.InvestmentEndMinute = previous.InvestmentEndMinute;
            return true;
        }
        var crafting = ReadStateFieldValue(snapshot, "player", "machine_crafting");
        // Legacy intent-only snapshots never supplied a craft projection.
        if (crafting is null) return true;
        if (crafting.Value.ValueKind != JsonValueKind.Object ||
            !crafting.Value.TryGetProperty("rows", out var recipes) || recipes.ValueKind != JsonValueKind.Array)
            return false;
        var rows = recipes.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object &&
            ReadString(r, "output_qualified_item_id") == intent.QualifiedItemId).ToArray();
        if (rows.Length != 1 || Now(snapshot, out _) is not long start) return false;
        var demand = MachineDemandProjectionEvaluator.Evaluate(snapshot, rows[0], ledger);
        intent.InvestmentStartMinute = start;
        intent.InvestmentEndMinute = start + demand.MinutesUntilNextArrival;
        return demand.MinutesUntilNextArrival > 0;
    }

    internal static long? Now(SnapshotEnvelope snapshot, out int? phase)
    {
        phase = MachineProcessingWindow.Create(SnapshotGameClockBudgetReader.CurrentTime(snapshot), -1, true).StartMinute;
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "time", "total_days"))) return null;
        var day = ReadStateFieldIntOptional(snapshot, "time", "total_days");
        return day >= 0 ? (long?)day * MachineProcessingWindow.FullGameDayMinutes + phase : null;
    }

    // Null denotes a legacy or non-economic intent. An empty set requires a fresh decision.
    public static HashSet<int>? ViableSlots(MachineSupportIntent? intent, SnapshotEnvelope snapshot,
        StrategyCommitmentLedger? ledger, JsonElement machine, List<MachineInvestmentBatch>? evidence = null)
    {
        if (intent?.InvestmentEndMinute is not long end) return null;
        var result = new HashSet<int>();
        if (intent.InvestmentReadyMinute.HasValue || intent.ProcessedInputValue < 0 ||
            intent.ProcessedInputValue >= intent.GrossBenefit ||
            Now(snapshot, out var phase) is not long now || intent.InvestmentStartMinute is not long start ||
            now < start || now >= end || end - now > int.MaxValue ||
            !machine.TryGetProperty("loadable_inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array)
            return result;

        var window = new MachineProcessingWindow((int)(end - now), phase);
        var probes = inputs.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object).ToArray();
        var free = MachineDemandProjectionEvaluator.FreeStacks(snapshot, ledger, probes, out _);
        var loads = new Dictionary<int, MachineCycle>();
        for (var i = 0; i < probes.Length; i++)
        {
            var row = probes[i];
            var slot = ReadInt(row, "slot_index", -1);
            var size = MachineSupportIntentProjection.RequiredInputCount(row);
            if (slot < 0 || size <= 0 || free[i] < size ||
                ReadString(row, "load_executor_status") != "covered_for_runtime_load" ||
                MachineSupportIntentProjection.CurrentInputNetValue(machine, row, true) is not int net || net <= 0)
                continue;
            var output = row.GetProperty("predicted_output");
            var minutes = ReadInt(output, "effective_minutes_until_ready");
            if (ReadString(output, "training_eligibility_status") != "exact_current_snapshot_probe_supported" ||
                minutes <= 0 || minutes > window.NextLoad(window.Minutes)) continue;
            loads[slot] = new(free[i] / size, minutes, net);
        }
        if (loads.Count == 0) return result;

        var machines = ReadStateFieldValue(snapshot, "farm", "machines");
        if (machines is not { ValueKind: JsonValueKind.Array }) return result;
        var fleet = machines.Value.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object &&
                ReadString(row, "qualified_item_id") == intent.QualifiedItemId &&
                (!string.Equals(ReadString(row, "location_id", "Farm"), intent.TargetLocationId, StringComparison.OrdinalIgnoreCase) ||
                 ReadInt(row, "tile_x", -1) != intent.TargetTileX || ReadInt(row, "tile_y", -1) != intent.TargetTileY))
            .Select(row => Math.Max(0, window.Minutes - (ReadBool(row, "ready_for_harvest") == true
                ? 0 : Math.Max(0, ReadInt(row, "minutes_until_ready"))))).ToArray();
        var owned = MachineDemandProjectionEvaluator.ReadInventorySameMachineCount(snapshot, intent.QualifiedItemId, ledger);
        try
        {
            if (MachineLoadSchedule.BestReturn(loads.Values.ToArray(), window, fleet, owned) is not long baseline)
                return result;
            var viable = new Dictionary<(int, long), bool>();
            foreach (var (slot, first) in loads)
            {
                var key = (first.Minutes, first.NetValuePerCycle);
                if (!viable.TryGetValue(key, out var allowed))
                {
                    // Consume exactly one batch and keep this machine occupied until it finishes.
                    var rest = loads.Select(pair => pair.Key == slot
                            ? first with { Cycles = first.Cycles - 1 } : pair.Value)
                        .Where(job => job.Cycles > 0).ToArray();
                    var tail = MachineLoadSchedule.BestReturn(rest, window, fleet, owned, window.Minutes - first.Minutes);
                    allowed = tail.HasValue && checked(tail.Value + first.NetValuePerCycle - baseline) >=
                        intent.GrossBenefit - intent.ProcessedInputValue;
                    viable[key] = allowed;
                }
                if (allowed) result.Add(slot);
            }
        }
        catch (OverflowException)
        {
            result.Clear();
        }
        if (evidence is not null)
        {
            foreach (var input in probes.Where(p => result.Contains(ReadInt(p, "slot_index", -1))))
            {
                var load = loads[ReadInt(input, "slot_index")];
                var output = input.GetProperty("predicted_output");
                if (!output.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) continue;
                var inputId = ReadString(input, "qualified_item_id");
                var outputId = ReadString(item, "qualified_item_id");
                var grade = ReadInt(input, "quality");
                var outputGrade = ReadInt(output, "quality");
                if (string.IsNullOrWhiteSpace(inputId) || string.IsNullOrWhiteSpace(outputId) ||
                    inputId == outputId || Count(snapshot, inputId, grade) is not long before) continue;
                evidence.Add(new(inputId, grade, MachineSupportIntentProjection.RequiredInputCount(input), before,
                    outputId, outputGrade, ReadInt(output, "stack"), null, load.Minutes, (int)load.NetValuePerCycle));
            }
        }
        return result;
    }

    internal static long? Count(SnapshotEnvelope snapshot, string id, int grade)
    {
        var slots = ReadStateFieldValue(snapshot, "player", "inventory");
        if (slots is not { ValueKind: JsonValueKind.Array } ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory"))) return null;
        long count = 0;
        foreach (var item in slots.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || ReadString(item, "qualified_item_id") != id) continue;
            var quality = ReadInt(item, "quality", -1);
            var stack = ReadInt(item, "stack");
            if (quality < 0 || stack <= 0) return null;
            if (quality == grade) count += stack;
        }
        return count;
    }
}
