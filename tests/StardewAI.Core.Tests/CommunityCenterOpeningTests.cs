using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed class CommunityCenterOpeningTests
{
    private const string Key = "611439/j 4/t 800 1300/w sunny/a 0 54/H";
    private const string Option = "community_center.donate_bundle_items";

    [Theory]
    [InlineData("BusStop", 800, "Town")]
    [InlineData("Town", 900, "BusStop")]
    public void OpeningPricesTheRequiredLandingAndDispatchesOneConnector(string origin, int clock, string next)
    {
        var row = Assert.Single(Offers(Frame(origin, clock)));
        Assert.True(row.Available);
        Assert.Equal("route_connector_tile", row.Kind);
        string Value(string key) => row.Parameters.Single(p => p.Name == key).Value;
        Assert.Equal(next, Value("expected_target_location"));
        Assert.Equal("initial_unlock_pending", Value("continuation.lifecycle_stage"));
        Assert.Equal("Town", Value("continuation.target_location"));
        var cutoff = int.Parse(Value("route.latest_first_finish_minute"));
        if (origin == "BusStop")
        {
            Assert.Equal(780, cutoff);
            Assert.Equal("0", Value("expected_arrival_tile_x"));
            Assert.Equal("54", Value("expected_arrival_tile_y"));
        }
        else
        {
            var follow = int.Parse(Value("route.projected_followup_minutes"));
            Assert.True(follow > 0);
            Assert.Equal(780 - follow, cutoff);
            Assert.Equal("Town", Value("route.projected_end_map"));
            Assert.Equal("54", Value("route.projected_end_y"));
        }
    }

    [Theory]
    [InlineData("early")]
    [InlineData("too_late_to_walk")]
    [InlineData("return_late")]
    [InlineData("after")]
    [InlineData("rain")]
    [InlineData("unknown_weather")]
    [InlineData("ambiguous_weather")]
    [InlineData("day_four")]
    [InlineData("missing_calendar")]
    [InlineData("clock_mismatch")]
    [InlineData("farmhand")]
    [InlineData("wrong_entry")]
    [InlineData("missing_return_edge")]
    [InlineData("unresolved")]
    [InlineData("already_landed")]
    [InlineData("other_route")]
    [InlineData("seen")]
    [InlineData("active")]
    [InlineData("unlocked")]
    [InlineData("pending")]
    [InlineData("wrong_asset")]
    [InlineData("unlocked_asset")]
    [InlineData("bad_key")]
    public void OpeningNeedsAFeasibleNativeWindowAndRoute(string variant)
    {
        var clock = variant switch
        {
            "early" => 750, "after" => 1310, "too_late_to_walk" => 1250,
            "return_late" => 1220, _ => 900
        };
        var map = variant is "return_late" or "missing_return_edge" or "already_landed" ? "Town" : "BusStop";
        Assert.Empty(Offers(Frame(map, clock, variant)));
    }

    private static EventCandidate[] Offers(SnapshotEnvelope frame) =>
        Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(frame, [Option], true).Options)
            .EventCandidates.Where(c => c.AvailabilityClass == "community_center_opening_rolling_route").ToArray();

    private static SnapshotEnvelope Frame(string map, int clock, string variant = "")
    {
        var snapshot = CommunityCenterDonationMainlineTests.RemoteSnapshot(
            CommunityCenterDonationMainlineTests.Snapshot(1));
        var data = JsonSerializer.SerializeToNode(snapshot.State)!.AsObject();
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new
        {
            value, status = "available", source = new { kind = "game_object", path = "test" },
            adapter = "test", read_at_tick = 1, confidence = 1
        })!;
        var world = data["world_progress"]!;
        var center = world["community_center"]!["value"]!;
        center["route_state"] = variant == "other_route" ? "joja_locked" : "undecided";
        center["can_read_junimo_text"] = false;
        center["lifecycle"] = JsonSerializer.SerializeToNode(new
        {
            schema_version = "community_center_lifecycle.v1", projection_status = "complete_locked_base_1.6.15",
            stage = "initial_unlock_pending", door_unlock_received = variant == "unlocked",
            door_unlock_pending = variant == "pending",
            initial_unlock_event = new
            {
                event_id = "611439", source_asset = variant == "wrong_asset" ? "other" : "Data/Events/Town",
                event_key = variant == "bad_key" ? "611439" : Key, expected_event_key = Key,
                asset_locked = variant != "unlocked_asset", event_key_matches_locked_base = true,
                event_seen = variant == "seen", event_active = variant == "active"
            }
        });
        if (variant != "missing_calendar") world["game_state_query_calendar_state"] = Field(new
        {
            days_played = variant == "day_four" ? 4 : 5, current_total_day = 4,
            time_of_day = variant == "clock_mismatch" ? 800 : clock
        });
        data["time"]!["time"] = Field(clock);
        var weather = new List<object> { new { location_context_id = "Island", is_raining = true } };
        if (variant != "unknown_weather")
            weather.Add(new { location_context_id = "Default", is_raining = variant == "rain" });
        if (variant == "ambiguous_weather")
            weather.Add(new { location_context_id = "Default", is_raining = true });
        data["time"]!["location_context_weather"] = Field(weather);
        data["player"]!["multiplayer_runtime"] = Field(new { context_is_main_player = variant != "farmhand" });
        data["player"]!["location_id"] = Field(map);
        if (variant == "already_landed")
        {
            data["player"]!["tile_x"] = Field(0);
            data["player"]!["tile_y"] = Field(54);
        }
        var next = map == "Town" ? "BusStop" : "Town";
        var y = variant == "wrong_entry" ? 53 : 54;
        var edges = new List<object>
        {
            new { kind = "warp", resolved = true, from_location = "Town", from_x = 10, from_y = 10,
                target_location = "BusStop", target_x = 9, target_y = 10 }
        };
        if (variant != "missing_return_edge")
            edges.Add(new { kind = "warp", resolved = variant != "unresolved", from_location = "BusStop",
                from_x = 10, from_y = 10, target_location = "Town", target_x = 0, target_y = y });
        var locations = data["locations"]!;
        locations["route_graph"] = Field(new { status = "complete", edges });
        locations["route_connectors"] = Field(new
        {
            location_id = map, connectors = new[] { new { kind = "warp", tile_x = 10, tile_y = 10,
                target_location = next, target_x = next == "Town" ? 0 : 9, target_y = next == "Town" ? y : 10,
                source_property = "GameLocation.warps", resolved = true } }
        });
        var state = data.Deserialize<Dictionary<string, JsonElement>>()!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state), State = state, GameTick = snapshot.GameTick,
            RealTimestamp = snapshot.RealTimestamp, Completeness = snapshot.Completeness
        };
    }
}
