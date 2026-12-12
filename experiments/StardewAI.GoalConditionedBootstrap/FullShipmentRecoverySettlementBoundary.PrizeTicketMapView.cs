using System.Text.Json;
using System.Text.Json.Nodes;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class FullShipmentRecoverySettlementBoundaryProjector
{
    private static bool MatchesPrizeTicketEndpointInitialization(JsonElement before, JsonElement after)
    {
        var original = JsonNode.Parse(before.GetRawText())!.AsObject();
        var normalized = JsonNode.Parse(after.GetRawText())!.AsObject();
        if (original["value"] is not JsonObject left || normalized["value"] is not JsonObject right ||
            !HasBoundaryProjectionSchema(left, "prize_ticket_reward.v1") ||
            !HasBoundaryProjectionSchema(right, "prize_ticket_reward.v1") ||
            left["special_order_ticket_action_tiles"] is not JsonArray oldTiles ||
            right["special_order_ticket_action_tiles"] is not JsonArray newTiles ||
            newTiles.Count != oldTiles.Count + 1 || oldTiles.Any(IsNativeTownTicketEndpoint) ||
            newTiles.Count(IsNativeTownTicketEndpoint) != 1) return false;
        var added = newTiles.Single(IsNativeTownTicketEndpoint)!.AsObject();
        if (added.Count != 4) return false;
        newTiles.Remove(added);
        foreach (var projection in new[] { left, right })
            RemoveFields(projection, "current_location_matches", "menu_clear", "service_status",
                "blocked_diagnostics", "projection_fingerprint");
        return JsonNode.DeepEquals(original, normalized);
    }

    private static bool IsNativeTownTicketEndpoint(JsonNode? row) => row is JsonObject tile &&
        StringEquals(tile["location_id"], "Town") && StringEquals(tile["action_raw"], "SpecialOrdersPrizeTickets") &&
        tile["tile_x"] is JsonValue x && x.TryGetValue<int>(out var column) && column == 60 &&
        tile["tile_y"] is JsonValue y && y.TryGetValue<int>(out var line) && line == 93;
}
