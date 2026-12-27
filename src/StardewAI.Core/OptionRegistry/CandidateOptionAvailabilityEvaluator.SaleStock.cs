using System;
using System.Linq;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    private static SaleStockBudget? ReadSaleStockBudget(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        StrategyCommitmentRead? read)
    {
        if (ledger is null || PlayerMaterialClaimScope.Read(ledger, snapshot) is not { } scope) return null;
        if (snapshot.SaveId.Status != FieldStatus.Available || snapshot.PlayerId.Status != FieldStatus.Available ||
            ledger.SaveId != snapshot.SaveId.Value || ledger.PlayerId != snapshot.PlayerId.Value ||
            !StrategyCommitmentRead.IsCurrent(snapshot, ledger, read) || !MaterialInventoryGraphReader.TryRead(snapshot, out var graph) ||
            graph!.PlayerId.ToString(System.Globalization.CultureInfo.InvariantCulture) != ledger.PlayerId)
            return new(ledger.PlayerId, scope, null);
        return new(ledger.PlayerId, scope, new MaterialSupplyProjection().Project(graph, ledger.MaterialReservations));
    }

    private sealed class SaleStockBudget
    {
        private readonly string playerNode;
        private readonly MaterialSupplyProjectionResult? supply;
        private readonly PlayerMaterialClaimScope scope;
        internal SaleStockBudget(string playerId, PlayerMaterialClaimScope scope, MaterialSupplyProjectionResult? supply)
        { playerNode = "player:" + playerId; this.scope = scope; this.supply = supply; }
        internal string BlockingReason => supply?.Status == "available" ? scope.Reserved : scope.Unavailable;

        internal int AvailableQuantity(int slot, string itemId, int physicalQuantity)
        {
            if (!scope.Guards(slot)) return physicalQuantity;
            if (supply?.Status != "available") return 0;
            var rows = supply.Slots.Where(row => row.NodeId == playerNode && row.SlotIndex == slot && row.QualifiedItemId == itemId).ToArray();
            return rows is [var row] && row.Stack == physicalQuantity ? row.AvailableQuantity : 0;
        }

        internal void LimitSale(EconomicCandidate candidate)
        {
            var fullStack = candidate.Quantity;
            var quantity = candidate.SlotIndex.HasValue ?
                AvailableQuantity(candidate.SlotIndex.Value, candidate.QualifiedItemId, candidate.Quantity) : 0;
            candidate.Quantity = quantity;
            candidate.TotalValue = checked(quantity * candidate.UnitPrice);
            // Ordinary shop dispatch binds the entire stack. Keep the surplus
            // visible, but never send a partial stack to that click handler.
            // Dedicated crop preparation has its own split/transfer contract.
            if (quantity > 0 && (quantity == fullStack || !scope.HasOtherClaim(candidate.SlotIndex!.Value))) return;
            candidate.Available = false;
            var reason = quantity > 0 ? "sell_reserved_stack_requires_split" : BlockingReason;
            candidate.BlockReasons = candidate.BlockReasons.Concat(new[] { reason }).Distinct(StringComparer.Ordinal).ToArray();
        }
    }
}
