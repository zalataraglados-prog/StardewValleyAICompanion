using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// One per compilation. Previewing a trip never spends the money a second time.
internal sealed partial class PurchaseBudget(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
    CurrencyReservation? acquisition = null)
{
    private readonly Dictionary<int, long> spent = new();
    private NativeCurrencySupplyProjectionResult? supply;
    internal bool HasClaims => ledger?.CurrencyReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active) == true;

    private NativeCurrencySupplyProjectionResult? ReadSupply()
    {
        if (ledger is null || snapshot.SaveId.Status != FieldStatus.Available || snapshot.SaveId.Value != ledger.SaveId ||
            snapshot.PlayerId.Status != FieldStatus.Available || snapshot.PlayerId.Value != ledger.PlayerId ||
            !long.TryParse(snapshot.PlayerId.Value, out var owner)) return null;
        var balances = CurrencyReservationLedgerService.TryReadBalances(snapshot, new List<string>());
        return balances is null ? null : new NativeCurrencySupplyProjection().Project(balances, owner, ledger.CurrencyReservations);
    }

    private bool acquisitionDebited;

    internal int? OrdinaryLimit(int? currency, JsonElement? stock)
    {
        if (acquisition is not null || currency is not int id || !NativeShopCurrencies.TryGetKey(id, out _))
            return null;
        if (ledger?.CurrencyReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active && r.CurrencyId == id) == true)
        {
            supply ??= ReadSupply();
            return supply?.Status == "available" ? supply.Balances.Single(row => row.CurrencyId == id).AvailableAmount : null;
        }

        // Even without a claim, individually affordable orders compete for the same wallet.
        if (id == NativeShopCurrencies.Money && ReadableStatus(ReadStateFieldStatus(snapshot, "player", "money")) &&
            ReadStateFieldIntOptional(snapshot, "player", "money") is int money && money >= 0)
            return money;
        if (CurrencyReservationLedgerService.TryReadBalances(snapshot, new List<string>()) is { } balances)
            return balances[id];
        if (stock is not { ValueKind: JsonValueKind.Object } menu ||
            !menu.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return null;
        var quotes = entries.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object)
            .Select(r => NullableReadInt(r, "currency_balance")).Distinct().Take(2).ToArray();
        return quotes is [>= 0] ? quotes[0] : null;
    }

    internal string? Check(int? currency, long? cost, bool debit = false, int? quotedBalance = null, bool shop = false)
    {
        if (cost == 0) return null;
        if (currency is not int id || !NativeShopCurrencies.TryGetKey(id, out _) || cost is not > 0)
            return HasClaims ? "payment_currency_quote_unavailable" : null;

        var prior = spent.GetValueOrDefault(id);
        if (ledger?.CurrencyReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active && r.CurrencyId == id) == true)
        {
            supply ??= ReadSupply();
            if (supply?.Status != "available") return "payment_currency_projection_unavailable";
            var row = supply.Balances.Single(b => b.CurrencyId == id);
            if (quotedBalance.HasValue && quotedBalance != row.TotalAmount) return "payment_currency_balance_drifted";
            // Only the verified acquisition builder can supply the exact in-memory claim.
            // Ordinary model parameters never authorize withdrawal from another decision.
            if (shop && acquisition is not null && !acquisitionDebited &&
                acquisition.Status == StrategyCommitmentStatuses.Active && acquisition.CurrencyId == id &&
                ledger.CurrencyReservations.Contains(acquisition) && cost <= acquisition.Amount)
            {
                if (debit) acquisitionDebited = true;
                return null;
            }
            if (cost > row.AvailableAmount - prior) return "payment_currency_reserved";
        }
        else if (prior > 0)
        {
            var raw = id == NativeShopCurrencies.Money
                ? ReadStateFieldIntOptional(snapshot, "player", "money") : quotedBalance;
            if (raw.HasValue && cost > raw.Value - prior) return "payment_queue_balance_exceeded";
        }
        if (debit) spent[id] = prior + cost.Value;
        return null;
    }

    internal string? Shop(JsonElement stock, JsonElement row, int quantity, SmallModelActionParameter[] parameters,
        bool debit = false)
    {
        var currency = NullableReadInt(stock, "currency");
        var price = NullableReadInt(row, "price");
        var marker = ReadParameter(parameters, "continuation.seed_purchase_marker");
        if (marker is not null)
            return SeedPayment(marker, ReadString(stock, "shop_id"), ReadString(row, "qualified_item_id"),
                currency, price, quantity, debit);
        return Check(currency, (long?)price * quantity, debit, NullableReadInt(row, "currency_balance"), shop: true);
    }

    internal string? Animal(string animal, string? location, string? identity)
    {
        if (ReadStateFieldValue(snapshot, "farm", "animal_purchase_catalog") is not
            { ValueKind: JsonValueKind.Array } catalog) return "payment_animal_quote_unavailable";
        var quote = catalog.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.Object &&
                ReadString(l, "target_location_id") == location)
            .SelectMany(l => l.TryGetProperty("stock", out var rows) && rows.ValueKind == JsonValueKind.Array
                ? rows.EnumerateArray().AsEnumerable() : [])
            .FirstOrDefault(r => r.ValueKind == JsonValueKind.Object && ReadString(r, "animal_type_id") == animal &&
                ReadString(r, "candidate_identity_sha256") == identity);
        if (quote.ValueKind != JsonValueKind.Object) return "payment_animal_quote_unavailable";
        return Check(NativeShopCurrencies.Money, NullableReadInt(quote, "price"),
            quotedBalance: NullableReadInt(quote, "player_money"));
    }

    // Bind a known destination to live data, not just the old plan's price ceiling.
    internal string? Approach(SmallModelActionParameter[] p)
    {
        if (!HasClaims && spent.Count == 0 && ReadParameter(p, "continuation.seed_purchase_marker") is null) return null;
        if (ReadParameter(p, "continuation.animal_type_id") is string animal)
            return Animal(animal, ReadParameter(p, "continuation.target_location_id"),
                ReadParameter(p, "continuation.candidate_identity_sha256"));
        if (ReadParameter(p, "continuation.building_type") is string type)
        {
            var quote = Rows("player", "building_construction_catalog", "rows").FirstOrDefault(r =>
                ReadString(r, "building_type") == type &&
                ReadString(r, "placement_location_id") == ReadParameter(p, "continuation.placement_location_id"));
            return Building(quote);
        }
        if (ReadParameter(p, "quest_next_action") == "construct_building" &&
            ReadParameter(p, "quest_id") is string quest)
            return Building(Rows("player", "quest_building_construction", "rows")
                .FirstOrDefault(r => ReadString(r, "quest_id") == quest));
        if (ReadParameter(p, "continuation.max_unit_price") is null ||
            ReadParameter(p, "continuation.shop_id") is not string shop ||
            ReadParameter(p, "continuation.qualified_item_id") is not string item) return null;
        var quantity = ReadParameter(p, "continuation.quantity") is null ? 1 : ReadIntParameter(p, "continuation.quantity");
        if (quantity is not > 0) return "payment_shop_quantity_invalid";
        var stockId = ReadParameter(p, "continuation.stock_id");
        var previews = Rows("locations", "shops", "shops")
            .Where(r => ReadString(r, "shop_id") == shop)
            .Select(r => r.TryGetProperty("stock_preview", out var preview) ? preview : default);
        foreach (var preview in previews)
        {
            if (preview.ValueKind != JsonValueKind.Object || !preview.TryGetProperty("entries", out var entries) ||
                entries.ValueKind != JsonValueKind.Array) continue;
            var matches = entries.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object &&
                ReadString(e, "qualified_item_id") == item &&
                (string.IsNullOrEmpty(stockId) || ReadString(e, "synced_key") == stockId)).Take(2).ToArray();
            if (matches is [var entry])
                return Shop(preview, entry, quantity.Value, p);
        }
        return "payment_shop_quote_unavailable";
    }

    private string? Building(JsonElement row) => row.ValueKind == JsonValueKind.Object
        ? Check(NativeShopCurrencies.Money, NullableReadInt(row, "build_cost"),
            quotedBalance: NullableReadInt(row, "expected_money_before"))
        : "payment_building_quote_unavailable";

    private IEnumerable<JsonElement> Rows(string group, string name, string key) =>
        ReadStateFieldValue(snapshot, group, name) is { ValueKind: JsonValueKind.Object } field &&
        field.TryGetProperty(key, out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object) : [];
}
