using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    [Theory]
    [InlineData("closed", true)]
    [InlineData("desk", true)]
    [InlineData("open", false)]
    [InlineData("unknown", false)]
    [InlineData("other_map", false)]
    [InlineData("around", false)]
    [InlineData("moving", false)]
    [InlineData("leaving", false)]
    [InlineData("public_next", false)]
    [InlineData("different_schedule", false)]
    [InlineData("stale_time", false)]
    [InlineData("stale_day", false)]
    [InlineData("invalid_map", false)]
    [InlineData("wall", false)]
    public void DirectContactRequiresTheClosedDoorToSeparateBothStands(string scenario, bool expected)
    {
        var frame = RemoteRoom(scenario);
        Assert.Equal(expected, CandidateOptionAvailabilityEvaluator.ClosedDoorBeforeContact(frame, "Room", "Visitor", 1, 1));
        Assert.False(CandidateOptionAvailabilityEvaluator.ClosedDoorBeforeContact(frame, "Room", "Visitor", 4, 1));
    }

    [Theory]
    [InlineData("public_next", 1, 629, false)]
    [InlineData("public_next", 2, 629, false)]
    [InlineData("public_next", 2, 630, true)]
    [InlineData("public_next", 2, 631, true)]
    [InlineData("closed", 2, 629, false)]
    [InlineData("open", 2, 629, true)]
    [InlineData("around", 2, 629, true)]
    [InlineData("moving", 2, 629, true)]
    [InlineData("invalid_map", 2, 629, true)]
    [InlineData("stale_time", 2, 629, true)]
    [InlineData("different_schedule", 2, 629, true)]
    [InlineData("missing_tile", 2, 629, true)]
    [InlineData("other_side", 2, 629, true)]
    public void SocialTripChecksTheActualDestinationDoorUntilTheNextDeparture(string scenario, int hops,
        int arrival, bool allowed)
    {
        var frame = RemoteRoom(scenario);
        var destination = hops > 1 ? "route.projected_end_" : "expected_arrival_tile_";
        var row = new PolicyEventCandidatePrediction
        {
            Kind = "route_connector_tile", OptionId = "social.talk_npc", Parameters = [
                new() { Name = "continuation.option_id", Value = "social.talk_npc" },
                new() { Name = "continuation.target_location", Value = "Room" },
                new() { Name = "continuation.npc_name", Value = "Visitor" },
                new() { Name = "social_route.position_source", Value = "npcs.social_interaction.current_loaded_instance" },
                new() { Name = "social_route.remaining_connector_count", Value = hops.ToString() },
                new() { Name = "expected_target_location", Value = hops > 1 ? "Plaza" : "Room" },
                new() { Name = "route.projected_end_map", Value = "Room" },
                new() { Name = destination + "x", Value = scenario == "other_side" ? "4" : "1" },
                new() { Name = destination + "y", Value = scenario == "missing_tile" ? "" : "1" }
            ]
        };
        (int? Earliest, int Latest) window = (null, 1260);
        Assert.Equal(allowed, new PlannedDayClose(frame, 1020).AllowsSocialTrip(row, arrival, hops > 1 ? 4 : 0, ref window));
    }

    [Theory]
    [InlineData("stationary", 629, true)]
    [InlineData("arrived", 629, true)]
    [InlineData("arrived", 630, false)]
    [InlineData("arrived", 631, false)]
    [InlineData("arrived", 619, false)]
    [InlineData("arrived", null, false)]
    [InlineData("stationary", null, false)]
    [InlineData("remaining", 629, false)]
    [InlineData("unknown", 629, false)]
    [InlineData("offset", 629, false)]
    [InlineData("different-map", 629, false)]
    [InlineData("not-yet", 629, false)]
    [InlineData("duplicate", 629, false)]
    [InlineData("busy", 629, false)]
    [InlineData("other-side", 629, false)]
    [InlineData("missing-next", 629, false)]
    [InlineData("wrong-schedule", 629, false)]
    [InlineData("unrelated-movement", 629, false)]
    public void DoorAtTheCurrentStopOnlyBlocksUntilTheNextDeparture(string scenario, int? arrival, bool blocked)
    {
        var frame = RemoteRoom("leaving");
        var npcs = JsonNode.Parse(frame.State["npcs"].GetRawText())!;
        var person = npcs["social_interaction"]!["value"]![0]!;
        person["has_controller"] = scenario != "stationary";
        person["is_busy"] = scenario == "busy";
        var schedule = npcs["schedules"]!["value"]![0]!;
        if (scenario == "wrong-schedule") schedule["schedule_key"] = "other";
        var entries = schedule["entries"]!.AsArray();
        if (scenario == "missing-next") entries[0]!["target_location_name"] = "";
        var prior = new JsonObject
        {
            ["time"] = scenario switch { "duplicate" => 1030, "not-yet" => 1025, _ => 1010 },
            ["target_location_name"] = scenario == "different-map" ? "Hall" : "Room",
            ["target_tile_x"] = scenario == "offset" ? 5 : 6,
            ["target_tile_y"] = 1,
            ["route_count"] = scenario == "remaining" ? 1 : 0,
            ["adjacent_route_pixel_distance"] = scenario == "unrelated-movement" ? 64 : 0
        };
        if (scenario == "unknown") prior.Remove("route_count");
        entries.Insert(0, prior);
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        Assert.Equal(blocked, CandidateOptionAvailabilityEvaluator.ClosedDoorBeforeContact(frame, "Room",
            "Visitor", scenario == "other-side" ? 4 : 1, 1, arrival));
    }

    private static SnapshotEnvelope RemoteRoom(string scenario)
    {
        static object Field(object value) => new { status = "available", value };
        var desk = scenario == "desk";
        var ranges = Enumerable.Range(0, 3).SelectMany(y => new[]
        {
            new { y, start_x = 0, end_x = y == 0 && scenario == "around" ? 3 : 2 },
            new { y, start_x = 4, end_x = y == 2 && desk ? 4 : 6 }
        }).ToArray();
        var room = new
        {
            location_id = "Room", projection_status = "exact_current_date_static_native_walkability",
            map_width = 7, map_height = 3, static_walkable_tile_ranges = ranges,
            static_walkable_tile_count = scenario == "invalid_map" ? 1 : ranges.Sum(r => r.end_x - r.start_x + 1),
            unsupported_route_action_tiles = Array.Empty<object>(), unsupported_route_action_tile_count = 0,
            unsupported_route_action_record_count = 0,
            action_gates = new[] { new { kind = "door_action", source_property = "Buildings.Action",
                tile_x = scenario == "wall" ? 2 : 3, tile_y = 1,
                closed_friendship_entry = scenario == "unknown" ? (bool?)null : scenario != "open" } }
        };
        return Snapshot(JsonSerializer.Serialize(new
        {
            time = new { total_days = Field(1), time = Field(1020) },
            locations = new { social_route_date_evidence = Field(new
            {
                schema_version = "social_route_date_evidence.v2", capture_time = scenario == "stale_time" ? 1000 : 1020,
                capture_total_days = scenario == "stale_day" ? 0 : 1, locations = new[] { room }
            }) },
            npcs = new
            {
                social_interaction = Field(new[] { new
                {
                    name = "Visitor", location_id = scenario == "other_map" ? "Plaza" : "Room",
                    current_instance_loaded = true, has_controller = scenario == "moving", is_busy = false,
                    ignore_schedule_today = false, follow_schedule = true, schedule_loaded = true, schedule_key = "spring",
                    tile_x = 6, tile_y = 1
                } }),
                schedules = Field(new[] { new
                {
                    name = "Visitor", follow_schedule = true, ignore_schedule_today = false, schedule_loaded = true,
                    schedule_key = scenario == "different_schedule" ? "summer" : "spring",
                    entries = new[] { new { time = 1030, target_location_name = scenario == "leaving" ? "Plaza" : "Room",
                        target_tile_x = scenario == "public_next" ? 1 : 5, target_tile_y = 2 } }
                } })
            }
        }));
    }
}
