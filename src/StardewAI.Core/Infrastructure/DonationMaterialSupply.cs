using System;
using System.Globalization;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class DonationMaterialSupply
{
    internal static bool IsDonation(string optionId, Func<string, string?> read) =>
        optionId == "executor.donate_community_center_item" ||
        optionId == "executor.traverse_connector" &&
        read("continuation.option_id") == "community_center.donate_bundle_items" &&
        !string.IsNullOrEmpty(read("continuation.bundle_ingredient_index"));

    internal static bool AllowsCommand(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger,
        string optionId, SmallModelActionParameter[] parameters)
    {
        var prefix = optionId == "executor.traverse_connector" ? "continuation." : "";
        return Allows(snapshot, ledger, ReadIntParameter(parameters, prefix + "inventory_slot_index"),
            ReadParameter(parameters, prefix + "qualified_item_id"), ReadIntParameter(parameters, prefix + "expected_stack_before"),
            ReadIntParameter(parameters, prefix + "required_stack"), ReadIntParameter(parameters, prefix + "expected_item_quality"));
    }

    // The native click consumes the quoted quantity from this stack. A matching
    // goal alone grants no right to use another decision's reservation.
    internal static bool Allows(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger,
        int? slot, string? item, int? stack, int? quantity, int? quality = null)
    {
        if (ledger is null || !ledger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active))
            return true;
        if (slot is null or < 0 || string.IsNullOrWhiteSpace(item) || string.IsNullOrWhiteSpace(ledger.PlayerId) ||
            snapshot is not null && (ledger.SaveId != StrategyCommitmentLedgerSupport.SaveId(snapshot) ||
                ledger.PlayerId != StrategyCommitmentLedgerSupport.PlayerId(snapshot)))
            return false;

        var node = "player:" + ledger.PlayerId;
        var claims = ledger.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == node && r.SlotIndex == slot).ToArray();
        if (claims.Length == 0) return true;
        if (stack is null or < 1 || quantity is null or < 1 ||
            claims.Any(r => r.QualifiedItemId != item || r.Quantity <= 0)) return false;

        if (snapshot is null)
            return (long)stack.Value - claims.Sum(r => (long)r.Quantity) >= quantity.Value;

        if (!MaterialInventoryGraphReader.TryRead(snapshot, out var graph) || graph is null ||
            graph.PlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId) return false;
        var supply = new MaterialSupplyProjection().Project(graph, claims);
        return supply.Status == "available" && supply.Slots.Any(row => row.NodeId == node &&
            row.SlotIndex == slot && row.QualifiedItemId == item && row.Stack == stack &&
            row.AvailableQuantity >= quantity.Value) &&
            (!quality.HasValue || graph.InventoryNodes.Where(n => n.NodeId == node).SelectMany(n => n.Slots)
                .Any(row => row.SlotIndex == slot && row.Quality == quality.Value));
    }
}
