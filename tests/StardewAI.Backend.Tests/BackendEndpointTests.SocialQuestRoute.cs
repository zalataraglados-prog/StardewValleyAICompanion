using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope IntroductionRoute(int clock)
    {
        var frame = ApproachFrame("report", 4, 12);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var time = frame.State["time"].Deserialize<JsonObject>()!;
        time["time"] = Field(clock);
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["social_interaction"]!["value"]![0]!["location_id"] = "SeedShop";
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.State["current_location"] = JsonSerializer.SerializeToElement(new { home_context = Field(new
        {
            home_available = true, home_location_id = "FarmHouse", current_location_id = "Farm", current_location_is_home = false,
            entry_tile_x = 3, entry_tile_y = 9, bed_tile_x = 4, bed_tile_y = 8, bed_tile_has_bed = true, sleep_executor_enabled = true
        }) });
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        locations["collision_grid"] = Field(new { location_id = "Farm", width = 64, height = 64, notable_tiles = Array.Empty<object>() });
        locations["route_connectors"] = Field(new { location_id = "Farm", connectors = new[]
        {
            new { kind = "warp", tile_x = 38, tile_y = 6, target_location = "Town", target_x = 1, target_y = 6, resolved = true }
        } });
        locations["route_graph"] = Field(new { edges = new object[]
        {
            new { kind = "warp", from_location = "Farm", from_x = 38, from_y = 6, target_location = "Town", target_x = 1, target_y = 6, resolved = true },
            new { kind = "locked_door_warp", from_location = "Town", from_x = 46, from_y = 6, target_location = "SeedShop", target_x = 3, target_y = 9, resolved = true,
                gate = new { effective_open_time = 900, close_time = 1700, allowed_on_capture_date = true, allowed_now = false, time_unrestricted_on_capture_date = false } },
            new { kind = "warp", from_location = "SeedShop", from_x = 3, from_y = 10, target_location = "Town", target_x = 46, target_y = 7, resolved = true },
            new { kind = "warp", from_location = "Town", from_x = 1, from_y = 6, target_location = "Farm", target_x = 37, target_y = 6, resolved = true },
            new { kind = "building_door", from_location = "Farm", from_x = 6, from_y = 5, target_location = "FarmHouse", target_x = 3, target_y = 9, resolved = true }
        } });
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    private static JsonObject IntroductionObjective() => new()
    {
        ["kind"] = "quest", ["option_id"] = "quest.advance", ["quest_candidate_id"] = "quest:9:SocializeQuest",
        ["npc_name"] = "Abigail", ["target_location"] = "SeedShop", ["slot_index"] = "", ["qualified_item_id"] = "",
        ["partnership_action_kind"] = ""
    };

    [Fact]
    public async Task SocialQuestRouteRebindsAfterLeaseReleaseOnlyAtTheLegalGateWindow()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var target = IntroductionObjective();
        var options = new LiveTrainingOptions
        {
            BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseJointDailyCalendar = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, RequireExecutorFeedback = true,
            Goal = "grandpa_max_score_year3", UseDailyPlan = true, UseProductExecutor = true, UseManagedCropTeacher = true, SkipTraining = true
        };
        var selected = new SelectedQueueCandidateLock(0, "prior-route", "quest.advance", new(), target);
        var refresh = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var clock in new[] { 620, 630 })
        {
            var frame = IntroductionRoute(clock);
            store.Snapshots[frame.StateHash] = frame;
            var (_, plan, locked, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
                [http, options, frame.StateHash, "grandpa.maximum_21", selected, target, null])!;
            var (_, _, queue, ranking) = await ContactPlan(http, frame, target);
            Assert.Equal("raise_friendships", ranking["goal_resolution"]!["direction_id"]!.ToString());
            var contact = Assert.Single(ranking["goal_resolution"]!["bound_candidate_ids"]!.AsArray());
            Assert.StartsWith("social:talk:Abigail:route:", contact!.ToString());
            Assert.Equal("quest:9:SocializeQuest:bound:" + contact,
                ranking["objective_continuation_filter"]!["bound_introduction_route_id"]!.ToString());
            if (clock == 620)
            {
                Assert.Empty(locked["items"]!.AsArray());
                Assert.Contains("aggregate_route_gate_window_missed", plan.ToJsonString());
                Assert.Empty(queue["items"]!.AsArray());
                Assert.True(QueueReplanFilter.ShouldReleaseTimeBlockedRouteContinuation(target, ranking, queue));
                continue;
            }
            foreach (var valid in new[] { locked, queue })
            {
                Assert.Equal("pending", valid["status"]!.ToString());
                var step = Assert.Single(valid["items"]!.AsArray())!.AsObject();
                Assert.Equal("executor.traverse_connector", step["option_id"]!.ToString());
                Assert.True(JsonNode.DeepEquals(target, QueueReplanFilter.ReadObjectiveContinuation(step)));
            }
            Assert.False(QueueReplanFilter.ShouldReleaseUnavailableContinuation(target, ranking));
        }
    }

    [Theory]
    [InlineData("npc_name", "SomeoneElse")]
    [InlineData("quest_candidate_id", "quest:10:SocializeQuest")]
    [InlineData("target_location", "Elsewhere")]
    [InlineData("suppress", "contact")]
    [InlineData("suppress", "quest")]
    [InlineData("slot_index", "1")]
    public async Task SocialQuestRouteDoesNotReplaceOrReviveAnObjective(string change, string value)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var frame = IntroductionRoute(630);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var target = IntroductionObjective();
        var talk = SocialObjective(false);
        talk["target_location"] = target["target_location"]!.DeepClone();
        if (change != "suppress") target[change] = value;
        var (_, _, queue, ranking) = await ContactPlan(http, frame, target,
            change == "suppress" ? [value == "contact" ? talk : target] : []);
        Assert.Empty(queue["items"]!.AsArray());
        Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(target, ranking));
    }

    [Theory]
    [InlineData(630, "projected_social_schedule_conflict")]
    [InlineData(1500, "aggregate_route_gate_window_missed")]
    public async Task SocialQuestRouteReleasesWhenScheduleOrDoorRejectsTheTrip(int clock, string reason)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var frame = IntroductionRoute(clock);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["schedules"]!["value"] = JsonSerializer.SerializeToNode(new[] { new
        {
            name = "Abigail", schedule_key = "spring", follow_schedule = true, ignore_schedule_today = false,
            schedule_loaded = true, entries = new[] { new { time = 830, target_location_name = "Town" } }
        } });
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var target = IntroductionObjective();
        var (_, plan, queue, ranking) = await ContactPlan(http, frame, target);
        Assert.Empty(queue["items"]!.AsArray());
        Assert.Contains(reason, plan.ToJsonString());
        Assert.True(QueueReplanFilter.ShouldReleaseTimeBlockedRouteContinuation(target, ranking, queue));
    }
}
