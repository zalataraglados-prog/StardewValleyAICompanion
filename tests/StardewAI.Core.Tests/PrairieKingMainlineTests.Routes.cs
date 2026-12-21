using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class PrairieKingMainlineTests
{
    private static SnapshotEnvelope RemoteBoardAndSaloon(bool mountain, bool knownArrival = true, int time = 900)
    {
        var snapshot = Snapshot("route", gateStatus: "route_to_saloon_required");
        var board = JsonNode.Parse(DailyQuestAcceptanceMainlineTests.StateJson(42, true))!;
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var location = mountain ? "Mountain" : "FarmHouse";
        int x = mountain ? 14 : 3, y = mountain ? 41 : 12;
        player["location_id"]!["value"] = location;
        player["tile_x"]!["value"] = mountain ? 37 : 2;
        player["tile_y"]!["value"] = y;
        player["energy"] = Field(100);
        snapshot.State["time"] = JsonSerializer.SerializeToElement(new { time = Field(time) });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["quests"] = JsonSerializer.SerializeToElement(board["quests"]);
        snapshot.State["current_location"] = JsonSerializer.SerializeToElement(board["current_location"]);
        static object Edge(string from, int x, int y, string target, int? tx, int? ty, string kind = "warp") =>
            new { kind, from_location = from, from_x = x, from_y = y, target_location = target,
                target_x = tx, target_y = ty, resolved = true };
        var edges = new List<object>();
        if (mountain)
            edges.Add(Edge(location, x, y, "Town", knownArrival ? 81 : null, knownArrival ? 0 : null));
        else
        {
            edges.Add(Edge(location, x, y, "Farm", 64, 15));
            edges.Add(Edge("Farm", 80, 15, "BusStop", 11, 23));
            edges.Add(Edge("BusStop", 44, 22, "Town", 0, 54));
        }
        edges.Add(Edge("Town", 45, 70, "Saloon", 14, 24, "locked_door_warp"));
        JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value,
            source = new { kind = "game_object", path = "test" }, adapter = "test", read_at_tick = 1, confidence = 1 })!;
        var locations = board["locations"]!;
        locations["collision_grid"]!["value"]!["location_id"] = location;
        locations["route_graph"] = Field(new { edges });
        locations["route_gate_context"] = Field(new { location_id = location, action_gates = Array.Empty<object>() });
        locations["route_connectors"] = Field(new { location_id = location, connectors = new[]
        {
            new { kind = "warp", tile_x = x, tile_y = y, target_location = mountain ? "Town" : "Farm",
                target_x = knownArrival ? (int?)(mountain ? 81 : 64) : null,
                target_y = knownArrival ? (int?)(mountain ? 0 : 15) : null, resolved = true }
        }});
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    private static PolicyEventCandidatePrediction[] RankRoutes(SnapshotEnvelope snapshot)
    {
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            new[] { "quest.accept_daily", "minigame.play_prairie_king" }, includeExecutorCalibrationOptions: true);
        return new EventCandidateRanker().Rank(new BaselineTrainingReport(), options);
    }

    private static SmallModelPlanEnvelope Schedule(SnapshotEnvelope snapshot, int time, int minutes,
        params PolicyEventCandidatePrediction[] choices) =>
        new DailyPlanCompiler().CompileJointRequest(new DailyPlanCompileRequest
        {
            UseJointCalendar = true, StateHash = snapshot.StateHash, RankedEventCandidates = choices
        }, snapshot, time, minutes, 100);

    [Theory]
    [InlineData(true, "minigame.play_prairie_king", 173)]
    [InlineData(false, "minigame.play_prairie_king", 224)]
    [InlineData(false, "quest.accept_daily", 115)]
    public void KnownRouteBudgetCountsOnlyUnpaidConnectors(bool mountain, string option, int remaining)
    {
        var snapshot = RemoteBoardAndSaloon(mountain);
        var candidate = Assert.Single(RankRoutes(snapshot), c => c.OptionId == option);
        var evening = RemoteBoardAndSaloon(mountain, time: 1730);
        var late = Schedule(evening, 1730, 90, RankRoutes(evening).Single(c => c.OptionId == option));
        Assert.Empty(late.Steps);
        Assert.Contains("aggregate_time_budget_exceeded", Assert.Single(late.CandidateAudit).Reasons);
        var first = Assert.Single(Schedule(snapshot, 900, 600, candidate).CandidateAudit).CandidateMinutes;
        Assert.Equal(mountain ? 55 : 23, first);
        var exact = Schedule(snapshot, 900, first + remaining, candidate);
        Assert.Equal("traverse_connector", Assert.Single(exact.Steps).Kind);
        Assert.Equal(remaining, Assert.Single(exact.CandidateAudit).RemainingMinutesAfter);
        var shortPlan = Schedule(snapshot, 900, first + remaining - 1, candidate);
        Assert.Empty(shortPlan.Steps);
        Assert.Equal(first + remaining, Assert.Single(shortPlan.CandidateAudit).CandidateMinutes);
    }

    [Fact]
    public void ProjectedDoorRejectsLateDestinationButKeepsOtherJobOnSameExit()
    {
        var source = RemoteBoardAndSaloon(true);
        var locations = JsonNode.Parse(source.State["locations"].GetRawText())!;
        locations["route_graph"]!["value"]!["edges"]![1]!["gate"] = new JsonObject
        {
            ["effective_open_time"] = 900, ["effective_close_time"] = 1248,
            ["allowed_on_capture_date"] = true, ["allowed_now"] = true
        };
        source.State["locations"] = JsonSerializer.SerializeToElement(locations);
        source.StateHash = SnapshotHash.ComputeStateHash(source.State);
        var rows = RankRoutes(source);
        var arcade = rows.Single(c => c.OptionId == "minigame.play_prairie_king");
        var board = rows.Single(c => c.OptionId == "quest.accept_daily");
        arcade.Rank = 1;
        board.Rank = 2;
        // 55 + 173 minutes to the door. Exactly 12:48 is already closed.
        Assert.Single(Schedule(source, 859, 500, arcade).Steps);
        var plan = Schedule(source, 900, 500, arcade, board);
        Assert.Equal(board.CandidateId, Assert.Single(plan.CandidateAudit, a => a.Decision == "accepted").CandidateId);
        Assert.Contains("aggregate_route_gate_window_missed",
            Assert.Single(plan.CandidateAudit, a => a.CandidateId == arcade.CandidateId).Reasons);
    }

    [Fact]
    public void SameExitDoesNotGiveTwoDestinationsTheSameBudget()
    {
        var snapshot = RemoteBoardAndSaloon(false);
        var rows = RankRoutes(snapshot);
        var arcade = rows.Single(c => c.OptionId == "minigame.play_prairie_king");
        var board = rows.Single(c => c.OptionId == "quest.accept_daily");
        arcade.Rank = 1;
        board.Rank = 2;
        var evening = RemoteBoardAndSaloon(false, time: 1800);
        Assert.Empty(Schedule(evening, 1800, 60, RankRoutes(evening)).Steps);
        var plan = Schedule(snapshot, 900, 160, arcade, board);
        Assert.Single(plan.Steps);
        Assert.Contains(plan.CandidateAudit, a => a.CandidateId == arcade.CandidateId && a.Decision == "skipped");
        Assert.Contains(plan.CandidateAudit, a => a.CandidateId == board.CandidateId && a.Decision == "accepted");
        var ample = Schedule(snapshot, 900, 500, arcade, board);
        Assert.Single(ample.Steps);
        Assert.Equal(arcade.CandidateId, Assert.Single(ample.CandidateAudit, a => a.Decision == "accepted").CandidateId);
        Assert.Contains(ample.CandidateAudit, a => a.CandidateId == board.CandidateId &&
            a.Reasons.Contains("shared_departure_recheck_after_arrival"));
    }

    [Fact]
    public void KnownRouteBudgetSeparatesDoorFromDestinationDeadline()
    {
        var row = DailyPlanPrimaryGoalTests.Connector("shop", "economy.buy_supplies", 1);
        row.ClosesAt = 935;
        row.Parameters = [..row.Parameters, new() { Name = "route.first_connector_closes_at", Value = "935" },
            new() { Name = "route.projected_followup_minutes", Value = "65" }];
        SmallModelPlanEnvelope Compile() => new DailyPlanCompiler().CompileWithJointCalendar(
            [row], "source", 900, availableMinutes: 100);
        Assert.Single(Compile().Steps);
        row.Parameters = [..row.Parameters, new() { Name = "shop_route.service_closes_at", Value = "1040" }];
        Assert.Single(Compile().Steps);
        row.Parameters[^1].Value = "1039";
        var late = Compile();
        Assert.Empty(late.Steps);
        Assert.Contains("aggregate_calendar_window_missed", Assert.Single(late.CandidateAudit).Reasons);
    }

    [Theory]
    [InlineData("social.talk_npc", "social_route.projected_followup_minutes", 65, 100)]
    [InlineData("fishing.catch_fish", "master_angler_time_budget_required_minutes", 110, 110)]
    [InlineData("fishing.catch_fish", "master_angler_time_budget_required_minutes", 90, 100)]
    public void KnownRouteBudgetDoesNotAddAnOverlappingEstimate(string option, string field, int extra, int total)
    {
        var row = DailyPlanPrimaryGoalTests.Connector("hop", option, 1);
        row.Parameters = [..row.Parameters, new() { Name = "route.projected_followup_minutes", Value = "65" },
            new() { Name = field, Value = extra.ToString() }];
        SmallModelPlanEnvelope Compile(int minutes) => new DailyPlanCompiler().CompileWithJointCalendar(
            [row], "source", 900, availableMinutes: minutes);
        Assert.Empty(Compile(total - 1).Steps);
        Assert.Equal(35, Assert.Single(Compile(total).CandidateAudit).CandidateMinutes);
        Assert.Single(Compile(total).Steps);
    }

    [Fact]
    public void KnownRouteBudgetDoesNotInferMissingArrivalOrBillOneHopTwice()
    {
        var direct = RankRoutes(RemoteBoardAndSaloon(true)).Single(c => c.OptionId == "quest.accept_daily");
        Assert.DoesNotContain(direct.Parameters, p => p.Name == "route.projected_followup_minutes");
        var unknown = RankRoutes(RemoteBoardAndSaloon(true, knownArrival: false));
        var arcade = unknown.Single(c => c.OptionId == "minigame.play_prairie_king");
        Assert.DoesNotContain(arcade.Parameters, p => p.Name == "route.projected_followup_minutes");
    }
}
