using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("locked", true)]
    [InlineData("stale", false)]
    [InlineData("different", false)]
    [InlineData("recovery", false)]
    [InlineData("gift", false)]
    [InlineData("open", false)]
    public void FriendshipDoorDefersOnlyTheBlockedGreetingTrip(string scenario, bool defer)
    {
        var frame = ApproachFrame("walk", 2, 8);
        var state = frame.State["locations"].Deserialize<JsonObject>()!;
        var grid = state["collision_grid"]!["value"]!;
        grid["location_id"] = "Farm";
        grid["notable_tiles"] = JsonSerializer.SerializeToNode(Enumerable.Range(0, (int)grid["height"]!).Select(y => new
        {
            tile_x = 5, tile_y = y, collision_blocked = true, native_collision_blocked = true,
            interior_door = y == 4, friendship_door = y == 4,
            friendship_door_allowed_now = scenario == "open", friendship_door_green_rain_override = false
        }));
        frame.State["locations"] = JsonSerializer.SerializeToElement(state);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var contact = SocialObjective(scenario == "gift");
        if (scenario == "different") contact["target_location"] = "Town";
        var ranking = new JsonObject
        {
            ["objective_continuation_filter"] = new JsonObject
            {
                ["active"] = true, ["selected_candidate_count"] = 0, ["objective"] = contact.DeepClone(),
                ["exclusive_recovery_override"] = scenario == "recovery"
            },
            ["goal_resolution"] = new JsonObject { ["source_state_hash"] = frame.StateHash }
        };
        var day = new List<JsonObject>();
        Assert.Equal(defer, QueueReplanFilter.TryDeferDoorGreeting(day, contact, ranking,
            JsonSerializer.SerializeToNode(frame)!.AsObject(), scenario == "stale" ? "other" : frame.StateHash));
        if (!defer) { Assert.Empty(day); return; }

        JsonNode Travel(string name, string map) => JsonSerializer.SerializeToNode(new
        {
            kind = "route_connector_tile", option_id = "social.talk_npc", candidate_id = $"social:talk:{name}:route:Town:2,4",
            parameters = new Dictionary<string, string>
            {
                ["npc_name"] = name, ["target_location"] = map,
                ["continuation.npc_name"] = name, ["continuation.target_location"] = map,
                ["continuation.option_id"] = "social.talk_npc"
            }.Select(pair => new { name = pair.Key, value = pair.Value })
        })!;
        var npc = (string)contact["npc_name"]!;
        var rows = new JsonArray(Travel(npc, "Farm"), Travel(npc, "Forest"), Travel("Jodi", "Farm"));
        Assert.True(JsonNode.DeepEquals(new JsonArray(rows[1]!.DeepClone(), rows[2]!.DeepClone()),
            QueueReplanFilter.FilterSuppressedContinuations(rows, day)));
    }
}
