using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ContactFrame(string scenario)
    {
        var gift = scenario is "gift" or "held" or "reserved";
        var frame = ArrivalWithGift(scenario == "held" ? 1 : 2);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        frame.State["quests"] = JsonSerializer.SerializeToElement(new { mail_received = Field(Array.Empty<string>()) });
        var progress = frame.State["world_progress"].Deserialize<JsonObject>()!;
        progress["achievements"] = Field(Array.Empty<int>());
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["level"] = Field(1);
        player["has_skull_key"] = Field(false);
        player["has_rusty_key"] = Field(false);
        player["married_or_roommate"] = Field(false);
        player["farmhouse_upgrade_level"] = Field(0);
        player["active_object_qualified_id"] = Field("");
        player["inventory"]!["value"]![0]!["can_be_shipped"] = false;
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        var npc = npcs["social_interaction"]!["value"]![0]!;
        npc["tile_x"] = scenario is "walk" or "wall" or "late" ? 12 : 5;
        npc["friendship_row_exists"] = true;
        npc["friendship_points"] = 250;
        npc["expected_talk_friendship_delta_complete"] = true;
        npc["expected_talk_friendship_delta"] = 20;
        npc["expected_talk_friendship_points_after"] = 270;
        npc["talked_to_today"] = gift;
        npc["can_receive_gifts"] = gift;
        if (scenario == "missingPosition") npc.AsObject().Remove("tile_x");
        if (scenario == "unknown") npc["current_route_window_complete"] = false;
        if (scenario == "denied") npc["can_socialize"] = false;
        npcs["grandpa_friendship_progress"] = JsonSerializer.SerializeToNode(new { status = "available", value = new
        {
            threshold_points = 1975, maximum_points = 999999, romance_only = false, eligible_villager_count = 1,
            qualifying_count = 0, projection_status = "complete_live_native_iteration", eligible_villager_rows = new[]
            {
                new { native_iteration_index = 0, npc_name = "Abigail", runtime_type = "StardewValley.NPC",
                    is_villager = true, event_actor = false, friendship_points = 250, qualifies = false }
            }
        } });
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        if (scenario == "clockConflict")
        {
            var clock = frame.State["time"].Deserialize<JsonObject>()!;
            clock["time_of_day"] = Field(1210);
            frame.State["time"] = JsonSerializer.SerializeToElement(clock);
        }
        if (scenario == "wall")
        {
            var locations = frame.State["locations"].Deserialize<JsonObject>()!;
            locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
                Enumerable.Range(0, 65).Select(y => new { tile_x = 7, tile_y = y, collision_blocked = true }));
            frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        }
        if (scenario is "late" or "recovery")
        {
            var time = frame.State["time"].Deserialize<JsonObject>()!;
            time["time"]!["value"] = scenario == "late" ? 1850 : 2400;
            frame.State["time"] = JsonSerializer.SerializeToElement(time);
        }
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("talk")]
    [InlineData("walk")]
    [InlineData("gift")]
    [InlineData("held")]
    [InlineData("reserved")]
    [InlineData("recovery")]
    [InlineData("unknown")]
    [InlineData("denied")]
    [InlineData("wall")]
    [InlineData("late")]
    [InlineData("locked")]
    public async Task GlobalBaselineBindsOnlyCurrentLegalContacts(string scenario)
    {
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new InMemoryStrategyCommitmentRepository());
        }));
        using var http = app.CreateClient();
        var frame = ContactFrame(scenario);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        if (scenario == "reserved")
        {
            var repo = app.Services.GetRequiredService<IStrategyCommitmentRepository>();
            var ledger = repo.Get(frame);
            var held = repo.UpsertMaterial(frame, new()
            {
                StateHash = frame.StateHash, ExpectedLedgerRevision = ledger.Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "craft",
                NodeId = "player:" + ledger.PlayerId, SlotIndex = 2, QualifiedItemId = "(O)24", Quantity = 2
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
        }
        var locked = scenario != "locked" ? null : new JsonObject
        {
            ["kind"] = "social", ["option_id"] = "social.talk_npc", ["npc_name"] = "Alex", ["target_location"] = "Town"
        };
        var (_, plan, queue, ranking) = await ContactPlan(http, frame, locked);
        var items = queue["items"]!.AsArray().OfType<JsonObject>().ToArray();
        if (scenario is not ("talk" or "walk" or "gift"))
        {
            Assert.DoesNotContain(items, i => (string?)i["option_id"] == "executor.social_interact");
            if (scenario == "recovery")
                Assert.DoesNotContain(ranking["ranked_event_candidates"]!.AsArray().OfType<JsonObject>(),
                    row => (string?)row["kind"] == "social_talk_current");
            return;
        }
        var kind = scenario == "gift" ? "social_gift_current" : "social_talk_current";
        var local = Assert.Single(ranking["ranked_event_candidates"]!.AsArray().OfType<JsonObject>()
            .Where(row => (string?)row["kind"] == kind));
        Assert.Equal("ready_now", (string?)local["timeline_status"]);
        Assert.True((bool?)local["allowed_today"]);
        Assert.True((bool?)local["allowed_now"]);
        var resolution = ranking["goal_resolution"]!;
        Assert.Contains(resolution["considered_direction_ids"]!.AsArray(), id => (string?)id == "raise_friendships");
        Assert.True((string?)resolution["direction_id"] == "raise_friendships", resolution.ToJsonString());
        Assert.Contains(resolution["bound_candidate_ids"]!.AsArray(), id => (string?)id == (string?)local["candidate_id"]);
        Assert.DoesNotContain("friendship_current_admission_", local.ToJsonString());
        Assert.True((string?)queue["status"] == "pending", plan.ToJsonString() + queue.ToJsonString());
        Assert.Equal("executor.social_interact", (string?)items.Last()["option_id"]);
        Assert.Equal(scenario == "walk", items.Any(i => (string?)i["option_id"] == "executor.move_to_tile"));
    }

    private static Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)> ContactPlan(
        HttpClient http, SnapshotEnvelope frame, JsonObject? locked, params JsonObject[] suppressed)
    {
        var options = new LiveTrainingOptions
        {
            Root = Path.Combine(Path.GetTempPath(), "contact"), RunId = "test", Goal = "grandpa_max_score_year3",
            BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseDailyPlan = true,
            UseJointDailyCalendar = true, ContinueGlobalDailyPlanAfterCropTeacherRun = true,
            UseProductExecutor = true, UseManagedCropTeacher = true, SkipTraining = true
        };
        var daily = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)daily.Invoke(null,
            [http, options, frame.StateHash, suppressed, null, null, null, null, null, null, false, locked, null])!;
    }

    [Theory]
    [InlineData("missingPosition")]
    [InlineData("clockConflict")]
    public void IncompleteContactFactsDoNotProvideTeacherPermission(string scenario)
    {
        var frame = ContactFrame(scenario);
        var availability = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            frame, [], planDayClose: true, prepareCurrentContacts: true);
        var talk = Assert.Single(availability.Options, row => row.OptionId == "social.talk_npc");
        Assert.DoesNotContain(talk.SocialCandidates, row => row.AllowedNow == true || row.AllowedToday == true);
    }

    [Theory]
    [InlineData("talk", "social.talk_npc")]
    [InlineData("gift", "social.gift_npc")]
    public void TeacherContactEligibilityDoesNotChangeScoresOrRelaxUncertifiedBindings(string scenario, string optionId)
    {
        var frame = ContactFrame(scenario);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        PolicyEventCandidatePrediction Rank(bool teacher, params string[] ids)
        {
            var availability = evaluator.EvaluateForAutonomousRuntimePlanning(frame, ids,
                planDayClose: true, prepareCurrentContacts: teacher);
            return Assert.Single(new EventCandidateRanker().Rank(new(), availability)
                .Where(row => row.OptionId == optionId));
        }
        var raw = Rank(false);
        var admitted = Rank(true);
        var scoped = Rank(true, optionId);
        Assert.Null(scoped.AllowedNow);
        Assert.Null(raw.AllowedNow);
        Assert.Null(raw.AllowedToday);
        Assert.Equal(raw.CandidateId, admitted.CandidateId);
        Assert.Equal(raw.Score, admitted.Score);
        Assert.Equal(raw.EstimatedTicks, admitted.EstimatedTicks);
        GrandpaDirectionBindingResult Bind(PolicyEventCandidatePrediction contact) =>
            new GrandpaDirectionDailyCandidateBinding().Bind(new()
            {
                StateHash = frame.StateHash, DirectionId = "raise_friendships", RankedCandidates = [contact]
            }, frame);
        Assert.Contains("candidate_not_allowed_now:" + raw.CandidateId, Bind(raw).BlockReasons);
        Assert.Equal("ready", Bind(admitted).BindingStatus);
        admitted.AllowedNow = false;
        Assert.Empty(Bind(admitted).BoundCandidates);
        admitted.AllowedNow = true;
        admitted.AllowedToday = false;
        Assert.Empty(Bind(admitted).BoundCandidates);
    }
}
