using System.Text.Json;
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
        var frame = Snapshot(JsonSerializer.Serialize(new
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
        Assert.Equal(expected, CandidateOptionAvailabilityEvaluator.ClosedDoorBeforeContact(frame, "Room", "Visitor", 1, 1));
        Assert.False(CandidateOptionAvailabilityEvaluator.ClosedDoorBeforeContact(frame, "Room", "Visitor", 4, 1));
    }
}
