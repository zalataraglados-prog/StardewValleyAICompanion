using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    [Theory]
    [InlineData("private", 659, false)]
    [InlineData("private", 660, true)]
    [InlineData("private", 681, true)]
    [InlineData("public", 681, false)]
    [InlineData("next-public", 689, true)]
    [InlineData("next-public", 690, false)]
    [InlineData("left-again", 690, false)]
    [InlineData("later-private", 721, true)]
    [InlineData("in-motion", 681, false)]
    [InlineData("open", 681, false)]
    [InlineData("around", 681, false)]
    [InlineData("malformed", 681, false)]
    [InlineData("no-tile", 681, false)]
    [InlineData("no-map", 681, false)]
    [InlineData("same-side", 681, false)]
    [InlineData("stale", 681, false)]
    [InlineData("visitor-stationary", 681, true)]
    public void ReturnWindowNeedsTheSameClosedDoorAtBothStops(string scenario, int arrival, bool blocked)
    {
        var frame = RemoteRoom(scenario is "open" or "around" ? scenario : "closed");
        var npcs = JsonNode.Parse(frame.State["npcs"].GetRawText())!;
        npcs["social_interaction"]!["value"]![0]!["has_controller"] = scenario != "visitor-stationary";
        var schedule = npcs["schedules"]!["value"]![0]!;
        if (scenario == "stale") schedule["schedule_key"] = "different";
        static JsonObject Stop(int clock, string map, int x) => new()
        {
            ["time"] = clock, ["target_location_name"] = map,
            ["target_tile_x"] = x, ["target_tile_y"] = 1,
            ["route_count"] = 0, ["adjacent_route_pixel_distance"] = 0
        };
        var current = Stop(1010, "Room", 6);
        if (scenario == "in-motion") current["route_count"] = 1;
        var back = Stop(1100, "Room", scenario == "public" ? 1 : 5);
        if (scenario == "no-tile") back.Remove("target_tile_x");
        if (scenario == "no-map") back.Remove("target_location_name");
        var entries = new JsonArray(current, Stop(1030, "Plaza", 1), back);
        if (scenario == "malformed") entries.Add(Stop(1100, "Room", 5));
        if (scenario == "next-public") entries.Add(Stop(1130, "Room", 1));
        if (scenario is "left-again" or "later-private") entries.Add(Stop(1130, "Hall", 2));
        if (scenario == "later-private") entries.Add(Stop(1200, "Room", 6));
        schedule["entries"] = entries;
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);

        // This check concerns only the door. The calendar handles time spent on another map.
        Assert.Equal(blocked, CandidateOptionAvailabilityEvaluator.ClosedDoorBeforeContact(
            frame, "Room", "Visitor", scenario == "same-side" ? 4 : 1, 1, arrival));
    }
}
