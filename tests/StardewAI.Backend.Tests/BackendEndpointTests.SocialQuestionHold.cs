using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ContactDuringQuestion(string scenario, int responses, bool blockedStand)
    {
        var frame = ContactFrame(scenario);
        var time = frame.State["time"].Deserialize<JsonObject>()!;
        time["time"]!["value"] = 950;
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        if (blockedStand)
        {
            var locations = frame.State["locations"].Deserialize<JsonObject>()!;
            locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
                new[] { (11, 6), (13, 6), (12, 5), (12, 7) }.Select(t =>
                    new { tile_x = t.Item1, tile_y = t.Item2, collision_blocked = true }));
            frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
            var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
            npcs["social_interaction"]!["value"]![0]!["tile_x"] = 12;
            frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        }
        if (responses >= 0)
        {
            var menus = frame.State["menus"].Deserialize<JsonObject>()!;
            menus["active_menu"]!["value"] = JsonSerializer.SerializeToNode(new
            {
                is_open = true, type = "DialogueBox", event_up = false, is_sleep_prompt = false,
                is_tent_sleep_prompt = false, dialogue_is_question = responses > 0,
                dialogue_character_is_question = responses > 0, dialogue_response_count = responses,
                dialogue_transitioning = false, dialogue_character_present = true, dialogue_speaker_name = "Marnie"
            });
            menus["sleep_prompt_context"] = JsonSerializer.SerializeToNode(new
                { status = "available", value = new { prompt_open = false } });
            menus["menu_specific_state"] = JsonSerializer.SerializeToNode(new
                { status = "available", value = new { kind = "dialogue" } });
            frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
            var current = frame.State["current_location"].Deserialize<JsonObject>()!;
            current["home_context"] = JsonSerializer.SerializeToNode(new
                { status = "available", value = new { is_farmhouse = false } });
            frame.State["current_location"] = JsonSerializer.SerializeToElement(current);
        }
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(false, 2, true)]
    [InlineData(false, 5, true)]
    [InlineData(false, 5, false)]
    [InlineData(true, 2, true)]
    [InlineData(true, 5, false)]
    public async Task BlockingNpcQuestionKeepsExactContactAndDoesNotSpendARetry(bool gift, int choices, bool blockedStand)
    {
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new InMemoryStrategyCommitmentRepository());
        }));
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var target = SocialObjective(gift);
        target["retry_count"] = "2";
        target["retry_game_time"] = "930";
        var original = target.DeepClone();
        var scenario = gift ? "gift" : "talk";
        var frame = ContactDuringQuestion(scenario, choices, blockedStand);
        store.Snapshots[frame.StateHash] = frame;
        var options = new LiveTrainingOptions
        {
            BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseJointDailyCalendar = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, RequireExecutorFeedback = true
        };
        var selected = new SelectedQueueCandidateLock(0, "prior-route", target["option_id"]!.ToString(), new(), target);
        var refresh = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, _, locked, evidence) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, frame.StateHash, "grandpa.maximum_21", selected, target, null])!;
        Assert.Empty(locked["items"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(original, evidence["objective"]));
        Assert.False(QueueReplanFilter.ReleaseUnavailableSupply(evidence, new(), new List<JsonObject>()));

        // The loop invalidates the empty selection lease, not the underlying objective.
        var backoff = new NoProgressBackoffPolicy(10, 100);
        for (var i = 1; i <= 2; i++)
        {
            var (_, _, queue, ranking) = await ContactPlan(http, frame, target);
            var progress = backoff.Observe(queue);
            Assert.True(progress.NoProgress);
            Assert.Equal(i, progress.Streak);
            Assert.Equal(i == 2, NoProgressBackoffPolicy.ReachedLimit(progress, 2));
            Assert.Empty(queue["items"]!.AsArray());
            Assert.False(QueueReplanFilter.ShouldReleaseTimeBlockedRouteContinuation(target, ranking, queue));
            Assert.False(QueueReplanFilter.ShouldReleaseUnavailableContinuation(target, ranking),
                ranking["objective_continuation_filter"]!.ToJsonString());
            Assert.True(JsonNode.DeepEquals(original, target));
            var other = target.DeepClone().AsObject();
            other["npc_name"] = "Marnie";
            Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(other, ranking));
            ranking["goal_resolution"]!["source_state_hash"] = "other";
            Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(target, ranking));
        }

        var reply = ContactDuringQuestion(scenario, 0, blockedStand);
        store.Snapshots[reply.StateHash] = reply;
        var closing = await ContactPlan(http, reply, target);
        var close = Assert.Single(closing.Queue["items"]!.AsArray())!.AsObject();
        Assert.Equal("executor.close_menu", (string?)close["option_id"]);
        Assert.Equal("pending", (string?)close["status"]);
        var afterClose = QueueReplanFilter.RefreshAppliedObjectiveContinuation(close, target);
        Assert.True(JsonNode.DeepEquals(original, afterClose), afterClose.ToJsonString());
        var free = ContactDuringQuestion(scenario, -1, blockedStand);
        store.Snapshots[free.StateHash] = free;
        var resumed = await ContactPlan(http, free, afterClose);
        Assert.Equal("pending", (string?)resumed.Queue["status"]);
        var item = Assert.Single(resumed.Queue["items"]!.AsArray())!.AsObject();
        if (blockedStand)
        {
            Assert.Equal("executor.wait_ticks", (string?)item["option_id"]);
            var continued = QueueReplanFilter.RefreshAppliedObjectiveContinuation(item, afterClose);
            original["retry_count"] = "3";
            original["retry_game_time"] = "950";
            Assert.True(JsonNode.DeepEquals(original, continued), continued.ToJsonString());
        }
        else
        {
            Assert.Equal("executor.social_interact", (string?)item["option_id"]);
            Assert.True(QueueReplanFilter.CompletesSocialContinuation(item, afterClose, "applied"));
        }
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("unknown")]
    [InlineData("absent")]
    [InlineData("held")]
    [InlineData("reserved")]
    [InlineData("wrongSlot")]
    [InlineData("wrongItem")]
    [InlineData("suppressed")]
    [InlineData("exhausted")]
    [InlineData("stalled")]
    [InlineData("missingSpeaker")]
    [InlineData("missingQuestion")]
    [InlineData("missingCount")]
    [InlineData("otherLocation")]
    public async Task ContactQuestionDoesNotMaskIneligibleOrUnprovenObjective(string scenario)
    {
        var repo = new InMemoryStrategyCommitmentRepository();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(repo);
        }));
        using var http = app.CreateClient();
        var gift = scenario is "held" or "reserved" or "wrongSlot" or "wrongItem";
        var target = SocialObjective(gift);
        target["retry_count"] = scenario == "exhausted" ? "12" : "2";
        target["retry_game_time"] = scenario == "stalled" ? "950" : "930";
        if (scenario == "wrongSlot") target["slot_index"] = "3";
        if (scenario == "wrongItem") target["qualified_item_id"] = "(O)18";
        if (scenario == "absent") target["npc_name"] = "Alex";
        if (scenario == "otherLocation") target["target_location"] = "Town";
        var frame = ContactDuringQuestion(gift && scenario != "held" ? "gift" : scenario,
            5, scenario is "exhausted" or "stalled");
        var menus = frame.State["menus"].Deserialize<JsonObject>()!;
        var menu = menus["active_menu"]!["value"]!.AsObject();
        if (scenario == "missingSpeaker") menu.Remove("dialogue_speaker_name");
        if (scenario == "missingQuestion") menu.Remove("dialogue_character_is_question");
        if (scenario == "missingCount") menu.Remove("dialogue_response_count");
        frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        if (scenario == "reserved")
        {
            var ledger = repo.Get(frame);
            Assert.True(repo.UpsertMaterial(frame, new()
            {
                StateHash = frame.StateHash, ExpectedLedgerRevision = ledger.Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "craft",
                NodeId = "player:" + ledger.PlayerId, SlotIndex = 2, QualifiedItemId = "(O)24", Quantity = 2
            }).Accepted);
        }
        var (_, _, queue, ranking) = await ContactPlan(http, frame, target, scenario == "suppressed" ? [target] : []);
        Assert.Empty(queue["items"]!.AsArray());
        Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(target, ranking),
            ranking["objective_continuation_filter"]!.ToJsonString());
    }
}
