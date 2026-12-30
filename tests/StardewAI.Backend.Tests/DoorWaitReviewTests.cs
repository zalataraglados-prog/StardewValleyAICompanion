using System.Reflection;
using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;
using Xunit;

namespace StardewAI.Backend.Tests;

public sealed class DoorWaitReviewTests
{
    [Theory]
    [InlineData("daily_delivery", "Clint")]
    [InlineData("daily_fishing", "Clint")]
    [InlineData("daily_slay", "Clint")]
    [InlineData("daily_gather", "Clint")]
    [InlineData("daily_incomplete", null)]
    [InlineData("daily_unknown", null)]
    [InlineData("daily_no_date", null)]
    [InlineData("daily_not_accepted", null)]
    [InlineData("daily_destroyed", null)]
    [InlineData("daily_ended", null)]
    [InlineData("daily_mismatch", null)]
    [InlineData("daily_duplicate", null)]
    [InlineData("daily_with_introductions", null)]
    [InlineData("open", "Clint")]
    [InlineData("active_introductions", null)]
    [InlineData("unreadable_quest", null)]
    [InlineData("wrong_contact", null)]
    [InlineData("unbound", null)]
    [InlineData("other_landing", null)]
    [InlineData("blocked", null)]
    [InlineData("same_destination", null)]
    [InlineData("no_time_saved", null)]
    [InlineData("already_open", null)]
    [InlineData("no_later_opening", null)]
    [InlineData("stale_proposal", null)]
    [InlineData("ambiguous", null)]
    public void OrdinaryVisitCanYieldOnlyToAnEarlierBoundOpenDoor(string scenario, string? expected)
    {
        var snapshot = JsonNode.Parse("""
            {"state_hash":"s","in_game_time":{"value":1130},
             "state":{"quests":{"active_quests":{"status":"available","value":[{"runtime_type":"Quest","id":"25","quest_type":1}]}}}}
            """)!.AsObject();
        var log = snapshot["state"]!["quests"]!["active_quests"]!["value"]!.AsArray();
        if (scenario.StartsWith("daily_", StringComparison.Ordinal))
        {
            var (runtime, type) = scenario switch
            {
                "daily_delivery" => ("ItemDeliveryQuest", 3),
                "daily_slay" => ("SlayMonsterQuest", 4),
                "daily_gather" => ("ResourceCollectionQuest", 10),
                "daily_unknown" => ("Unknown", 7),
                "daily_mismatch" => ("FishingQuest", 3),
                _ => ("FishingQuest", 7)
            };
            var daily = new JsonObject
            {
                ["id"] = null, ["quest_type"] = type, ["runtime_type"] = runtime,
                ["daily_quest"] = true, ["accepted"] = scenario != "daily_not_accepted",
                ["completed"] = scenario == "daily_ended", ["destroy"] = scenario == "daily_destroyed",
                ["day_quest_accepted"] = 10,
                ["per_type_fields"] = new JsonObject
                {
                    ["available"] = true, ["target_count"] = 2, ["target_npc"] = "Willy",
                    ["item_id"] = scenario == "daily_incomplete" ? "" : "(O)137", ["monster_name"] = "Bat"
                }
            };
            if (scenario == "daily_no_date") daily.Remove("day_quest_accepted");
            log.Add(daily);
            if (scenario == "daily_duplicate") log.Add(daily.DeepClone());
            if (scenario == "daily_with_introductions")
                log.Add(new JsonObject { ["id"] = "9", ["quest_type"] = 5, ["runtime_type"] = "SocializeQuest" });
        }
        if (scenario == "active_introductions") log.Add(new JsonObject { ["id"] = "9", ["quest_type"] = 5, ["runtime_type"] = "SocializeQuest" });
        if (scenario == "unreadable_quest") log.Add(new JsonObject());

        var wait = Command("executor.wait_ticks", "s", Args(("continuation.option_id", "social.talk_npc"),
            ("continuation.npc_name", "Gus"), ("continuation.target_location", "Saloon"), ("route_wait_until_time", "1200")));
        var destination = scenario == "same_destination" ? "Saloon" : "Blacksmith";
        var trip = Command("executor.traverse_connector", "s", Args(("precondition", "candidate_id:visit"),
            ("continuation.option_id", "social.talk_npc"), ("continuation.npc_name", "Clint"),
            ("continuation.target_location", destination), ("target_location", "Town"),
            ("target_tile_x", "5"), ("target_tile_y", "6"), ("connector_kind", "locked_door_warp"),
            ("expected_target_location", destination), ("expected_arrival_tile_x", "8"), ("expected_arrival_tile_y", "9"),
            ("budget.planned_close_latest_start", "710"), ("budget.candidate_minutes", scenario == "no_time_saved" ? "30" : "21")));
        var queue = new JsonObject
        {
            ["state_hash"] = scenario == "stale_proposal" ? "old" : "s", ["goal_id"] = "goal.social.raise_friendships",
            ["status"] = "pending", ["items"] = new JsonArray(trip)
        };
        var ranking = JsonNode.Parse("""
            {"goal_resolution":{"source_state_hash":"s","direction_id":"raise_friendships","bound_candidate_ids":["visit"]},
             "ranked_event_candidates":[
              {"option_id":"social.talk_npc","kind":"route_connector_tile","location_id":"Town","allowed_today":true,
               "timeline_status":"deferred","next_open_time":1200,"closes_at":2400,"block_reasons":["connector_gate_closed"]},
              {"option_id":"social.talk_npc","kind":"route_connector_tile","candidate_id":"visit","location_id":"Town",
               "allowed_today":true,"available":true,"allowed_now":true,"timeline_status":"ready_now",
               "block_reasons":[],"gate_reasons":[],"tile_x":5,"tile_y":6}]}
            """)!.AsObject();
        var rows = ranking["ranked_event_candidates"]!.AsArray();
        rows[0]!["parameters"] = Args(("npc_name", "Gus"), ("expected_target_location", "Saloon"));
        rows[1]!["parameters"] = Args(("npc_name", scenario == "wrong_contact" ? "Evelyn" : "Clint"),
            ("connector_kind", "locked_door_warp"), ("expected_target_location", destination),
            ("expected_arrival_tile_x", scenario == "other_landing" ? "7" : "8"), ("expected_arrival_tile_y", "9"));
        if (scenario == "no_later_opening") rows[0]!["closes_at"] = 1200;
        if (scenario == "already_open") rows[0]!["timeline_status"] = "ready_now";
        if (scenario == "blocked") rows[1]!["gate_reasons"]!.AsArray().Add("closed");
        if (scenario == "unbound") ranking["goal_resolution"]!["bound_candidate_ids"] = new JsonArray();
        if (scenario == "ambiguous") rows.Add(rows[1]!.DeepClone());
        var check = typeof(LiveTrainingOptions).Assembly.GetType("Program")!.GetMethod(
            "DoorWaitAlternative", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(expected, (string?)check.Invoke(null, [snapshot, wait, ranking, queue]));
    }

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

    [Theory]
    [InlineData("executor.craft_machine", "machine_craft", false)]
    [InlineData("executor.place_machine", "machine_placement", false)]
    [InlineData("executor.craft_rain_totem", "rain_totem_craft", false)]
    [InlineData("social.talk_npc", "social_talk_current", false)]
    [InlineData("social.talk_npc", "route_connector_tile", true)]
    public async Task DoorReviewCompilesOnlyTheFirstBoundGreetingTrip(string option, string kind, bool eligible)
    {
        var snapshot = JsonNode.Parse("""{"state_hash":"now","in_game_time":{"value":630}}""")!.AsObject();
        var wait = Command("executor.wait_ticks", "now", Args(("continuation.option_id", "social.talk_npc"),
            ("continuation.npc_name", "Clint"), ("continuation.target_location", "Blacksmith"),
            ("route_wait_until_time", "900"), ("budget.planned_close_latest_start", "500")));
        var objective = QueueReplanFilter.ReadSocialContinuation(wait)!;
        var options = new LiveTrainingOptions
        {
            Goal = "goal.grandpa_max_score_year3", RunId = "door", BackendUrl = "http://localhost",
            SkipTraining = true, UseDailyPlan = true, UseJointDailyCalendar = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseProductExecutor = true
        };
        var handler = new DoorProposalHandler(option, kind);
        using var http = new HttpClient(handler);
        var review = typeof(LiveTrainingOptions).Assembly.GetType("Program")!.GetMethod(
            "ReviewDoorWaitAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = await (Task<string?>)review.Invoke(null,
            [http, options, snapshot, objective, wait, Array.Empty<JsonObject>()])!;
        Assert.Null(result); // Even an empty queue must not trigger a second, unrestricted plan.
        Assert.Equal(1, handler.Ranks);
        if (!eligible) { Assert.Empty(handler.Requests); return; }
        var request = Assert.Single(handler.Requests);
        Assert.Equal(1, (int?)request["max_candidates"]);
        Assert.Equal("first", (string?)Assert.Single(request["primary_candidate_ids"]!.AsArray()));
        Assert.Equal("first", (string?)Assert.Single(request["ranked_event_candidates"]!.AsArray())!["candidate_id"]);
    }

    private sealed class DoorProposalHandler(string option, string kind) : HttpMessageHandler
    {
        public int Ranks { get; private set; }
        public List<JsonObject> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/planner/baseline/rank-options")
            {
                Ranks++;
                var ranking = JsonNode.Parse("""
                    {"goal_resolution":{"status":"resolved","direction_id":"raise_friendships",
                     "effective_goal_id":"goal.social.raise_friendships","source_state_hash":"now",
                     "bound_candidate_ids":["first","later"]},"ranked_event_candidates":[
                     {"candidate_id":"first","timeline_status":"ready_now","available":true,"allowed_today":true,
                      "allowed_now":true,"block_reasons":[],"gate_reasons":[]}]}
                    """)!;
                var rows = ranking["ranked_event_candidates"]!.AsArray();
                rows[0]!["option_id"] = option;
                rows[0]!["kind"] = kind;
                var later = rows[0]!.DeepClone();
                later["candidate_id"] = "later";
                later["option_id"] = "social.talk_npc";
                later["kind"] = "route_connector_tile";
                rows.Add(later);
                return new HttpResponseMessage { Content = new StringContent(ranking.ToJsonString()) };
            }
            Assert.Equal("/api/v1/planner/daily-plan/compile", request.RequestUri.AbsolutePath);
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject());
            var response = new JsonObject
            {
                ["plan"] = new JsonObject { ["primary_candidate_ids"] = Requests[^1]["primary_candidate_ids"]?.DeepClone() },
                ["action_queue"] = new JsonObject()
            };
            return new HttpResponseMessage { Content = new StringContent(response.ToJsonString()) };
        }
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
