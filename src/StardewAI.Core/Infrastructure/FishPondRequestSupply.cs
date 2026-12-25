using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class FishPondRequestSupply
{
    internal static bool TrySelect(string slots, string item, int quantity, StrategyCommitmentLedger? ledger,
        out string counts)
    {
        counts = string.Empty;
        int Available(int index, int stack)
        {
            if (ledger is null) return stack;
            var held = ledger.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active &&
                r.NodeId == "player:" + ledger.PlayerId && r.SlotIndex == index).ToArray();
            if (held.Any(r => r.QualifiedItemId != item || r.Quantity <= 0)) return 0;
            return (int)Math.Max(0L, stack - held.Sum(r => (long)r.Quantity));
        }

        if (!FishPondRequestAllocation.TryBind(slots, item, quantity, null, out var plan, Available))
            return false;
        counts = JsonSerializer.Serialize(plan.Select(row => row.Take));
        return true;
    }

    internal static bool Allows(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger, SmallModelAction action)
    {
        var item = ReadParameter(action, "qualified_item_id");
        if (action.Parameters.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Any(g => g.Count() > 1 && g.Key.ToLowerInvariant() is ("qualified_item_id" or "quantity" or
                    "request_item_toolbar_slots_json" or FishPondRequestAllocation.CountsParameter)) ||
            !FishPondRequestAllocation.TryBind(ReadParameter(action, "request_item_toolbar_slots_json"), item,
                ReadIntParameter(action, "quantity"), ReadParameter(action, FishPondRequestAllocation.CountsParameter),
                out var plan)) return false;
        var inventory = snapshot is null ? null : ReadStateFieldValue(snapshot, "player", "inventory");
        foreach (var row in plan.Where(row => row.Take > 0))
        {
            if (inventory is { ValueKind: JsonValueKind.Array })
            {
                var matches = inventory.Value.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object &&
                    NullableReadInt(i, "slot_index") == row.Slot).ToArray();
                if (matches is not [var actual] || ReadString(actual, "qualified_item_id") != item ||
                    ReadInt(actual, "stack") != row.Stack || ReadBool(actual, "is_empty")) return false;
            }
            if (!DonationMaterialSupply.Allows(snapshot, ledger, row.Slot, item, row.Stack, row.Take))
                return false;
        }
        return true;
    }
}
