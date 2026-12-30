using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    [Theory]
    [InlineData("social.talk_npc", false, "away", true)]
    [InlineData("social.gift_npc", false, "away", true)]
    [InlineData("social.talk_npc", true, "away", true)]
    [InlineData("social.gift_npc", true, "away", true)]
    [InlineData("social.talk_npc", false, "return", false)]
    [InlineData("social.gift_npc", true, "return", false)]
    [InlineData("social.talk_npc", false, "return_at_opening", false)]
    [InlineData("social.gift_npc", true, "return_at_opening", false)]
    [InlineData("social.talk_npc", false, "through_festival", true)]
    [InlineData("social.talk_npc", true, "through_festival", true)]
    [InlineData("social.gift_npc", false, "other_npc", false)]
    [InlineData("social.talk_npc", true, "unknown_schedule", false)]
    [InlineData("social.talk_npc", false, "wrong_exit", false)]
    [InlineData("social.talk_npc", false, "wrong_landing", false)]
    [InlineData("social.talk_npc", false, "stale", false)]
    [InlineData("social.talk_npc", false, "duplicate", false)]
    [InlineData("social.talk_npc", false, "unknown_opening", false)]
    [InlineData("social.talk_npc", false, "ordinary", false)]
    [InlineData("social.talk_npc", true, "later_departure", false)]
    public void SocialRouteAccountsForKnownReopeningBeforeLeavingAndWhileWaiting(
        string option, bool firstGate, string scenario, bool conflict)
    {
        var source = CompleteSocialSnapshot();
        var npc = source.State["npcs"].GetProperty("social_interaction").GetProperty("value").Deserialize<JsonArray>()!;
        var through = scenario == "through_festival";
        var destination = through ? "Museum" : "Park";
        npc[0]!["location_id"] = destination;
        var schedule = source.State["npcs"].GetProperty("schedules").Deserialize<JsonObject>()!;
        var person = schedule["value"]![0]!;
        if (scenario == "other_npc") person["name"] = "Other";
        if (scenario == "unknown_schedule") person["schedule_loaded"] = false;
        person["entries"] = JsonSerializer.SerializeToNode(new[]
        {
            // On a three-map trip the final walk still follows the reopening.
            new { time = through ? 1405 : scenario == "later_departure" ? 1600 : 1200, target_location_name = "Home" },
            new { time = scenario switch { "return" => 1330, "return_at_opening" => 1400, _ => 1700 },
                target_location_name = destination }
        });

        var next = firstGate ? "Park" : "Hall";
        var gate = new
        {
            kind = "ordinary_warp_active_festival", tile_x = firstGate ? 12 : scenario == "wrong_exit" ? 7 : 6,
            tile_y = firstGate ? 10 : 5, target_location = "Park", target_x = scenario == "wrong_landing" ? 2 : 3,
            target_y = 9, festival_location_id = "Park", native_festival_gate_active = true,
            ordinary_transit_allowed_now = false, allowed_now = false, allowed_on_capture_date = true,
            time_unrestricted_on_capture_date = false, effective_open_time = scenario == "unknown_opening" ? (int?)null : 1400,
            effective_close_time = 2600
        };
        var connector = new { kind = "warp", tile_x = 12, tile_y = 10, target_location = next, target_x = 3, target_y = 9, resolved = true };
        var edges = new JsonArray(JsonSerializer.SerializeToNode(new { kind = "warp", from_location = "Town",
            from_x = 12, from_y = 10, target_location = next, target_x = 3, target_y = 9, resolved = true }));
        if (!firstGate) edges.Add(JsonSerializer.SerializeToNode(new { kind = "warp", from_location = "Hall",
            from_x = 6, from_y = 5, target_location = "Park", target_x = 3, target_y = 9, resolved = true }));
        if (through) edges.Add(JsonSerializer.SerializeToNode(new { kind = "warp", from_location = "Park",
            from_x = 4, from_y = 8, target_location = destination, target_x = 2, target_y = 3, resolved = true }));

        var frame = CompleteSocialSnapshot(socialInteractionValue: npc.ToJsonString(), scheduleField: schedule.ToJsonString(),
            routeConnectorsValue: JsonSerializer.Serialize(new { location_id = "Town", connectors = new[] { connector } }),
            routeGraphValue: JsonSerializer.Serialize(new { edges }),
            routeGateContextValue: JsonSerializer.Serialize(new { location_id = "Town", action_gates = firstGate ? new[] { gate } : [] }));
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var clock = frame.State["time"].Deserialize<JsonObject>()!;
        clock["total_days"] = Field(120);
        frame.State["time"] = JsonSerializer.SerializeToElement(clock);
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        locations["social_route_date_evidence"] = Field(new
        {
            schema_version = "social_route_date_evidence.v2", capture_total_days = 120,
            capture_time = scenario == "stale" ? 850 : 900, location_count = 1,
            all_location_static_walkability_complete = true,
            projection_status = "current_date_static_route_and_gate_evidence_complete_movement_timing_pending",
            locations = new[] { new
            {
                location_id = "Hall", map_width = 20, map_height = 20,
                projection_status = "exact_current_date_static_native_walkability",
                static_walkable_tile_count = 400, static_walkable_tile_ranges = Enumerable.Range(0, 20)
                    .Select(y => new { y, start_x = 0, end_x = 19 }),
                unsupported_route_action_tiles = Array.Empty<object>(), unsupported_route_action_record_count = 0,
                unsupported_route_action_tile_count = 0,
                action_gates = scenario switch { "ordinary" => [], "duplicate" => [gate, gate], _ => new[] { gate } }
            } }
        });
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);

        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(frame, [option]);
        var row = Assert.Single(new EventCandidateRanker().Rank(new BaselineTrainingReport(), available, "grandpa.maximum_21"));
        Assert.Equal(firstGate ? "deferred" : "ready_now", row.TimelineStatus);
        SmallModelPlanEnvelope Plan(bool review) => new DailyPlanCompiler().CompileJointRequest(new DailyPlanCompileRequest
        {
            StateHash = frame.StateHash, UseJointCalendar = true, PlanDayClose = review, RankedEventCandidates = [row]
        }, frame, 900, 800, 270);
        var expected = firstGate ? "wait_ticks" : "traverse_connector";
        Assert.Equal(expected, Assert.Single(Plan(false).Steps).Kind);
        var plan = Plan(true);
        if (!conflict)
        {
            var step = Assert.Single(plan.Steps);
            Assert.Equal(expected, step.Kind);
            Assert.DoesNotContain(step.Parameters, p => p.Name == PlannedDayClose.EarliestDispatchParameter);
            Assert.DoesNotContain(step.ExpectedEffects, e => e.Contains("friendship"));
            return;
        }
        Assert.Empty(plan.Steps);
        Assert.Contains("projected_social_schedule_conflict", Assert.Single(plan.CandidateAudit).Reasons);
    }
}
