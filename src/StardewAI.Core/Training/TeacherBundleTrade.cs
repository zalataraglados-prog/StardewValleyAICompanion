using System;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.Training;

// Only the autonomous producer issues this parameter. A dedicated collection
// order or manual trade remains subject to its own existing contract.
public static class TeacherBundleTrade
{
    public const string Marker = "teacher_bundle_surplus";

    internal static string Stamp(string hash, StrategyCommitmentLedger ledger) =>
        FormattableString.Invariant($"{hash}:{ledger.LedgerId}:{ledger.Revision}");

    internal static SmallModelActionParameter Proof(string stamp, string item, int slot, int quantity, bool shipping) =>
        new() { Name = Marker, Value = FormattableString.Invariant($"{stamp}:{shipping}:{slot}:{quantity}:{item}") };

    internal static bool Matches(PolicyEventCandidatePrediction row, string hash, StrategyCommitmentLedger? ledger) =>
        row.Parameters?.Any(p => p.Name == Marker) != true ||
        ledger is not null && row.SlotIndex is int slot &&
        row.Parameters.Where(p => p.Name == Marker).ToArray() is [var proof] &&
        proof.Value == Proof(Stamp(hash, ledger), row.QualifiedItemId, slot, row.Quantity,
            row.OptionId == "economy.ship_items").Value;

    internal static bool Matches(string option, SmallModelActionParameter[] parameters,
        string hash, StrategyCommitmentLedger? ledger, SnapshotEnvelope? current = null, StrategyCommitmentRead? read = null)
    {
        string? Unique(string name) => parameters.Where(p => p.Name == name).ToArray() is [var p] ? p.Value : null;
        if (ledger is null || option is not ("executor.ship_inventory_item_to_bin" or "executor.sell_shop_item") ||
            !int.TryParse(Unique("slot_index"), out var slot) || slot < 0 ||
            !int.TryParse(Unique("quantity"), out var amount) || amount <= 0 ||
            Unique("qualified_item_id") is not { Length: > 0 } item ||
            Unique(Marker) != Proof(Stamp(hash, ledger), item, slot, amount,
                option == "executor.ship_inventory_item_to_bin").Value)
            return false;
        if (current is null) return true;

        // Walking to the bin can change the state hash. Check the current free
        // quantity rather than either trusting the old stock or vetoing movement.
        var budget = TeacherProductionTradeBudget.Create(current, ledger,
            StorageExpansionDemandProjection.Evaluate(current), read);
        return budget?.BundleSurplus(item, slot, amount, option == "executor.ship_inventory_item_to_bin") == true;
    }
}
