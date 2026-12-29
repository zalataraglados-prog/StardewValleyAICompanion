using System.Reflection;
using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;
using Xunit;

namespace StardewAI.Backend.Tests;

public sealed class DoorWaitReviewTests
{
    [Theory]
    [InlineData("shared", "Willy")]
    [InlineData("still_needed", null)]
    [InlineData("already_met", null)]
    [InlineData("log_missing", null)]
    [InlineData("late", null)]
    [InlineData("expired_dispatch", null)]
    [InlineData("expired_event", null)]
    [InlineData("other_exit", null)]
    [InlineData("other_landing", null)]
    [InlineData("unrelated_task", null)]
    [InlineData("older_rank", null)]
    [InlineData("older_trip", null)]
    [InlineData("no_second_window", null)]
    [InlineData("blocked", null)]
    [InlineData("no_new_plan", null)]
    [InlineData("multiple", null)]
    public void OnlyReconsidersKnownContactWithEarlierSharedTrip(string scenario, string? expected)
    {
        var snapshot = JsonNode.Parse("""
            {"state_hash":"now","in_game_time":{"value":630},
             "state":{"quests":{"active_quests":{"status":"available","value":[
              {"id":"9","runtime_type":"SocializeQuest","quest_type":5,"completed":false,"accepted":false,
               "destroy":false,"daily_quest":false,"per_type_fields":{"available":true,"who_to_greet":["Willy"],"total_to_greet":28}}
             ]}}}}
            """)!.AsObject();
        var names = snapshot["state"]!["quests"]!["active_quests"]!["value"]![0]!["per_type_fields"]!["who_to_greet"]!.AsArray();
        if (scenario == "still_needed") names.Add("Clint");
        if (scenario == "already_met") names.Clear();
        if (scenario == "log_missing") snapshot["state"]!["quests"] = null;

        var wait = Command("executor.wait_ticks", "now", Args(("continuation.option_id", "social.talk_npc"),
            ("continuation.npc_name", "Clint"), ("continuation.target_location", "Blacksmith"), ("route_wait_until_time", "900")));
        var trip = Command("executor.traverse_connector", scenario == "older_trip" ? "old" : "now",
            Args(("continuation.option_id", "social.talk_npc"), ("continuation.npc_name", "Willy"),
                ("continuation.target_location", "Beach"), ("target_location", "Town"),
                ("target_tile_x", "53"), ("target_tile_y", "110"), ("connector_kind", "warp"),
                ("expected_target_location", "Beach"), ("expected_arrival_tile_x", "38"), ("expected_arrival_tile_y", "0"),
                ("budget.planned_close_latest_start", scenario == "expired_dispatch" ? "389" : "409"),
                ("budget.candidate_minutes", scenario == "late" ? "151" : "120")));
        var queue = new JsonObject
        {
            ["state_hash"] = "now", ["goal_id"] = "goal.social.raise_friendships", ["status"] = "pending",
            ["items"] = scenario == "no_new_plan" ? new JsonArray() : new JsonArray(trip)
        };
        if (scenario == "multiple") queue["items"]!.AsArray().Add(trip.DeepClone());

        var ranking = JsonNode.Parse("""
            {"goal_resolution":{"source_state_hash":"now","direction_id":"raise_friendships"},
             "ranked_event_candidates":[
              {"option_id":"social.talk_npc","kind":"route_connector_tile","location_id":"Town","allowed_today":true,
               "timeline_status":"deferred","next_open_time":900,"closes_at":1600,"block_reasons":["connector_gate_closed"]},
              {"option_id":"quest.advance","kind":"route_connector_tile","location_id":"Town","available":true,
               "allowed_now":true,"timeline_status":"ready_now","block_reasons":[],"gate_reasons":[],"tile_x":53,"tile_y":110}]}
            """)!.AsObject();
        if (scenario == "older_rank") ranking["goal_resolution"]!["source_state_hash"] = "old";
        var rows = ranking["ranked_event_candidates"]!.AsArray();
        rows[0]!["parameters"] = Args(("npc_name", "Clint"), ("expected_target_location", "Blacksmith"));
        if (scenario == "no_second_window") rows[0]!["closes_at"] = 900;
        if (scenario == "blocked") rows[1]!["block_reasons"]!.AsArray().Add("quest_unavailable");
        if (scenario == "other_exit") rows[1]!["tile_x"] = 52;
        rows[1]!["parameters"] = Args(("connector_kind", "warp"), ("expected_target_location", "Beach"),
            ("expected_arrival_tile_x", scenario == "other_landing" ? "39" : "38"), ("expected_arrival_tile_y", "0"),
            ("quest_next_action", scenario == "unrelated_task" ? "talk" : "trigger_location_event"),
            ("quest_target_location", "Beach"), ("quest_event_id", "739330"), ("quest_event_start_time_inclusive", "600"),
            ("quest_event_end_time_inclusive", scenario == "expired_event" ? "829" : "1710"));

        var check = typeof(LiveTrainingOptions).Assembly.GetType("Program")!.GetMethod(
            "DoorWaitAlternative", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(expected, (string?)check.Invoke(null, [snapshot, wait, ranking, queue]));
    }

    private static JsonObject Command(string id, string hash, JsonArray args) => new()
    {
        ["option_id"] = id, ["status"] = "pending",
        ["normalized_command"] = new JsonObject { ["state_hash"] = hash, ["parameters"] = args }
    };

    private static JsonArray Args(params (string Name, string Value)[] pairs)
    {
        var result = new JsonArray();
        foreach (var (name, value) in pairs)
            result.Add(new JsonObject { ["name"] = name, ["value"] = value });
        return result;
    }
}
