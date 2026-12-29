using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("public", 1)]
    [InlineData("same", 0)]
    [InlineData("private", 0)]
    [InlineData("moving", 0)]
    [InlineData("ambiguous", 0)]
    [InlineData("unknown_gate", 0)]
    [InlineData("day", 0)]
    [InlineData("stale", 0)]
    [InlineData("hash", 0)]
    [InlineData("talked", 0)]
    [InlineData("no_origin", 0)]
    public void DoorReviewReopensOnlyAnObservedPublicApproach(string scenario, int expected)
    {
        var deferred = new JsonObject
        {
            ["kind"] = "greeting_behind_friendship_door", ["option_id"] = "social.talk_npc",
            ["target_location"] = "Room", ["npc_name"] = "Visitor", ["from_x"] = "1", ["from_y"] = "1",
            ["blocked_x"] = 8, ["blocked_y"] = 1
        };
        if (scenario == "no_origin") deferred.Remove("from_x");
        var independent = deferred.DeepClone().AsObject();
        independent["kind"] = "social";
        var day = new List<JsonObject> { deferred, independent };
        static object F(object value) => new { status = "available", value };
        var actor = new
        {
            name = "Visitor", location_id = "Room", current_instance_loaded = true, is_busy = false,
            has_controller = scenario == "moving", is_invisible = false, is_sleeping = false,
            talked_to_today = scenario == "talked", tile_y = 1,
            tile_x = scenario switch { "same" => 8, "private" => 7, _ => 4 }
        };
        var room = new
        {
            location_id = "Room", projection_status = "exact_current_date_static_native_walkability",
            map_width = 10, map_height = 3,
            static_walkable_tile_ranges = new[] { new { y = 1, start_x = 0, end_x = 9 } },
            static_walkable_tile_count = 10, unsupported_route_action_tiles = Array.Empty<object>(),
            unsupported_route_action_tile_count = 0, unsupported_route_action_record_count = 0,
            action_gates = new[] { new { tile_y = 1, tile_x = scenario == "unknown_gate" ? 2 : 5, kind = "door_action" } }
        };
        var state = JsonSerializer.SerializeToElement(new
        {
            time = new { time = F(1220), total_days = F(5) },
            npcs = new { social_interaction = F(scenario == "ambiguous" ? new[] { actor, actor } : new[] { actor }) },
            locations = new { social_route_date_evidence = F(new
            {
                schema_version = "social_route_date_evidence.v2", locations = new[] { room },
                capture_total_days = scenario == "day" ? 4 : 5, capture_time = scenario == "stale" ? 930 : 1220
            }) }
        }).Deserialize<Dictionary<string, JsonElement>>()!;
        var frame = new SnapshotEnvelope { State = state, StateHash = SnapshotHash.ComputeStateHash(state) };
        var current = JsonSerializer.SerializeToNode(frame)!.AsObject();
        Assert.Equal(expected, QueueReplanFilter.RecheckDoorGreetings(day, current, scenario == "hash" ? "other" : frame.StateHash));
        Assert.Contains(independent, day);
        Assert.Equal(2 - expected, day.Count);
        Assert.Equal(0, QueueReplanFilter.RecheckDoorGreetings(day, current, "other"));
    }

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

        Assert.Equal("2", (string?)Assert.Single(day)["from_x"]);
        Assert.Equal(8, (int?)day[0]["blocked_x"]);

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
