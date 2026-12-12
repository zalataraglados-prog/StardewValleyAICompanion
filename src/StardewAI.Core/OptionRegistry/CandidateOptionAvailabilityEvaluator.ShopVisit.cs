using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    // A stock row isn't a demand. Only the objective owner supplies the dependency.
    private static void BindSameVisitSupply(
        SnapshotEnvelope snapshot, EventCandidate[] orders, EventCandidate[] supplies)
    {
        var roots = orders.Where(row => row.Available).ToArray();
        var extras = supplies.Where(row => row.Available).ToArray();
        if (roots.Length != 1 || extras.Length != 1)
            return;
        var root = roots[0];
        var extra = extras[0];
        var capacity = ReadStateFieldValue(snapshot, "player", "inventory_capacity");
        var menu = ReadStateFieldValue(snapshot, "menus", "shop_stock");
        if (root.Kind != "buy_shop_item" || extra.Kind != root.Kind ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory_capacity")) ||
            ReadStateFieldStatus(snapshot, "menus", "shop_stock") != "available" ||
            string.IsNullOrWhiteSpace(root.ShopId) || root.ShopId != extra.ShopId ||
            root.LocationId != extra.LocationId || root.QualifiedItemId == extra.QualifiedItemId ||
            capacity is not { ValueKind: JsonValueKind.Object } || ReadInt(capacity.Value, "empty_slots") < 2 ||
            menu is not { ValueKind: JsonValueKind.Object } || ReadString(menu.Value, "shop_id") != root.ShopId ||
            NullableReadInt(menu.Value, "currency") != 0 || ReadBool(menu.Value, "executor_purchase_enabled") != true ||
            ReadBool(menu.Value, "shop_on_purchase_present") != false ||
            !menu.Value.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return;

        var total = (long)root.UnitPrice + extra.UnitPrice;
        if (SimplePurchaseBalance(entries, root) is not int balance ||
            SimplePurchaseBalance(entries, extra) != balance || total > balance)
            return;

        root.Parameters = root.Parameters.Concat(new[]
        {
            Parameter("visit.first_use_item", extra.QualifiedItemId),
            Parameter("visit.first_use_stock", ReadParameter(extra.Parameters, "continuation.stock_id")!),
            Parameter("visit.first_use_price", extra.UnitPrice.ToString(CultureInfo.InvariantCulture)),
            Parameter("visit.total_price", total.ToString(CultureInfo.InvariantCulture))
        }).ToArray();
    }

    private static int? SimplePurchaseBalance(JsonElement entries, EventCandidate item)
    {
        var key = ReadParameter(item.Parameters, "continuation.stock_id");
        if (string.IsNullOrWhiteSpace(key) || item.UnitPrice <= 0 || item.Quantity != 1)
            return null;
        var rows = entries.EnumerateArray().Where(e => ReadString(e, "synced_key") == key).Take(2).ToArray();
        if (rows.Length != 1)
            return null;
        return ShopVisitQuote.Balance(rows[0], item.QualifiedItemId, item.UnitPrice);
    }
}
