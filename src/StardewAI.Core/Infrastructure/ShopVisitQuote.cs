using System.Text.Json;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// Shared by admission and the post-payment check. Barter, bundles, recipes
// and side effects keep their original individual transaction boundaries.
public static class ShopVisitQuote
{
    public static int? Balance(JsonElement row, string product, int unitPrice) =>
        Balance(row, product, unitPrice, false);

    internal static int? Balance(JsonElement row, string product, int unitPrice, bool waiting)
    {
        if (row.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(product) || unitPrice <= 0 ||
            ReadString(row, "qualified_item_id") != product ||
            !waiting && !ReadBool(row, "executor_purchase_enabled") || ReadBool(row, "can_buy_item") != true ||
            ReadBool(row, "could_inventory_accept") != true || ReadBool(row, "can_afford_one_with_currency") != true ||
            ReadBool(row, "infinite_stock") != true && ReadInt(row, "stock") <= 0 ||
            ReadInt(row, "stack") != 1 || NullableReadInt(row, "quality") != 0 ||
            ReadInt(row, "price") != unitPrice || ReadInt(row, "total_price_for_one_purchase") != unitPrice ||
            ReadBool(row, "is_recipe") != false || ReadBool(row, "action_when_purchased_may_discard_or_mutate") != false ||
            !row.TryGetProperty("trade_item", out var trade) || trade.ValueKind != JsonValueKind.Null)
            return null;
        return NullableReadInt(row, "currency_balance") is int balance && balance >= unitPrice ? balance : null;
    }
}
