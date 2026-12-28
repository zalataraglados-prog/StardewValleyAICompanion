using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    private const string DoorGreeting = "greeting_behind_friendship_door";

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

        AddSuppressedContinuation(day, new JsonObject
        {
            ["kind"] = DoorGreeting, ["option_id"] = "social.talk_npc",
            ["npc_name"] = npc, ["target_location"] = map
        });
        return true;
    }
}
