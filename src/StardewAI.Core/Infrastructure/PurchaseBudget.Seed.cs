using System.Linq;
using StardewAI.Contracts.Strategy;

namespace StardewAI.Core.Infrastructure;

internal sealed partial class PurchaseBudget
{
    private bool seedDebited;

    // The marker belongs to the prepared one-click transaction. A matching goal, seed or
    // reservation ID on an ordinary shopping request is not a spending authorization.
    internal static bool FundedSeed(StrategyCommitmentLedger? source, SeedPurchaseBinding binding)
    {
        if (source is null || string.IsNullOrWhiteSpace(binding.CommitmentId) ||
            string.IsNullOrWhiteSpace(binding.ShopId) || string.IsNullOrWhiteSpace(binding.QualifiedItemId) ||
            binding.MaxUnitPrice <= 0) return false;
        var crops = source.CropPlantingCommitments.Where(c => c.CommitmentId == binding.CommitmentId).Take(2).ToArray();
        if (crops is not [var crop] || crop.Status != StrategyCommitmentStatuses.Active ||
            crop.SeedQualifiedItemId != binding.QualifiedItemId || string.IsNullOrWhiteSpace(crop.SourceDecisionId)) return false;
        return source.CurrencyReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.ReservationId == binding.CommitmentId + ":seed-purchase:money" &&
            r.Purpose == "crop_seed_purchase:" + binding.CommitmentId && r.SourceDecisionId == crop.SourceDecisionId &&
            r.GoalId == "earn_money" && r.CurrencyId == NativeShopCurrencies.Money && r.Amount >= binding.MaxUnitPrice);
    }

    internal string? SeedPayment(string marker, string shop, string item, int? currency, int? price, int quantity, bool debit)
    {
        if (ledger is null || seedDebited || string.IsNullOrWhiteSpace(marker) ||
            ledger.SourceStateHash != snapshot.StateHash || quantity != 1 || currency != NativeShopCurrencies.Money ||
            price is not > 0 || (supply ??= ReadSupply())?.Status != "available")
            return "seed_purchase_marker_invalid";
        var commits = ledger.History.Where(h => h.LedgerRevision == ledger.Revision &&
            h.Operation == "reservation_portfolio_commit" && h.SourceStateHash == snapshot.StateHash &&
            h.CommitmentId == marker && h.SourceDecisionId == marker).Take(2).ToArray();
        if (commits is not [{ SeedPurchase: { } binding }] || binding.ShopId != shop ||
            binding.QualifiedItemId != item || price > binding.MaxUnitPrice || !FundedSeed(ledger, binding))
            return "seed_purchase_marker_invalid";
        if (debit) seedDebited = true;
        return null;
    }
}
