using System.Text.Json.Nodes;

namespace StardewAI.LiveTrainingLoop;

// Opening a board is a replan boundary, not permission to take a particular offer.
public sealed record SpecialOrderBoardContinuation(string BoardKey, string Day, string Location, bool FromDialogue)
{
    internal const string Option = "quest.accept_special_order";

    public static SpecialOrderBoardContinuation? FromVerifiedOpen(JsonObject execution, JsonObject before)
    {
        if (execution["source_planning_option_id"]?.GetValue<string>() != Option ||
            !QueueReplanFilter.IsTrainingVerifiedExecution(execution) ||
            execution["selected_queue_candidate_completed"]?.GetValue<bool>() != true)
            return null;

        var dialogue = execution["option_id"]?.GetValue<string>() == "executor.close_menu";
        if (!dialogue && execution["option_id"]?.GetValue<string>() != "executor.interact")
            return null;
        var prefix = dialogue ? Option + ":dialogue:" : Option + ":open:";
        var id = execution["effective_selected_candidate_id"]?.GetValue<string>();
        var day = QueueReplanFilter.SnapshotDayKey(before);
        var location = before["state"]?["player"]?["location_id"]?["value"]?.GetValue<string>();
        if (id is null || !id.StartsWith(prefix, StringComparison.Ordinal) ||
            id.Length == prefix.Length || day.Length == 0 || string.IsNullOrEmpty(location))
            return null;
        return new(id[prefix.Length..], day, location, dialogue);
    }

    public string? NextKind(JsonObject fresh)
    {
        var state = fresh["state"];
        if (Day != QueueReplanFilter.SnapshotDayKey(fresh) ||
            Location != state?["player"]?["location_id"]?["value"]?.GetValue<string>() ||
            state?["menus"]?["active_menu"]?["value"] is not JsonObject menu ||
            menu["is_open"]?.GetValue<bool>() != true ||
            state["quests"]?["special_order_boards"]?["value"] is not JsonArray boards)
            return null;

        var type = menu["type"]?.GetValue<string>();
        var dialogue = !FromDialogue && BoardKey == "DesertFestivalMarlon" && type == "DialogueBox";
        if (!dialogue && type != "SpecialOrdersBoard")
            return null;
        if (!dialogue && (state["time"]?["total_days"]?["value"] is not JsonValue days ||
            !days.TryGetValue<int>(out var today) || today < 0))
            return null;
        var boardType = BoardKey == "town" ? "" : BoardKey;
        // Older captures have only the quest projection; never ignore contradictory live menu facts.
        if (!dialogue && state["menus"]?["menu_specific_state"]?["value"] is JsonObject details &&
            (details["board_type"]?.GetValue<string>() != boardType ||
             details["accepted_this_cycle"]?.GetValue<bool>() != false))
            return null;
        var open = boards.OfType<JsonObject>()
            .Where(board => board[dialogue ? "dialogue_ready_for_board" : "menu_open"]?.GetValue<bool>() == true)
            .ToArray();
        if (open.Length != 1 || open[0]["location_id"]?.GetValue<string>() != Location ||
            open[0]["board_type"]?.GetValue<string>() != boardType ||
            open[0]["accepted_this_cycle"]?.GetValue<bool>() != false ||
            open[0]["unlocked"]?.GetValue<bool>() != true)
            return null;
        return dialogue ? "special_order_board_dialogue_advance" : "accept_special_order";
    }
}
