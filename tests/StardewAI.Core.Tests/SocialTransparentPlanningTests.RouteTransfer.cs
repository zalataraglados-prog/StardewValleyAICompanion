using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    [Theory]
    [InlineData("split", false)]
    [InlineData("blocked_edge", false)]
    [InlineData("gate", true)]
    [InlineData("reverse", false)]
    [InlineData("connected", true)]
    [InlineData("same_bank", true)]
    [InlineData("alternate_arrival", true)]
    [InlineData("entry_unknown", true)]
    [InlineData("missing", true)]
    [InlineData("special", true)]
    [InlineData("old_time", true)]
    [InlineData("old_day", true)]
    [InlineData("bad_count", true)]
    [InlineData("duplicate", true)]
    [InlineData("partial", true)]
    public void ConnectorChainUsesTheBankOfArrivalWhenTheGridIsKnown(string scenario, bool expected)
    {
        var frame = QuestContactRoute("introduction", "SeedShop");
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        var edges = locations["route_graph"]!["value"]!["edges"]!.AsArray();
        static JsonNode Warp(string source, int x, int y, string target, int arrivalY) =>
            JsonSerializer.SerializeToNode(new { kind = "warp", from_location = source, from_x = x, from_y = y,
                target_location = target, target_x = 4, target_y = arrivalY, resolved = true })!;
        var arrivalY = scenario == "reverse" ? 1 : scenario == "entry_unknown" ? 7 : 12;
        edges[0]!["target_y"] = arrivalY;
        locations["route_connectors"]!["value"]!["connectors"]![0]!["target_y"] = arrivalY;
        edges[1] = Warp("Farm", 7, scenario is "same_bank" or "reverse" ? 13 : scenario == "blocked_edge" ? 7 : 1, "SeedShop", 1);
        if (scenario == "special") edges[1]!["kind"] = "magic_warp";
        if (scenario == "alternate_arrival")
        {
            // Both paths start in Town and share the approach to the crossing.
            // Only the later arrival on its north bank can reach the shop.
            edges[0]!["target_location"] = "Approach";
            locations["route_connectors"]!["value"]!["connectors"]![0]!["target_location"] = "Approach";
            edges.Add(Warp("Approach", 2, 1, "Farm", 12));
            edges.Add(Warp("Approach", 3, 2, "Farm", 1));
        }
        var time = frame.State["time"].Deserialize<JsonObject>()!;
        time["total_days"] = JsonSerializer.SerializeToNode(new { status = "available", value = 3 });
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        var ranges = Enumerable.Range(0, 15).Where(y => y != 7 || scenario == "connected")
            .Select(y => new { y, start_x = 0, end_x = 6 }).ToArray();
        var map = new
        {
            location_id = "Farm", projection_status = "exact_current_date_static_native_walkability",
            map_width = 7, map_height = 15, static_walkable_tile_ranges = ranges,
            static_walkable_tile_count = scenario == "bad_count" ? 1 : 7 * ranges.Length,
            unsupported_route_action_tiles = Array.Empty<object>(), unsupported_route_action_tile_count = 0,
            unsupported_route_action_record_count = 0,
            action_gates = scenario == "gate" ? new object[] { new { tile_x = 1, tile_y = 7 } } : Array.Empty<object>()
        };
        var maps = scenario == "duplicate" ? new[] { map, map } : new[] { map };
        if (scenario != "missing")
            locations["social_route_date_evidence"] = JsonSerializer.SerializeToNode(new { status = "available",
                value = new
                {
                    schema_version = "social_route_date_evidence.v2", capture_total_days = scenario == "old_day" ? 2 : 3,
                    capture_time = scenario == "old_time" ? 2350 : time["time"]!["value"]!.GetValue<int>(),
                    projection_status = "current_date_static_route_and_gate_evidence_complete_movement_timing_pending",
                    all_location_static_walkability_complete = scenario != "partial", location_count = maps.Length, locations = maps
                } });
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var options = evaluator.Evaluate(frame, ["social.talk_npc", "social.gift_npc", "quest.advance"]);
        foreach (var option in options.Options)
        {
            var any = option.SocialCandidates.Any(c => c.Available) || option.EventCandidates.Any(c => c.Available);
            Assert.Equal(expected, any);
        }
        Assert.Equal(3, options.Options.Length);
    }
}
