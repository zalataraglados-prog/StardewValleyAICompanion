using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    private const string DoorGreeting = StardewAI.Core.Training.DailyObjectiveFilter.DoorGreeting;

    // Keep just the trip to the inaccessible room off the list. The loaded NPC may
    // leave it today; a newly legal local interaction must also be allowed to compete.
    public static bool TryDeferDoorGreeting(List<JsonObject> day, JsonObject objective,
        JsonObject? ranking, JsonObject current, string hash)
    {
        var npc = ReadString(objective, "npc_name");
        var map = ReadString(objective, "target_location");
        if (ReadString(objective, "kind") != "social" || ReadString(objective, "option_id") != "social.talk_npc" ||
            string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(map) || string.IsNullOrWhiteSpace(hash) ||
            ReadString(current, "state_hash") != hash || !ShouldReleaseUnavailableContinuation(objective, ranking) ||
            ranking?["objective_continuation_filter"] is not JsonObject filter ||
            !JsonNode.DeepEquals(filter["objective"], objective) || (bool?)filter["exclusive_recovery_override"] == true ||
            ranking["goal_resolution"] is not JsonObject resolution || ReadString(resolution, "source_state_hash") != hash ||
            current.Deserialize<SnapshotEnvelope>() is not { } snapshot ||
            SocialCandidateBuilder.Build(snapshot, "social.talk_npc").Where(row =>
                row.CandidateId == "social:talk:" + npc).Take(2).ToArray() is not [var talk] ||
            talk.LocationId != map || talk.Available ||
            !talk.BlockReasons.Contains(SocialCandidateBuilder.FriendshipGateBlock)) return false;

        var person = DoorContact(current, npc, map);
        var player = current["state"]?["player"] as JsonObject;
        AddSuppressedContinuation(day, new JsonObject
        {
            ["kind"] = DoorGreeting, ["option_id"] = "social.talk_npc",
            ["npc_name"] = npc, ["target_location"] = map,
            ["from_x"] = ReadSnapshotField(player, "tile_x"), ["from_y"] = ReadSnapshotField(player, "tile_y"),
            ["blocked_x"] = person?["tile_x"]?.DeepClone(), ["blocked_y"] = person?["tile_y"]?.DeepClone()
        });
        return true;
    }

    private static JsonObject? DoorContact(JsonObject current, string npc, string map) =>
        current["state"]?["npcs"]?["social_interaction"] is JsonObject field &&
        ReadString(field, "status") == "available" && field["value"] is JsonArray people &&
        people.OfType<JsonObject>().Where(r => ReadString(r, "name") == npc).Take(2).ToArray() is [var row] &&
        ReadString(row, "location_id") == map ? row : null;

    // Only expire a door deferral. Never drop an independent failed walk,
    // quest, gift or trade, and never dispatch on the old observation.
    public static int RecheckDoorGreetings(List<JsonObject> day, JsonObject current, string hash)
    {
        if (day.Count == 0 || string.IsNullOrWhiteSpace(hash) || ReadString(current, "state_hash") != hash) return 0;
        SnapshotEnvelope? frame = null;
        return day.RemoveAll(stop =>
        {
            if (ReadString(stop, "kind") != DoorGreeting || ReadString(stop, "option_id") != "social.talk_npc" ||
                !int.TryParse(ReadString(stop, "from_x"), out var x) || !int.TryParse(ReadString(stop, "from_y"), out var y) ||
                !TryReadInt(stop, "blocked_x", out var oldX) || !TryReadInt(stop, "blocked_y", out var oldY))
                return false;
            var npc = ReadString(stop, "npc_name");
            var map = ReadString(stop, "target_location");
            if (DoorContact(current, npc, map) is not { } actor ||
                !TryReadInt(actor, "tile_x", out var newX) || !TryReadInt(actor, "tile_y", out var newY) ||
                (oldX, oldY) == (newX, newY)) return false;
            frame ??= current.Deserialize<SnapshotEnvelope>();
            return frame is not null && CandidateOptionAvailabilityEvaluator.MovedToPublicStand(
                frame, map, npc, (x, y), (oldX, oldY));
        });
    }
}
