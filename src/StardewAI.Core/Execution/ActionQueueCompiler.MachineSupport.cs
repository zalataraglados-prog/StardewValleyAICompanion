using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    // Recompute from the snapshot, never trust the remaining quantities on the plan.
    internal sealed class MachineLoadBudget
    {
        private readonly Dictionary<int, long> inputs = new();
        private readonly Dictionary<string, long> spent = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> limits = new(StringComparer.Ordinal);

        internal bool TrySpend(int slot, string id, int units, int available,
            IReadOnlyDictionary<string, int> extras, IReadOnlyDictionary<string, int> supply)
        {
            var taken = inputs.GetValueOrDefault(slot) + units;
            if (taken > available) return false;
            foreach (var (item, amount) in extras)
            {
                var limit = Math.Min(limits.GetValueOrDefault(item, int.MaxValue), supply.GetValueOrDefault(item));
                if (spent.GetValueOrDefault(item) + amount + (item == id ? units : 0) > limit) return false;
            }
            if (limits.TryGetValue(id, out var total) && spent.GetValueOrDefault(id) + units > total) return false;
            foreach (var (item, amount) in extras)
            {
                limits[item] = Math.Min(limits.GetValueOrDefault(item, int.MaxValue), supply.GetValueOrDefault(item));
                spent[item] = spent.GetValueOrDefault(item) + amount;
            }
            inputs[slot] = taken;
            spent[id] = spent.GetValueOrDefault(id) + units;
            return true;
        }
    }

    private static bool MachineSupportContinuationMatches(
        SmallModelAction action,
        MachineSupportContinuation expected)
    {
        return MachineSupportIntentProjection.Parameters(expected)
            .All(parameter => string.Equals(
                ReadParameter(action, parameter.Name),
                parameter.Value,
                StringComparison.Ordinal));
    }

    private static bool MachineInputReservationMatches(
        SmallModelAction action,
        MachineInputMaterialReservationGuardResult guard,
        int? requiredCount)
    {
        return (!requiredCount.HasValue || ReadIntParameter(
                action,
                "machine_input_required_count") == requiredCount) &&
            string.Equals(
                ReadParameter(action, "commitment_ledger_id"),
                guard.LedgerId,
                StringComparison.Ordinal) &&
            ReadIntParameter(
                action,
                "commitment_ledger_revision") == guard.LedgerRevision &&
            string.Equals(
                ReadParameter(
                    action,
                    "material_reservation_guard_status"),
                guard.Status,
                StringComparison.Ordinal) &&
            string.Equals(
                ReadParameter(
                    action,
                    "material_reservation_ledger_id"),
                guard.LedgerId,
                StringComparison.Ordinal) &&
            ReadIntParameter(
                action,
                "material_reservation_ledger_revision") ==
                guard.LedgerRevision &&
            string.Equals(
                ReadParameter(
                    action,
                    "material_reservation_ids_json"),
                JsonSerializer.Serialize(guard.ReservationIds),
                StringComparison.Ordinal);
    }
}
