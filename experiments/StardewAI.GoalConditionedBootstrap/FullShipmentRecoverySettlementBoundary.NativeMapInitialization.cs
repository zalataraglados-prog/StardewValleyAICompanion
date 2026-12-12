using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class FullShipmentRecoverySettlementBoundaryProjector
{
    internal static bool MatchesTownBoardMapInitialization(SnapshotEnvelope before, SnapshotEnvelope after)
    {
        if (before.GameVersion != "1.6.15" || after.GameVersion != before.GameVersion ||
            !TryStateValue(before, "player", "location_id", out var from) || from.ValueKind != JsonValueKind.String ||
            from.GetString() is null or "Town" ||
            !TryStateValue(after, "player", "location_id", out var to) || to.ValueKind != JsonValueKind.String || to.GetString() != "Town" ||
            !TryStateValue(before, "world_progress", "game_state_query_calendar_state", out var calendar) ||
            calendar.ValueKind != JsonValueKind.Object ||
            !calendar.TryGetProperty("days_played", out var days) || !days.TryGetInt32(out var played) || played < 58 ||
            !TryStateValue(after, "quests", "special_order_boards", out var boards) ||
            !TryStateValue(after, "quests", "accepted_special_order_types", out var accepted) ||
            accepted.ValueKind != JsonValueKind.Array ||
            !TryProject(before, out var beforeBoundary) || !TryProject(after, out var afterBoundary)) return false;

        var beforeRows = PersistentStateRows(before).ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        var afterRows = PersistentStateRows(after).ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        if (!beforeRows.TryGetValue("quests.special_order_boards", out var oldBoards) ||
            !afterRows.TryGetValue("quests.special_order_boards", out var newBoards) ||
            !beforeRows.TryGetValue("player.prize_ticket_reward", out var oldReward) ||
            !afterRows.TryGetValue("player.prize_ticket_reward", out var newReward)) return false;
        var original = JsonNode.Parse(oldBoards.GetRawText())!.AsObject();
        var normalized = JsonNode.Parse(newBoards.GetRawText())!.AsObject();
        if (original["value"] is not JsonArray oldValues || normalized["value"] is not JsonArray newValues ||
            boards.ValueKind != JsonValueKind.Array || boards.GetArrayLength() != oldValues.Count + 1 ||
            oldValues.Any(IsTownBoard) || newValues.Count(IsTownBoard) != 1) return false;
        var added = boards.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty("location_id", out var location) && location.ValueKind == JsonValueKind.String &&
            location.GetString() == "Town").ToArray();
        var acceptedOrdinary = accepted.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == "");
        if (added.Length != 1 || !IsNativeTownBoard(added[0], acceptedOrdinary) ||
            !MatchesPrizeTicketEndpointInitialization(oldReward, newReward)) return false;
        newValues.Remove(newValues.Single(IsTownBoard));
        if (!JsonNode.DeepEquals(original, normalized)) return false;

        // Comparison only: native Town.MakeMapModifications adds these endpoints.
        // All other durable state, including accepted/active orders, must stay equal.
        afterRows["quests.special_order_boards"] = oldBoards;
        afterRows["player.prize_ticket_reward"] = oldReward;
        return beforeBoundary == afterBoundary! with { PersistentStateSha256 = HashCanonical(afterRows) };
    }

    private static bool IsTownBoard(JsonNode? row) => row is JsonObject board &&
        StringEquals(board["location_id"], "Town");

    private static bool IsNativeTownBoard(JsonElement value, bool accepted)
    {
        try
        {
            var board = value.Deserialize<SpecialOrderBoardRef>(JsonDefaults.Options);
            if (board is null || board.BoardType != "" || board.LocationId != "Town" ||
                board.ActionToken != "SpecialOrders" || board.ActionRaw != "SpecialOrders" ||
                board.ActionTileX is < 61 or > 63 or null || board.ActionTileY != 93 ||
                !board.Unlocked || board.AcceptedThisCycle != accepted || board.MenuOpen || board.DialogueReadyForBoard ||
                board.Offers.Length > 2 ||
                !JsonNode.DeepEquals(JsonNode.Parse(value.GetRawText()), JsonSerializer.SerializeToNode(board, JsonDefaults.Options)))
                return false;
            return board.Offers.Select((offer, index) => offer.SelectionIndex == index &&
                    offer.SelectionSide == (index == 0 ? "left" : "right") && offer.Order.OrderType == "" &&
                    offer.OfferFingerprint == SpecialOrderOfferIdentity.Compute(offer.Order)).All(valid => valid);
        }
        catch (JsonException) { return false; }
    }
}
