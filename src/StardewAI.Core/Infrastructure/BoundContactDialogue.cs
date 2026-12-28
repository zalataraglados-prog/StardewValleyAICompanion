using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// This is a restriction on an ordinary close, not permission to handle an NPC question.
public static class BoundContactDialogue
{
    public const string ParameterName = "expected_dialogue_speaker";

    public static bool IsDialogueBox(SnapshotEnvelope snapshot) =>
        ActiveMenuTypeForCandidate(snapshot) == "DialogueBox";

    public static string? Match(ActionQueueItem contact, SnapshotEnvelope source, SnapshotEnvelope fresh)
    {
        if (contact.OptionId is not ("executor.social_interact" or "executor.quest_npc_interact") ||
            string.IsNullOrWhiteSpace(source.SaveId.Value) || source.SaveId.Value != fresh.SaveId.Value ||
            string.IsNullOrWhiteSpace(source.PlayerId.Value) || source.PlayerId.Value != fresh.PlayerId.Value ||
            source.GameVersion != fresh.GameVersion || source.GameTick > fresh.GameTick) return null;
        var speaker = Speaker(source);
        if (string.IsNullOrWhiteSpace(speaker) || speaker != Speaker(fresh)) return null;

        string? Bound(string name) => contact.NormalizedCommand.Parameters.Where(p => p.Name == name)
            .Select(p => p.Value).Distinct(StringComparer.Ordinal).ToArray() is [var value] ? value : null;
        var location = Bound("target_location");
        if (Bound("npc_name") != speaker || string.IsNullOrWhiteSpace(location) ||
            !TryReadStrictStateFieldValue(source, "player", "location_id", out var from) ||
            !TryReadStrictStateFieldValue(fresh, "player", "location_id", out var to) ||
            from.ValueKind != JsonValueKind.String || to.ValueKind != JsonValueKind.String ||
            from.GetString() != location || to.GetString() != location) return null;

        bool SameInt(string section, string key) =>
            TryReadStrictStateFieldValue(source, section, key, out var a) && a.ValueKind == JsonValueKind.Number &&
            TryReadStrictStateFieldValue(fresh, section, key, out var b) && b.ValueKind == JsonValueKind.Number &&
            a.TryGetInt32(out var x) && b.TryGetInt32(out var y) && x == y;
        return SameInt("time", "total_days") && SameInt("player", "tile_x") && SameInt("player", "tile_y")
            ? speaker : null;
    }

    public static string Speaker(SnapshotEnvelope snapshot)
    {
        if (!TryReadStrictStateFieldValue(snapshot, "menus", "active_menu", out var menu) ||
            menu.ValueKind != JsonValueKind.Object || ReadString(menu, "type") != "DialogueBox" ||
            ReadNullableBool(menu, "is_open") != true || ReadNullableBool(menu, "event_up") != false ||
            ReadNullableBool(menu, "is_sleep_prompt") != false || ReadNullableBool(menu, "is_tent_sleep_prompt") != false ||
            ReadNullableBool(menu, "dialogue_character_present") != true ||
            ReadNullableBool(menu, "dialogue_is_question") != false ||
            ReadNullableBool(menu, "dialogue_character_is_question") != false ||
            ReadNullableBool(menu, "dialogue_character_answer_callback_present") != false ||
            ReadNullableBool(menu, "dialogue_transitioning") is null ||
            ReadIntOptional(menu, "dialogue_response_count") != 0)
            return string.Empty;
        return ReadString(menu, "dialogue_speaker_name");
    }
}
