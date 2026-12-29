using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    [Theory]
    [InlineData("talk", true)]
    [InlineData("gift", true)]
    [InlineData("near", false)]
    [InlineData("festival", false)]
    [InlineData("friendship", false)]
    [InlineData("other_map", false)]
    [InlineData("unresolved", false)]
    [InlineData("other_door", false)]
    [InlineData("wrong_arrival", false)]
    [InlineData("not_observed", false)]
    [InlineData("stale_clock", false)]
    [InlineData("other_npc", false)]
    [InlineData("unreachable", false)]
    [InlineData("no_return", false)]
    [InlineData("closes_soon", false)]
    [InlineData("wrong_window", false)]
    public void WaitForOpeningCanUseTheWalkButCannotEnterOrCompleteTheVisit(string scenario, bool approach)
    {
        var source = Evening(810);
        var locations = source.State["locations"].Deserialize<JsonObject>()!;
        int doorX = scenario == "near" ? 59 : 68;
        const string kind = "locked_door_warp";
        var closes = scenario == "closes_soon" ? 910 : 1600;
        locations["route_connectors"]!["value"]!["connectors"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
        {
            kind, tile_x = doorX, tile_y = 16, target_location = "Town", target_x = scenario == "wrong_arrival" ? 3 : 4, target_y = 12,
            resolved = scenario != "unresolved"
        }));
        locations["route_gate_context"]!["value"] = JsonSerializer.SerializeToNode(new
        {
            current_time = scenario == "stale_clock" ? 800 : 810, location_id = scenario == "other_map" ? "Town" : "Farm",
            action_gates = new[] { new { kind, tile_x = doorX, tile_y = 16,
                target_location = scenario == "other_door" ? "Beach" : "Town", allowed_now = false,
                time_allowed = false, allowed_on_capture_date = true, friendship_allowed = scenario != "friendship",
                festival_closed = scenario == "festival", effective_open_time = scenario == "wrong_window" ? 930 : 900,
                effective_close_time = closes } }
        });
        if (scenario == "unreachable")
            locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
                new[] { (67,16), (69,16), (68,15), (68,17) }.Select(t => new { tile_x = t.Item1, tile_y = t.Item2, collision_blocked = true }));
        if (scenario == "no_return") locations["route_graph"]!["value"]!["edges"]!.AsArray().RemoveAt(1);
        source.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var option = scenario == "gift" ? "social.gift_npc" : "social.talk_npc";
        var row = new PolicyEventCandidatePrediction
        {
            OptionId = option, CandidateId = "visit", Kind = "route_connector_tile", Rank = 1, LocationId = "Farm",
            TileX = doorX, TileY = 16, EstimatedTicks = 1500, TimelineStatus = "deferred", AllowedToday = true,
            NextOpenTime = 900, EffectiveOpenTime = 900, ScheduledStartTime = 900, ScheduledWaitCost = 3000,
            ClosesAt = closes, GateReasons = ["route_gate_not_open_yet"], BlockReasons = ["connector_gate_closed"],
            Parameters =
            [
                new() { Name = "connector_kind", Value = kind },
                new() { Name = "expected_target_location", Value = "Town" },
                new() { Name = "expected_arrival_tile_x", Value = "4" },
                new() { Name = "expected_arrival_tile_y", Value = "12" },
                new() { Name = "npc_name", Value = "Clint" },
                new() { Name = "continuation.option_id", Value = option },
                new() { Name = "continuation.npc_name", Value = scenario == "other_npc" ? "Sam" : "Clint" },
                new() { Name = "continuation.target_location", Value = "Town" },
                new() { Name = "social_route.position_source", Value = scenario == "not_observed" ? "" : "npcs.social_interaction.current_loaded_instance" },
                new() { Name = "social_route.remaining_connector_count", Value = "1" },
                new() { Name = "continuation.slot_index", Value = "1" },
                new() { Name = "continuation.qualified_item_id", Value = "(O)16" }
            ]
        };
        var step = Assert.Single(ScheduleClose(source, row).Steps);
        Assert.Equal(approach ? "move_to_tile" : "wait_ticks", step.Kind);
        if (!approach) return;
        Assert.Equal(("Farm", 67, 16), (step.TargetLocation, step.TargetTileX, step.TargetTileY));
        Assert.Contains("candidate_id:visit", step.Preconditions);
        Assert.Contains(step.Parameters, p => p.Name == "continuation.option_id" && p.Value == option);
        Assert.Contains(step.Parameters, p => p.Name == "continuation.npc_name" && p.Value == "Clint");
        if (scenario == "gift")
            Assert.Contains(step.Parameters, p => p.Name == "continuation.qualified_item_id" && p.Value == "(O)16");
        Assert.Contains(step.Parameters, p => p.Name == "budget.planned_close_reserve" && int.Parse(p.Value) > 0);
        Assert.DoesNotContain(step.ExpectedEffects, e => e.Contains("friendship", StringComparison.Ordinal));
    }
}
