using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    public static bool IsFirstUseSupply(JsonObject item) =>
        ReadString(item, "option_id") == "executor.buy_shop_item" &&
        ReadParameter(item, "visit.dependency") == "first_use";

    // The dependent line has its own receipt, but cannot become a second
    // resumable objective. Validate against the original selection, not only
    // the two commands, before reducing a visit to its root lease.
    internal static bool IsBoundShopVisit(JsonObject[] items, JsonObject selected)
    {
        if (items is not [var root, var extra, var close] ||
            ReadString(root, "option_id") != "executor.buy_shop_item" ||
            !IsFirstUseSupply(extra) || ReadString(close, "option_id") != "executor.close_menu" ||
            ReadString(selected, "kind") != "buy_shop_item" ||
            !CrabPotSupplyIdentity.Matches(ReadString(selected, "option_id"), ReadString(selected, "shop_id"),
                ReadString(selected, "qualified_item_id"), "crab_pot") ||
            !JsonNode.DeepEquals(ReadObjectiveContinuation(root), ReadObjectiveContinuation(close)))
            return false;
        var stock = ReadCandidateParameter(selected, "visit.first_use_stock");
        var price = ReadCandidateParameter(selected, "visit.first_use_price");
        return stock.Length > 0 && stock == ReadParameter(extra, "expected_stock_id") &&
            stock == ReadParameter(extra, "continuation.stock_id") &&
            ReadParameter(root, "expected_stock_id") == ReadCandidateParameter(selected, "continuation.stock_id") &&
            ReadCandidateParameter(selected, "visit.first_use_item") == ReadParameter(extra, "qualified_item_id") &&
            price == ReadParameter(extra, "expected_unit_price") && int.TryParse(price, out var cost) && cost is > 0 and <= 5 &&
            MatchesSupply(root, "crab_pot") && MatchesSupply(extra, "bait");
    }

    private static bool MatchesSupply(JsonObject order, string kind) =>
        CrabPotSupplyIdentity.Matches(ReadParameter(order, "continuation.option_id"),
            ReadParameter(order, "expected_shop_id"), ReadParameter(order, "qualified_item_id"), kind) &&
        ReadParameter(order, "continuation.crab_pot_supply_kind") == kind &&
        ReadParameter(order, "continuation.qualified_item_id") == ReadParameter(order, "qualified_item_id") &&
        ReadParameter(order, "continuation.shop_id") == ReadParameter(order, "expected_shop_id") &&
        ReadParameter(order, "quantity") == "1" && ReadParameter(order, "continuation.quantity") == "1";

    private static bool CompletedPurchaseQuoteMatches(JsonObject item, JsonObject order)
    {
        var exact = ReadParameter(item, "max_unit_price");
        if (ReadString(order, "option_id") != CrabPotSupplyIdentity.OptionId)
            return PurchaseLimitMatches(order, exact);

        // A supply goal carries its spending ceiling through every leg. The
        // buy command itself is pinned to the (possibly cheaper) live price.
        var ceiling = ReadString(order, "max_unit_price");
        return MatchesSupply(item, ReadString(order, "crab_pot_supply_kind")) &&
            ReadParameter(item, "continuation.max_unit_price") == ceiling &&
            ReadParameter(item, "expected_unit_price") == exact &&
            int.TryParse(exact, out var price) && price > 0 &&
            int.TryParse(ceiling, out var maximum) && price <= maximum;
    }

    private static bool Flag(JsonObject row, string name, bool expected) =>
        row[name] is JsonValue value && value.TryGetValue<bool>(out var actual) && actual == expected;

    public static bool MoviePurchaseNeedsReconciliation(JsonObject item, JsonObject receipt, JsonObject snapshot, bool fresh)
    {
        if (ReadString(item, "option_id") != "executor.buy_shop_item" ||
            ReadParameter(item, "continuation.option_id") != "social.watch_movie")
            return false;
        return !fresh || ReadParameter(item, "expected_shop_id") != "BoxOffice" ||
            ReadParameter(item, "qualified_item_id") != "(O)809" ||
            !int.TryParse(ReadParameter(item, "expected_unit_price"), out var price) || price is <= 0 or > 1000 ||
            VerifiedPurchaseDelta("(O)809", receipt) != (price, 1) ||
            !int.TryParse(ReadParameter(item, "continuation.movie_tickets_before"), out var before) ||
            before is < 0 or > 1 || snapshot["state"]?["player"]?["movie_theater"] is not JsonObject field ||
            ReadString(field, "status") is not ("available" or "derived") || field["value"] is not JsonObject movie ||
            ReadString(movie, "movie_id") != ReadParameter(item, "continuation.movie_id") ||
            !TryReadInt(movie, "movie_ticket_count", out var held) || held != before + 1;
    }

    // Never turn alternative quotes into a shopping list. Only remove the
    // intermediate close; the next selected order still gets its normal rebind.
    public static bool CanShareCounter(JsonObject paid, JsonObject close, JsonObject next,
        JsonObject cleanup, JsonObject receipt, JsonObject snapshot)
    {
        var item = ReadParameter(paid, "qualified_item_id");
        return ReadString(paid, "option_id") == "executor.buy_shop_item" &&
            ReadString(next, "option_id") == "executor.buy_shop_item" &&
            ReadString(close, "option_id") == "executor.close_menu" &&
            ReadString(cleanup, "option_id") == "executor.close_menu" &&
            ReadString(next, "status") == "pending" && ReadString(cleanup, "status") == "pending" &&
            ReadString(close, "status") == "pending" && SameSelectedShopCandidate(paid, close) &&
            SameSelectedShopCandidate(next, cleanup) && ReadAcceptedCandidateIndex(next) == ReadAcceptedCandidateIndex(paid) + 1 &&
            ReadParameter(next, "visit.explicit_order") == "true" &&
            ReadParameter(next, "continuation.option_id") == "economy.buy_supplies" &&
            ReadParameter(next, "expected_shop_id") == ReadParameter(paid, "expected_shop_id") &&
            item != ReadParameter(next, "qualified_item_id") &&
            int.TryParse(ReadParameter(paid, "expected_unit_price"), out var cost) && cost > 0 &&
            VerifiedPurchaseDelta(item, receipt) == (cost, 1) && CurrentCashQuote(next, snapshot);
    }

    // The executor still validates the exact stock at dispatch. Here we verify
    // that the first purchase succeeded and its marginal need still exists.
    public static bool CanContinueFirstUse(JsonObject root, JsonObject supply, JsonObject receipt, JsonObject snapshot)
    {
        if (!IsFirstUseSupply(supply) || !SameSelectedShopCandidate(root, supply) ||
            !MatchesSupply(root, "crab_pot") || !MatchesSupply(supply, "bait") ||
            !int.TryParse(ReadParameter(root, "expected_unit_price"), out var cost) || cost <= 0 ||
            VerifiedPurchaseDelta(ReadParameter(root, "qualified_item_id"), receipt) != (cost, 1) ||
            snapshot["state"]?["player"] is not JsonObject player ||
            ReadString(player["crab_pot_placement"] as JsonObject, "status") is not ("available" or "derived") ||
            ReadString(player["inventory"] as JsonObject, "status") is not ("available" or "derived") ||
            player["crab_pot_placement"]?["value"] is not JsonObject projection ||
            !Flag(projection, "initial_needs_bait", true) || !Flag(projection, "owner_has_luremaster", false) ||
            !TryReadInt(projection, "inventory_crab_pot_count", out var pots) || pots != 1 ||
            player["inventory"]?["value"] is not JsonArray inventory ||
            inventory.OfType<JsonObject>().Any(i => TryReadInt(i, "stack", out var count) && count > 0 &&
                (ReadString(i, "qualified_item_id") == "(O)685" || TryReadInt(i, "category", out var category) && category == -21)))
            return false;

        return int.TryParse(ReadParameter(supply, "expected_unit_price"), out var price) &&
            price is > 0 and <= 5 && CurrentCashQuote(supply, snapshot);
    }

    private static bool CurrentCashQuote(JsonObject supply, JsonObject snapshot)
    {
        if (snapshot["state"]?["menus"]?["shop_stock"] is not JsonObject field ||
            ReadString(field, "status") != "available" || field["value"] is not JsonObject shop ||
            !TryReadInt(shop, "currency", out var currency) || currency != 0 ||
            !Flag(shop, "shop_on_purchase_present", false) ||
            ReadString(shop, "shop_id") != ReadParameter(supply, "expected_shop_id") ||
            !Flag(shop, "executor_purchase_enabled", true) || shop["entries"] is not JsonArray entries ||
            !int.TryParse(ReadParameter(supply, "expected_unit_price"), out var price) || price <= 0)
            return false;
        var key = ReadParameter(supply, "expected_stock_id");
        var rows = entries.OfType<JsonObject>().Where(row => ReadString(row, "synced_key") == key).Take(2).ToArray();
        return key.Length > 0 && rows.Length == 1 &&
            ShopVisitQuote.Balance(JsonSerializer.SerializeToElement(rows[0]),
                ReadParameter(supply, "qualified_item_id"), price).HasValue;
    }
}
