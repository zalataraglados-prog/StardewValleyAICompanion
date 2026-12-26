using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

// A comparison at the current quoted price, not a future stock, route or cash guarantee.
internal sealed class TeacherReplacementQuotes
{
    private sealed record Quote(string Shop, int Price, int Stock, int Balance);
    private readonly Dictionary<string, List<Quote>> offers = new(StringComparer.Ordinal);
    private readonly HashSet<string> goldSales = new(StringComparer.Ordinal);
    private readonly HashSet<(string, int)> ordinary = new();
    private readonly int? money;

    internal TeacherReplacementQuotes(SnapshotEnvelope snapshot, MaterialInventoryNode player, HashSet<string> items)
    {
        money = ReadableStatus(ReadStateFieldStatus(snapshot, "player", "money"))
            ? ReadStateFieldIntOptional(snapshot, "player", "money") : null;
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "shops")) ||
            ReadStateFieldValue(snapshot, "locations", "shops") is not { ValueKind: JsonValueKind.Object } catalog ||
            !catalog.TryGetProperty("shops", out var shops) || shops.ValueKind != JsonValueKind.Array) return;
        foreach (var slot in player.Slots.Where(s => s.Quality == 0 && items.Contains(s.QualifiedItemId)))
            ordinary.Add((slot.QualifiedItemId, slot.SlotIndex));
        if (ordinary.Count == 0) return;
        foreach (var shop in shops.EnumerateArray())
        {
            // ShopProjection serializes the catalog currency via ToString(), unlike the two previews.
            if (shop.ValueKind != JsonValueKind.Object ||
                ReadString(shop, "currency") != "0" && NullableReadInt(shop, "currency") != 0) continue;
            var id = ReadString(shop, "shop_id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (shop.TryGetProperty("sale_preview", out var sale) && sale.ValueKind == JsonValueKind.Object &&
                ReadString(sale, "shop_id") == id && NullableReadInt(sale, "currency") == 0 &&
                ReadBool(sale, "executor_sale_preview_enabled")) goldSales.Add(id);
            if (!shop.TryGetProperty("stock_preview", out var preview) || preview.ValueKind != JsonValueKind.Object ||
                ReadString(preview, "shop_id") != id || NullableReadInt(preview, "currency") != 0 ||
                !ReadBool(preview, "executor_purchase_preview_enabled") ||
                !preview.TryGetProperty("entries", out var rows) || rows.ValueKind != JsonValueKind.Array) continue;
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                var item = ReadString(row, "qualified_item_id");
                if (!items.Contains(item) || NullableReadInt(row, "currency") != 0 ||
                    !ReadBool(row, "executor_purchase_preview_enabled") ||
                    ReadBool(row, "stochastic_projection", true) || NullableReadInt(row, "action_on_purchase_count") != 0)
                    continue;
                var price = ReadInt(row, "price");
                if (ShopVisitQuote.Balance(row, item, price, waiting: true) is not int balance) continue;
                if (!offers.TryGetValue(item, out var list)) offers[item] = list = new();
                list.Add(new Quote(id, price, ReadBool(row, "infinite_stock") ? int.MaxValue : ReadInt(row, "stock"), balance));
            }
        }
    }

    private Quote? Best(string item, int slot, int quantity, string shop, bool shipping, bool requireFunds)
    {
        if (quantity <= 0 || !ordinary.Contains((item, slot)) ||
            !shipping && !goldSales.Contains(shop) || !offers.TryGetValue(item, out var list))
            return null;
        return list.Where(q => q.Stock >= quantity && (!requireFunds ||
                q.Balance == money && q.Balance >= (long)q.Price * quantity))
            .OrderBy(q => q.Price).ThenBy(q => q.Shop, StringComparer.Ordinal).FirstOrDefault();
    }

    internal long? FundedCost(string item, int slot, int quantity, string shop, bool shipping) =>
        Best(item, slot, quantity, shop, shipping, requireFunds: true) is { } offer
            ? (long)offer.Price * quantity : null;

    internal string Compare(string item, int slot, int sold, int spare, int unitPrice, string shop, bool shipping)
    {
        var replace = sold - spare;
        var timing = shipping ? "next_day" : "on_sale";
        var basis = $";sold={sold};replace={replace};settlement={timing}";
        if (unitPrice <= 0 || Best(item, slot, replace, shop, shipping, requireFunds: false) is not { } best)
            return basis + ";replacement_quote=unknown";
        var proceeds = (long)unitPrice * sold;
        var cost = (long)best.Price * replace;
        return basis + $";replacement_quote={best.Shop};quoted_unit_gold={best.Price};sale_gold={proceeds}" +
            $";replacement_gold={cost};net_vs_keep_gold={proceeds - cost}";
    }
}
