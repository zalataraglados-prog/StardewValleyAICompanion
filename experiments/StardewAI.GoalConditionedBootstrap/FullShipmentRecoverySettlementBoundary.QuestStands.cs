using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class FullShipmentRecoverySettlementBoundaryProjector
{
    // A verified stationary control wait can outlast a passer-by at the board.
    // Compare the raw offer too: persistent normalization drops can_accept and the fingerprint.
    internal static bool MatchesControlQuestStand(SnapshotEnvelope before, SnapshotEnvelope after,
        QueueExecutionStepReceipt[]? steps, FullShipmentRecoverySettlementBoundary expected,
        FullShipmentRecoverySettlementBoundary observed)
    {
        const string field = "daily_quest_offer";
        if (before.GameVersion != "1.6.15" || after.GameVersion != before.GameVersion ||
            steps is not [{ OptionId: "executor.wait_ticks", Status: "applied", AfterSnapshotFresh: true,
                PrimitiveVerificationStatus: "verified" } step] ||
            step.SourceStateHash != before.StateHash || step.AfterStateHash != after.StateHash ||
            step.BeforeGameTick != before.GameTick || step.AfterGameTick != after.GameTick ||
            !before.State.TryGetValue("quests", out var left) || left.ValueKind != JsonValueKind.Object ||
            !after.State.TryGetValue("quests", out var right) || right.ValueKind != JsonValueKind.Object ||
            !left.TryGetProperty(field, out var original) || !right.TryGetProperty(field, out var current))
            return false;

        var a = JsonNode.Parse(NormalizeEnvelope(original).GetRawText());
        var b = JsonNode.Parse(NormalizeEnvelope(current).GetRawText());
        if (!StripControlStand(a) || !StripControlStand(b) || !JsonNode.DeepEquals(a, b)) return false;

        var rows = PersistentStateRows(after).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        rows["quests." + field] = NormalizePersistentEnvelope("quests", field, original);
        return expected == observed with { PersistentStateSha256 = HashCanonical(rows) };
    }

    // Mirror the two derived observations in ProgressReadAdapter.DailyQuest.
    // Keep every diagnostic unrelated to the transient stand in the comparison.
    private static bool StripControlStand(JsonNode? node)
    {
        if (node is not JsonObject envelope || envelope["value"] is not JsonObject view ||
            view["blocked_diagnostics"] is not JsonArray diagnostics ||
            view["can_accept"] is not JsonValue accept || !accept.TryGetValue<bool>(out var canAccept) ||
            view["menu_clear"] is not JsonValue menu || !menu.TryGetValue<bool>(out var clear))
            return false;

        var reachable = view["stand_tile_x"] is not null;
        if (!StripRouteStands(envelope, "daily_quest_offer") ||
            !StringEquals(view["status"], canAccept && clear && reachable ? "ready" : "blocked"))
            return false;

        var missing = diagnostics.Where(d => StringEquals(d, "daily_quest_board_stand_tile_unavailable")).ToArray();
        if (missing.Length != (reachable ? 0 : 1)) return false;
        if (!reachable) diagnostics.Remove(missing[0]);
        return view.Remove("status");
    }

    // The bridge scans four neighbours against live collision. A passer-by
    // can change the usable stand even when the player is on another map.
    // Align only the temporary route comparison, never save or replay hashes.
    private static bool AlignQuestStands(SnapshotEnvelope source, Dictionary<string, JsonElement> rows)
    {
        if (!source.State.TryGetValue("quests", out var quests) || quests.ValueKind != JsonValueKind.Object)
            return false;
        var changed = false;
        foreach (var field in new[] { "daily_quest_offer", "special_order_boards", "mailbox_processing" })
        {
            var key = "quests." + field;
            if (!quests.TryGetProperty(field, out var original) || !rows.TryGetValue(key, out var current)) continue;
            var prior = NormalizePersistentEnvelope("quests", field, original);
            if (prior.GetRawText() == current.GetRawText()) continue;
            var a = JsonNode.Parse(prior.GetRawText());
            var b = JsonNode.Parse(current.GetRawText());
            if (!StripRouteStands(a, field) || !StripRouteStands(b, field) || !JsonNode.DeepEquals(a, b)) continue;
            rows[key] = prior;
            changed = true;
        }
        return changed;
    }

    private static bool StripRouteStands(JsonNode? node, string field)
    {
        if (node is not JsonObject envelope || !StringEquals(envelope["status"], "available")) return false;
        if (field == "special_order_boards")
            return envelope["value"] is JsonArray boards && boards.All(board =>
                board is JsonObject row && StripStand(row, "", out _));
        if (envelope["value"] is not JsonObject view) return false;
        // The mailbox bridge drops the endpoint itself when there is no stand.
        // A missing action does not establish that the same mailbox was observed.
        if (field == "mailbox_processing")
            return StripStand(view, "mailbox_", out var usable) && usable;
        // DailyQuestOfferRef.Available is derived from offer, board and stand.
        // A missing quest, an accepted flag or a changed board stays in the comparison.
        if (!StringEquals(view["board_location_id"], "Town") || !StringEquals(view["board_action_raw"], "Billboard 3") ||
            !view.ContainsKey("quest") || view["quest"] is not (null or JsonObject) ||
            !StripStand(view, "board_", out var reachable) ||
            view["available"] is not JsonValue flag || !flag.TryGetValue<bool>(out var available) ||
            available != (reachable && view["quest"] is JsonObject)) return false;
        return view.Remove("available");
    }

    private static bool StripStand(JsonObject row, string prefix, out bool reachable)
    {
        reachable = false;
        static bool HasText(JsonNode? node) => node is JsonValue value &&
            value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text);
        if (!HasText(row[prefix + "location_id"]) || !HasText(row[prefix + "action_raw"]) ||
            row[prefix + "action_tile_x"] is not JsonValue x || !x.TryGetValue<int>(out var ax) || ax < 0 ||
            row[prefix + "action_tile_y"] is not JsonValue y || !y.TryGetValue<int>(out var ay) || ay < 0 ||
            !row.TryGetPropertyValue("stand_tile_x", out var standX) ||
            !row.TryGetPropertyValue("stand_tile_y", out var standY)) return false;
        if (standX is not null || standY is not null)
        {
            if (standX is not JsonValue sx || !sx.TryGetValue<int>(out var col) || col < 0 ||
                standY is not JsonValue sy || !sy.TryGetValue<int>(out var line) || line < 0 ||
                Math.Abs((long)ax - col) + Math.Abs((long)ay - line) != 1) return false;
            reachable = true;
        }
        RemoveFields(row, "stand_tile_x", "stand_tile_y");
        return true;
    }
}
