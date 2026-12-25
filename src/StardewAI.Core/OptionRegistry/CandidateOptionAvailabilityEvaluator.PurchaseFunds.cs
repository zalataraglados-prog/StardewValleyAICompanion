using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    internal CurrencyReservation? AcquisitionPayment { get; init; }

    private void CheckPurchaseFunds(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        EventCandidate[] events, EconomicCandidate[] economic)
    {
        var funds = new PurchaseBudget(snapshot, ledger, AcquisitionPayment);
        var stock = ReadStateFieldValue(snapshot, "menus", "shop_stock");
        int? currency = stock is { ValueKind: JsonValueKind.Object } menu ? NullableReadInt(menu, "currency") : null;
        var ordinaryLimit = funds.OrdinaryLimit(currency, stock);
        foreach (var row in economic.Where(c => c.Kind == "buy_shop_item" && c.Available))
        {
            var block = SnapshotValueReader.ReadParameter(row.Parameters, "continuation.seed_purchase_marker") is string marker
                ? funds.SeedPayment(marker, row.ShopId, row.QualifiedItemId, currency, row.UnitPrice, row.Quantity, false)
                : funds.Check(currency, (long)row.UnitPrice * row.Quantity, shop: true);
            if (block is not string reason)
            {
                if (ordinaryLimit is int limit &&
                    SnapshotValueReader.ReadParameter(row.Parameters, "continuation.seed_purchase_marker") is null)
                    row.Parameters = WithBudget(row.Parameters, currency!.Value, limit);
                continue;
            }
            row.Available = false;
            row.BlockReasons = row.BlockReasons.Append(reason).ToArray();
        }
        foreach (var row in events.Where(c => c.Available || c.AllowedToday == true))
        {
            var p = row.Parameters;
            string? reason = row.Kind switch
            {
                "buy_shop_item" => funds.Check(currency, (long)row.UnitPrice * row.Quantity),
                "purchase_farmhouse_upgrade" or "purchase_farmhouse_expansion" =>
                    funds.Check(NativeShopCurrencies.Money, ReadParameterInt(p, "price"),
                        quotedBalance: ReadParameterInt(p, "expected_money_before")),
                "construct_building" or "upgrade_building" or "construct_quest_building" =>
                    funds.Check(NativeShopCurrencies.Money, ReadParameterInt(p, "construction_build_cost"),
                        quotedBalance: ReadParameterInt(p, "expected_money_before")),
                "route_connector_tile" or "interact_endpoint" or "purchase_animal" or
                    "animal_purchase_select_service" or "animal_purchase_select_location" or
                    "animal_purchase_navigate_location_page" => funds.Approach(p),
                _ => null
            };
            if (reason is not null)
            {
                row.Available = false;
                row.AllowedNow = false;
                row.AllowedToday = false;
                row.BlockReasons = row.BlockReasons.Append(reason).ToArray();
            }
            else if (row.Kind == "buy_shop_item" && ReadParameterInt(p, "visit.total_price") is int total &&
                (total > ordinaryLimit || funds.Check(currency, total) is not null))
            {
                // Keep the funded primary purchase, defer its optional same-visit add-on.
                row.Parameters = p.Where(x => !x.Name.StartsWith("visit.first_use_", System.StringComparison.Ordinal) &&
                    x.Name != "visit.total_price").ToArray();
            }
            if (reason is null && row.Kind == "buy_shop_item" && ordinaryLimit is int limit)
                row.Parameters = WithBudget(row.Parameters, currency!.Value, limit);
        }
    }

    private static StardewAI.Contracts.Execution.SmallModelActionParameter[] WithBudget(
        StardewAI.Contracts.Execution.SmallModelActionParameter[] p, int currency, int limit) =>
        [..p, Parameter("budget.shop_currency", currency.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Parameter("budget.shop_available", limit.ToString(System.Globalization.CultureInfo.InvariantCulture))];
}
