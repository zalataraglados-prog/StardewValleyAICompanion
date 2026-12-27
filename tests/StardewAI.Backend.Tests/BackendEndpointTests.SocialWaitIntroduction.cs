using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope IntroductionFrame(int playerX, int otherX, string scenario, bool arrived)
    {
        var ready = scenario == "ready" || arrived && scenario == "readyAfterMove";
        var frame = ApproachFrame("report", playerX, ready ? playerX - 1 : 12);
        if (!ready) BlockSocialApproach(frame);
        if (scenario == "sharedTile" && arrived)
        {
            var player = frame.State["player"].Deserialize<JsonObject>()!;
            player["tile_y"]!["value"] = 5;
            frame.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        var time = frame.State["time"].Deserialize<JsonObject>()!;
        time["time"]!["value"] = scenario == "late" ? 1840 :
            arrived && scenario is "inLoop" or "driftTime" ? 910 : 900;
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        var quests = frame.State["quests"].Deserialize<JsonObject>()!;
        var intro = quests["active_quests"]!["value"]![0]!.AsObject();
        intro["accepted"] = scenario == "accepted";
        intro["daily_quest"] = scenario == "daily";
        intro["destroy"] = scenario == "destroyed";
        intro["per_type_fields"]!["total_to_greet"] = 28;
        if (scenario == "missingFlag") intro.Remove("accepted");
        if (scenario == "missingTotal") intro["per_type_fields"]!.AsObject().Remove("total_to_greet");
        quests["active_quests"]!["value"]![0]!["per_type_fields"]!["who_to_greet"] =
            new JsonArray("Abigail", "Lewis");
        if (scenario == "missingList") intro["per_type_fields"]!.AsObject().Remove("who_to_greet");
        if (scenario is "introduced" || arrived && scenario == "introducedAfterMove")
            quests["active_quests"]!["value"]![0]!["per_type_fields"]!["who_to_greet"] = new JsonArray("Abigail");
        if (scenario == "completed") quests["active_quests"]!["value"]![0]!["completed"] = true;
        if (scenario == "unknown") quests["active_quests"]!["status"] = "unknown";
        frame.State["quests"] = JsonSerializer.SerializeToElement(quests);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        var contacts = npcs["social_interaction"]!["value"]!.AsArray();
        var other = contacts[0]!.DeepClone();
        other["name"] = "Lewis";
        other["display_name"] = "Lewis";
        other["tile_x"] = otherX;
        contacts.Add(other);
        if (scenario == "gift")
        {
            contacts[0]!["talked_to_today"] = true;
            contacts[0]!["can_receive_gifts"] = true;
        }
        var friends = npcs["friendships"]!["value"]!.AsArray();
        var friend = friends[0]!.DeepClone();
        friend["npc_name"] = "Lewis";
        friends.Add(friend);
        var progress = npcs["grandpa_friendship_progress"]!["value"]!;
        var eligible = progress["eligible_villager_rows"]!.AsArray();
        var entry = eligible[0]!.DeepClone();
        entry["npc_name"] = "Lewis";
        entry["native_iteration_index"] = 1;
        eligible.Add(entry);
        progress["eligible_villager_count"] = 2;
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("daily")]
    [InlineData("destroyed")]
    [InlineData("completed")]
    [InlineData("missingList")]
    [InlineData("missingFlag")]
    [InlineData("missingTotal")]
    [InlineData("unknown")]
    public void MissingOrInactiveLogEvidenceCannotStartAnIntroduction(string scenario)
    {
        var frame = IntroductionFrame(4, 6, scenario, false);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(frame, new[] { "quest.advance" }, true);
        Assert.DoesNotContain(options.Options[0].EventCandidates, c => c.Available && c.Kind == "quest_npc_interaction");
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("near")]
    [InlineData("ready")]
    public void IntroductionBindsAnAvailableMemberWithoutReplacingALockedPerson(string scenario)
    {
        var frame = IntroductionFrame(4, 6, scenario, false);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(frame, new[] { "quest.advance" }, true);
        var ranked = new EventCandidateRanker().Rank(new(), options);
        var other = Assert.Single(ranked.Where(c => c.Kind == "quest_npc_interaction" &&
            c.Parameters.Any(p => p.Name == "npc_name" && p.Value == "Lewis")));
        Assert.Contains(other.Parameters, p => p.Name == "quest_expected_current_count" && p.Value == "26");
        Assert.Contains(other.Parameters, p => p.Name == "quest_expected_target_count" && p.Value == "28");
        var locked = new JsonObject
        {
            ["kind"] = "quest", ["option_id"] = "quest.advance",
            ["quest_candidate_id"] = "quest:9:SocializeQuest", ["npc_name"] = "Abigail"
        };
        var otherRows = new JsonArray(JsonSerializer.SerializeToNode(other));
        Assert.Empty(QueueReplanFilter.FilterRankedCandidates(otherRows, locked));
        var plan = new DailyPlanCompiler().CompileWithJointCalendar(ranked, frame.StateHash, 900, availableMinutes: 15);
        Assert.Single(plan.Steps, step => step.Kind == "quest_npc_interact");
        var queue = new ActionQueueCompiler().Compile(plan, frame);
        Assert.Equal("pending", queue.Status);
        if (scenario == "ready") return;
        var item = Assert.Single(queue.Items, i => i.OptionId == "executor.quest_npc_interact");
        Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "npc_name" && p.Value == "Lewis");
        var json = JsonSerializer.SerializeToNode(item)!.AsObject();
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(json, locked, "applied"));
        locked["npc_name"] = "Lewis";
        Assert.Single(QueueReplanFilter.FilterRankedCandidates(otherRows, locked));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(json, locked, "applied"));
        var log = frame.State["quests"].Deserialize<JsonObject>()!;
        log["active_quests"]!["status"] = "unknown";
        frame.State["quests"] = JsonSerializer.SerializeToElement(log);
        frame.StateHash = plan.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, frame).Status);
        log["active_quests"]!["status"] = "available";
        log["active_quests"]!["value"]![0]!["per_type_fields"]!["who_to_greet"] = new JsonArray("Abigail", "Robin");
        frame.State["quests"] = JsonSerializer.SerializeToElement(log);
        frame.StateHash = plan.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, frame).Status);
    }

    [Theory]
    [InlineData("accepted", "move_to_tile,social_interact")]
    [InlineData("daily", "wait_ticks")]
    [InlineData("destroyed", "wait_ticks")]
    [InlineData("missingFlag", "wait_ticks")]
    [InlineData("missingList", "wait_ticks")]
    [InlineData("missingTotal", "wait_ticks")]
    [InlineData("near", "move_to_tile,social_interact")]
    [InlineData("sharedTile", "move_to_tile,social_interact")]
    [InlineData("lease", "move_to_tile,social_interact")]
    [InlineData("adjacent", "social_interact")]
    [InlineData("inLoop", "wait_ticks,social_interact")]
    [InlineData("ready", "social_interact")]
    [InlineData("moved", "move_to_tile")]
    [InlineData("driftTime", "move_to_tile")]
    [InlineData("readyAfterMove", "move_to_tile")]
    [InlineData("introducedAfterMove", "move_to_tile")]
    [InlineData("introduced", "wait_ticks")]
    [InlineData("completed", "wait_ticks")]
    [InlineData("unknown", "wait_ticks")]
    [InlineData("late", "wait_ticks")]
    [InlineData("far", "wait_ticks")]
    [InlineData("noReturnMargin", "wait_ticks")]
    [InlineData("gift", "wait_ticks")]
    [InlineData("attemptLimit", "wait_ticks")]
    [InlineData("alreadyTried", "wait_ticks")]
    public async Task SocialWaitIntroducesAnotherVillagerWithoutChargingOriginalRetry(string scenario, string expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var other = scenario switch
        {
            "far" or "inLoop" => 24, "noReturnMargin" => 9, "sharedTile" => 4, "adjacent" => 5, _ => 6
        };
        var before = IntroductionFrame(4, other, scenario, false);
        var after = scenario == "inLoop" ? IntroductionFrame(4, 5, scenario, true) :
            scenario == "sharedTile" ? IntroductionFrame(4, 4, scenario, true) :
            expected.StartsWith("move", StringComparison.Ordinal)
                ? IntroductionFrame(5, scenario == "moved" ? 7 : 6, scenario, true) : before;
        foreach (var frame in new[] { before, after })
            app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var target = SocialObjective(scenario == "gift");
        target["retry_count"] = "2";
        target["retry_game_time"] = "840";
        if (scenario == "alreadyTried") target["wait_introduction"] = new JsonObject { ["start"] = 840 };
        var (_, plan, queue, ranking) = await ContactPlan(http, before, target);
        if (scenario != "ready")
            Assert.Equal("executor.wait_ticks", (string?)Assert.Single(queue["items"]!.AsArray())!["option_id"]);
        if (scenario == "near")
        {
            var opportunity = await ContactPlan(http, before, null);
            Assert.Contains(opportunity.Queue["items"]!.AsArray(), i => (string?)i!["option_id"] == "executor.social_interact");
        }
        var selected = SelectedQueueDecisionLease.Create(queue, ranking).CandidateAt(0);
        var initial = JsonSerializer.SerializeToNode(before)!.AsObject();
        var root = Directory.CreateTempSubdirectory("social-wait-");
        var options = new LiveTrainingOptions
        {
            BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
            RunId = "greeting", SaveIsolationPath = "isolated", UseDailyPlan = true,
            MaxQueueItemAttempts = scenario == "attemptLimit" ? 1 : 4,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true, SkipTraining = true,
            Goal = "grandpa_max_score_year3", UseProductExecutor = true, UseManagedCropTeacher = true,
            RequireExecutorFeedback = true, ManifestPath = Path.Combine(root.FullName, "manifest.json"),
            SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
        };
        try
        {
            Directory.CreateDirectory(options.SnapshotDir);
            string Write(string name, JsonObject value)
            {
                var path = Path.Combine(root.FullName, name + ".json");
                File.WriteAllText(path, value.ToJsonString());
                return path;
            }
            var beforePath = Write("before", initial);
            var queuePath = Write("queue", queue);
            var mechanicalPath = queuePath;
            if (scenario == "lease")
            {
                var refresh = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                    .GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                (_, _, queue, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
                    [http, options, before.StateHash, options.Goal, selected, target, null])!;
                mechanicalPath = Write("refreshed", queue);
            }
            using var transport = new ApproachTransport(app.Server.CreateHandler(), options, before, after, after);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)method.Invoke(null, new object?[] {
                client, client, options, 1, beforePath, initial, queue, before.StateHash, (string)queue["queue_id"]!,
                Write("plan", plan), Write("ranking", ranking), queuePath, beforePath, before.StateHash, "", -1,
                mechanicalPath, target, new List<JsonObject>(), true, options.BridgeSnapshotUrl, null })!;
            Assert.Equal(expected, string.Join(",", transport.Requests.Select(r => r.OptionId["executor.".Length..])));
            if (scenario == "ready")
            {
                Assert.Equal("Abigail", Assert.Single(transport.Requests).SocialNpcName);
                Assert.True((bool?)result["objective_continuation_completed"]);
                return;
            }
            var held = result["objective_continuation"]!.AsObject();
            Assert.Equal("Abigail", (string?)held["npc_name"]);
            Assert.Equal(selected.CandidateId, (string?)result["selected_queue_resume_candidate_id"]);
            Assert.False((bool?)result["objective_continuation_completed"]);
            Assert.False((bool?)result["selected_queue_decision_complete"]);
            var waited = expected.StartsWith("wait_ticks", StringComparison.Ordinal);
            Assert.Equal(waited ? "3" : "2", (string?)held["retry_count"]);
            Assert.Equal(waited ? scenario == "late" ? "1840" : "900" : "840", (string?)held["retry_game_time"]);
            if (scenario == "gift")
            {
                Assert.Equal("2", (string?)held["slot_index"]);
                Assert.Equal("(O)24", (string?)held["qualified_item_id"]);
            }
            if (expected == "wait_ticks") return;
            Assert.NotNull(held["wait_introduction"]);
            Assert.False((bool?)result["selected_queue_candidate_completed"]);
            if (expected.EndsWith("social_interact", StringComparison.Ordinal))
            {
                Assert.Equal("Lewis", transport.Requests.Last().SocialNpcName);
                Assert.Equal("talk", transport.Requests.Last().SocialActionKind);
                Assert.True((bool?)result["wait_introduction_contact_verified"]);
                Assert.Equal("social:talk:Lewis", (string?)result["effective_selected_candidate_id"]);
                Assert.Equal(before.StateHash, (string?)result["effective_before_state_hash"]);
                var last = result["step_results"]!.AsArray()[^1]!;
                Assert.Equal(after.StateHash, (string?)last["effective_before_state_hash"]);
                Assert.Equal(transport.Requests.Last().QueueId, (string?)last["effective_queue_id"]);
                Assert.Equal(selected.CandidateId, (string?)last["wait_introduction_for_candidate_id"]);
                Assert.Empty(result["completed_objective_continuations"]!.AsArray());
            }
            if (scenario == "near")
            {
                foreach (var question in new[] { false, true })
                {
                    var dialogue = IntroductionFrame(5, 6, "introduced", true);
                    ShowSocialDialogue(dialogue, question);
                    var menus = dialogue.State["menus"].Deserialize<JsonObject>()!;
                    menus["active_menu"]!["value"]!["dialogue_character_is_question"] = question;
                    dialogue.State["menus"] = JsonSerializer.SerializeToElement(menus);
                    dialogue.StateHash = SnapshotHash.ComputeStateHash(dialogue.State);
                    app.Services.GetRequiredService<StateStore>().Snapshots[dialogue.StateHash] = dialogue;
                    var menu = await ContactPlan(http, dialogue, held);
                    if (question)
                    {
                        Assert.Empty(menu.Queue["items"]!.AsArray());
                        Assert.False(QueueReplanFilter.ShouldReleaseUnavailableContinuation(held, menu.Ranking));
                    }
                    else
                    {
                        var close = Assert.Single(menu.Queue["items"]!.AsArray())!.AsObject();
                        Assert.Equal("executor.close_menu", (string?)close["option_id"]);
                        Assert.True(JsonNode.DeepEquals(held, QueueReplanFilter.RefreshAppliedObjectiveContinuation(close, held)));
                    }
                }
            }
            var resumed = await ContactPlan(http, after, held);
            if (scenario == "readyAfterMove")
                Assert.Equal("executor.social_interact", (string?)resumed.Queue["items"]![0]!["option_id"]);
            else
            {
                var wait = Assert.Single(resumed.Queue["items"]!.AsArray())!.AsObject();
                Assert.Equal("executor.wait_ticks", (string?)wait["option_id"]);
                var next = QueueReplanFilter.RefreshAppliedObjectiveContinuation(wait, held);
                Assert.NotNull(next["wait_introduction"]);
                Assert.Equal(waited ? "4" : "3", (string?)next["retry_count"]);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
