using System.Text.Json.Nodes;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    // A physical departure may have been deduplicated. Only the baseline
    // earn-money goal can select additional sales from its filtered bindings.
    internal static JsonObject[] BoundCounterSales(JsonObject ranking, SelectedQueueCandidateLock first,
        IReadOnlyDictionary<string, JsonObject[]> byId)
    {
        if (ranking["goal_resolution"] is not JsonObject goal || ReadString(goal, "direction_id") != "earn_money" ||
            ReadString(goal, "status") != "resolved" || goal["bound_candidate_ids"] is not JsonArray bound ||
            ranking["goal_resolution_binding_filter"] is not JsonObject filter || !Flag(filter, "active", true) ||
            filter["primary_candidate_ids"] is not JsonArray ids || first.ObjectiveContinuation is not { } root ||
            ReadString(root, "kind") != "economy_sale" || !ids.Any(id => id?.ToString() == first.CandidateId))
            return [];

        var shop = ReadString(root, "shop_id");
        var slots = new HashSet<string>(StringComparer.Ordinal);
        var orders = new List<JsonObject>();
        foreach (var id in ids.Select(x => x?.ToString()).OrderBy(x => x == first.CandidateId ? 0 : 1))
        {
            if (id is null || !bound.Any(x => x?.ToString() == id) ||
                !byId.TryGetValue(id, out var matches) || matches is not [var row] ||
                ReadString(row, "option_id") != first.OptionId || !Flag(row, "available", true) ||
                !Flag(row, "allowed_now", true) || ReadString(row, "timeline_status") != "ready_now" ||
                !SharesDeparture(first.RankedCandidate, row) ||
                ReadString(row, "kind") != "route_connector_tile" || shop.Length == 0 ||
                ReadString(row, "shop_id") != shop || ReadCandidateParameter(row, "continuation.shop_id") != shop ||
                ReadCandidateParameter(row, "continuation.option_id") != first.OptionId ||
                ReadCandidateParameter(row, "continuation.target_location") != ReadString(root, "target_location") ||
                !TryReadInt(row, "closes_at", out var closes) || closes < 600 || closes % 100 >= 60 ||
                !TryReadInt(row, "slot_index", out var slot) || slot < 0 ||
                !TryReadInt(row, "quantity", out var quantity) || quantity <= 0 ||
                !TryReadInt(row, "unit_price", out var price) || price <= 0)
                continue;
            var order = new JsonObject { ["kind"] = "economy_sale" };
            foreach (var field in new[] { "option_id", "shop_id", "target_location", "item_id",
                         "qualified_item_id", "slot_index", "quantity", "expected_unit_price" })
                order[field] = ReadCandidateParameter(row, "continuation." + field);
            var item = ReadString(order, "qualified_item_id");
            if (item.Length == 0 || item != ReadString(row, "qualified_item_id") ||
                ReadString(order, "slot_index") != slot.ToString() || ReadString(order, "quantity") != quantity.ToString() ||
                ReadString(order, "expected_unit_price") != price.ToString() || !slots.Add(slot.ToString()))
                continue;
            orders.Add(new JsonObject { ["id"] = id, ["closes"] = closes, ["objective"] = order });
        }
        return orders.Count >= 2 && ReadString(orders[0], "id") == first.CandidateId &&
            JsonNode.DeepEquals(orders[0]["objective"], root) ? orders.ToArray() : [];
    }

    private static bool SharesDeparture(JsonObject root, JsonObject other) =>
        ReadCandidateParameter(root, "route.connector_resolved") == "true" &&
        ReadCandidateParameter(other, "route.connector_resolved") == "true" &&
        ReadString(root, "location_id").Length > 0 && ReadString(root, "location_id") == ReadString(other, "location_id") &&
        new[] { "target_tile_x", "target_tile_y", "connector_kind", "expected_target_location",
            "expected_arrival_tile_x", "expected_arrival_tile_y" }.All(name =>
            ReadCandidateParameter(root, name).Length > 0 && ReadCandidateParameter(root, name) == ReadCandidateParameter(other, name));

    public static JsonObject? NextCounterSale(IReadOnlyList<JsonObject> orders, JsonObject sold, JsonObject close,
        JsonObject receipt, JsonObject snapshot, int time)
    {
        if (orders.Count < 2 || ReadString(sold, "option_id") != "executor.sell_shop_item" ||
            ReadString(close, "option_id") != "executor.close_menu" || ReadString(close, "status") != "pending" ||
            !SameSelectedShopCandidate(sold, close) || time < 600 || time % 100 >= 60 ||
            snapshot["state"]?["menus"]?["sell_context"] is not JsonObject field ||
            ReadString(field, "status") != "available" || field["value"] is not JsonObject context ||
            ReadString(context, "shop_id") != ReadParameter(sold, "expected_shop_id") ||
            !int.TryParse(ReadParameter(sold, "quantity"), out var count) || count <= 0 ||
            !int.TryParse(ReadParameter(sold, "expected_unit_price"), out var price) || price <= 0 ||
            VerifiedTradeDelta(ReadParameter(sold, "qualified_item_id"), receipt, "executor.sell_shop_item")
                != (-(long)count * price, -count))
            return null;

        for (var i = 0; i + 1 < orders.Count; i++)
        {
            if (!CompletesObjectiveContinuation(sold, orders[i]["objective"]!.AsObject(), "applied"))
                continue;
            var next = orders[i + 1];
            return TryReadInt(next, "closes", out var closes) &&
                (closes / 100 - time / 100) * 60 + closes % 100 - time % 100 >= 2 ? next : null;
        }
        return null;
    }

    public static bool IsExactCounterSale(JsonObject[] refreshed, JsonObject order) =>
        refreshed is [var sale, var close] && ReadString(sale, "status") == "pending" &&
        ReadString(close, "option_id") == "executor.close_menu" && ReadString(close, "status") == "pending" &&
        SameSelectedShopCandidate(sale, close) &&
        CompletesObjectiveContinuation(sale, order["objective"]!.AsObject(), "applied");
}
