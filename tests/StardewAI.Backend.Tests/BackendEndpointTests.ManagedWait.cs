using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("dailyPair", true)]
    [InlineData("afterIntroductions", true)]
    [InlineData("alreadyTalked", false)]
    [InlineData("unknownFriend", false)]
    [InlineData("duplicateFriend", false)]
    [InlineData("dailySuppressed", false)]
    [InlineData("dailyUnbound", false)]
    [InlineData("otherPending", false)]
    [InlineData("alternative", true)]
    [InlineData("adjacent", true)]
    [InlineData("released", true)]
    [InlineData("first", false)]
    [InlineData("sameClock", false)]
    [InlineData("originalReady", false)]
    [InlineData("otherGoal", false)]
    [InlineData("notBound", false)]
    [InlineData("explicit", false)]
    [InlineData("scoped", false)]
    [InlineData("gift", false)]
    [InlineData("completed", false)]
    [InlineData("introduced", false)]
    [InlineData("missingList", false)]
    [InlineData("suppressed", false)]
    [InlineData("late", false)]
    [InlineData("tampered", false)]
    [InlineData("unboundFile", false)]
    public async Task ManagedWaitReconsidersOnlyAnIndependentBoundGreeting(string scenario, bool expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var source = IntroductionFrame(4, 24, "ready", false);
        store.Snapshots[source.StateHash] = source;
        var (_, plan, _, ranking) = await ContactPlan(http, source, null);
        var goal = (string)plan["goal_id"]!;
        var objective = SocialObjective(scenario == "gift");
        if (scenario != "first")
        {
            objective["retry_count"] = "2";
            objective["retry_game_time"] = scenario == "sameClock" ? "900" : "840";
        }
        var frame = IntroductionFrame(4, scenario == "adjacent" ? 5 : 24,
            scenario == "originalReady" ? "ready" : scenario, false);
        if (scenario is "dailyPair" or "dailySuppressed" or "dailyUnbound" or "duplicateFriend" or
            "afterIntroductions" or "alreadyTalked" or "unknownFriend" or "otherPending")
        {
            var quests = frame.State["quests"].Deserialize<JsonObject>()!;
            var rows = quests["active_quests"]!["value"]!.AsArray();
            rows[0]!["per_type_fields"]!["who_to_greet"] = new JsonArray(scenario == "otherPending" ? "Lewis" : "Willy");
            if (scenario == "afterIntroductions") rows.Clear();
            frame.State["quests"] = JsonSerializer.SerializeToElement(quests);
            var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
            var friends = npcs["friendships"]!["value"]!.AsArray();
            foreach (var person in friends)
                person!["talked_to_today"] = scenario == "alreadyTalked" && (string?)person["npc_name"] == "Abigail";
            if (scenario == "unknownFriend") friends.RemoveAt(1);
            if (scenario == "duplicateFriend") friends.Add(friends[1]!.DeepClone());
            frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
            frame.StateHash = StardewAI.Contracts.State.SnapshotHash.ComputeStateHash(frame.State);
        }
        store.Snapshots[frame.StateHash] = frame;
        var waiting = await ContactPlan(http, frame, objective);
        if (scenario is "notBound" or "dailyUnbound")
            plan["primary_candidate_ids"] = new JsonArray("social:talk:Abigail");

        var root = Directory.CreateTempSubdirectory("managed-social-wait-");
        try
        {
            string Write(string name, JsonObject value)
            {
                var path = Path.Combine(root.FullName, name + ".json");
                File.WriteAllText(path, value.ToJsonString());
                return path;
            }
            string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            var planPath = Write("plan", plan);
            var rankingPath = Write("ranking", ranking);
            var path = Write("decision", new JsonObject
            {
                ["decision_plan_path"] = planPath,
                ["decision_ranking_path"] = scenario == "unboundFile" ? planPath : rankingPath,
                ["input_artifact_hashes"] = new JsonObject { [planPath] = Hash(planPath), [rankingPath] = Hash(rankingPath) }
            });
            var reference = new CropTeacherDailyDecisionReference(path, Hash(path));
            var lease = SelectedQueueDecisionLease.CreateFromPlan(plan.Deserialize<SmallModelPlanEnvelope>()!, ranking);
            var original = Assert.Single(lease.Candidates.Where(c => c.CandidateId == "social:talk:Abigail"));
            var selected = original with { ObjectiveContinuation = objective, OptionId = (string)objective["option_id"]! };
            var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
            var type = program.GetNestedType("CropTeacherDailySelection", BindingFlags.NonPublic)!;
            object Selection(SelectedQueueDecisionLease current) => Activator.CreateInstance(type, 1,
                scenario == "otherGoal" ? "goal.economy.earn_money" : goal, current, new HashSet<string>(), planPath, rankingPath)!;
            var parent = Selection(lease);
            var continuations = new Dictionary<string, JsonObject> { [selected.CandidateId] = objective };
            type.GetProperty("DecisionReference")!.SetValue(parent, reference);
            type.GetProperty("ForeignObjectiveContinuations")!.SetValue(parent, continuations);
            var other = SocialObjective(false);
            other["npc_name"] = "Lewis";
            if (scenario is "suppressed" or "dailySuppressed")
                type.GetProperty("SuppressedForeignContinuations")!.SetValue(parent, new[] { other });
            var options = JointStockOptions(http, scenario != "scoped");
            if (scenario == "explicit") options.DailyPlanCandidateId = original.CandidateId;
            if (scenario == "tampered") File.AppendAllText(rankingPath, " ");
            async Task<object?> Review()
            {
                var task = (Task)program.GetMethod("BuildManagedGreetingAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                    .Invoke(null, [http, options, frame, parent, selected, waiting.Queue])!;
                await task;
                return task.GetType().GetProperty("Result")!.GetValue(task);
            }
            if (scenario is "tampered" or "unboundFile")
            {
                await Assert.ThrowsAsync<InvalidDataException>(Review);
                return;
            }
            var result = await Review();
            if (!expected)
            {
                Assert.Null(result);
                return;
            }
            Assert.NotNull(result);
            var next = (SelectedQueueDecisionLease)result.GetType().GetField("Item3")!.GetValue(result)!;
            var greeting = Assert.Single(next.Candidates);
            Assert.Equal("social:talk:Lewis", greeting.CandidateId);
            if (scenario == "alternative")
            {
                var quote = (JsonObject)result.GetType().GetField("Item1")!.GetValue(result)!;
                var minutes = quote["steps"]![0]!["parameters"]!.AsArray()
                    .Single(p => (string?)p!["name"] == "budget.candidate_minutes")!["value"];
                var wait = waiting.Plan["steps"]![0]!["parameters"]!.AsArray()
                    .Single(p => (string?)p!["name"] == "budget.candidate_minutes")!["value"];
                Assert.True(int.Parse((string)minutes!) > int.Parse((string)wait!));
            }
            var resume = result.GetType().GetField("Item4")!.GetValue(result)!;
            type.GetProperty("ReviewedWait")!.SetValue(parent, resume);
            var child = Selection(next);
            type.GetProperty("PausedSelection")!.SetValue(child, parent);
            object Resume() => program.GetMethod("ResumeAfterManagedGreeting", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [child])!;
            Assert.Same(child, Resume()); // In flight, including a verified walk, not a verified greeting.
            if (scenario == "released")
                type.GetProperty("SuppressedForeignContinuations")!.SetValue(child, new[] { other });
            else
                type.GetProperty("CompletedForeignCandidateIds")!.SetValue(child, new HashSet<string> { greeting.CandidateId });
            parent = Resume();
            Assert.NotSame(child, parent);
            Assert.Empty((IReadOnlySet<string>)type.GetProperty("CompletedForeignCandidateIds")!.GetValue(parent)!);
            var held = Assert.Single((IReadOnlyDictionary<string, JsonObject>)type.GetProperty("ForeignObjectiveContinuations")!.GetValue(parent)!);
            Assert.Equal(original.CandidateId, held.Key);
            Assert.Equal("2", (string?)held.Value["retry_count"]);
            Assert.Equal("840", (string?)held.Value["retry_game_time"]);
            Assert.Null(await Review());
            var ready = await ContactPlan(http, source, held.Value);
            var terminal = Assert.Single(ready.Queue["items"]!.AsArray())!.AsObject();
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(terminal, held.Value, "applied"));
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, other, "applied"));
        }
        finally { root.Delete(true); }
    }
}
