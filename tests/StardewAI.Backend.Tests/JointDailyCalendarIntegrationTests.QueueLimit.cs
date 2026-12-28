using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    [Theory]
    [InlineData("terminal", 1, -1)]
    [InlineData("terminal", 2, -1)]
    [InlineData("terminal", 24, -1)]
    [InlineData("same", 1, 0)]
    [InlineData("next", 1, 1)]
    [InlineData("continuation", 1, 0)]
    [InlineData("interrupt", 1, 0)]
    [InlineData("story", 1, 0)]
    [InlineData("blocked", 1, 0)]
    [InlineData("no_op", 1, 0)]
    [InlineData("unverified", 1, 0)]
    [InlineData("stale", 1, 0)]
    [InlineData("drift", 1, 0)]
    [InlineData("precompiled", 1, 0)]
    [InlineData("preference", 1, 0)]
    public async Task DailyQueueAttemptLimitSettlesOnlyVerifiedTerminalWork(string scenario, int limit, int resume)
    {
        var frame = Arrival(1200);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(frame, ["rewards.claim_starter_gift"]);
        var ranked = new EventCandidateRanker().Rank(new(), available);
        var model = new DailyPlanCompiler().Compile(ranked, frame.StateHash);
        var compiled = new ActionQueueCompiler().Compile(model, frame);
        Assert.Equal("pending", compiled.Status);
        var queue = JsonSerializer.SerializeToNode(compiled)!.AsObject();
        var ranking = JsonSerializer.SerializeToNode(new { ranked_event_candidates = ranked })!.AsObject();
        var items = queue["items"]!.AsArray();
        var head = Assert.Single(items)!.AsObject();
        Assert.True(QueueReplanFilter.RequiresFreshSnapshotReplan(head));
        if (scenario == "interrupt") head["runtime_priority_interrupt"] = "story_event";
        if (scenario is "same" or "next")
        {
            // Only the suffix identity matters: there is no budget to dispatch it.
            var suffix = head.DeepClone();
            suffix["queue_item_id"] = "suffix";
            if (scenario == "next")
            {
                var parameters = suffix["normalized_command"]!["parameters"]!.AsArray();
                parameters.Single(p => (string?)p!["name"] == "budget.accepted_candidate_index")!["value"] = "1";
                parameters.Single(p => (string?)p!["name"] == "precondition" &&
                    ((string)p["value"]!).StartsWith("candidate_id:", StringComparison.Ordinal))!["value"] = "candidate_id:next";
                ranking["ranked_event_candidates"]!.AsArray().Add(new JsonObject
                    { ["candidate_id"] = "next", ["option_id"] = "social.talk_npc" });
            }
            items.Add(suffix);
        }
        var continuation = scenario == "continuation" ? new JsonObject
            { ["kind"] = "social", ["option_id"] = "social.talk_npc", ["npc_name"] = "Emily" } : null;
        using var factory = new WebApplicationFactory<global::Program>();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new BackendEndpointTests.InMemoryStrategyCommitmentRepository());
        }));
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var root = Directory.CreateTempSubdirectory("daily-limit-");
        try
        {
            string Write(string name, object data)
            {
                var path = Path.Combine(root.FullName, name + ".json");
                File.WriteAllText(path, JsonSerializer.Serialize(data));
                return path;
            }
            var before = JsonSerializer.SerializeToNode(frame)!.AsObject();
            var beforePath = Write("before", before);
            var queuePath = Write("queue", queue);
            var options = new LiveTrainingOptions
            {
                BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
                RunId = "daily-limit", SaveIsolationPath = "isolated", UseDailyPlan = true, UseProductExecutor = true,
                MaxQueueItemAttempts = limit, AfterSnapshotWaitMs = 0, ContinueAfterBlockedQueueItems = true,
                TeacherPreferencePath = scenario == "preference" ? queuePath : "",
                PrecompiledQueuePath = scenario == "precompiled" ? queuePath : "", EmitQueueExecutionReceipt = true,
                ManifestPath = Path.Combine(root.FullName, "manifest.json"),
                SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
            };
            Directory.CreateDirectory(options.SnapshotDir);
            using var transport = new QueueLimitTransport(app.Server.CreateHandler(), options, before, scenario);
            using var client = new HttpClient(transport);
            var execute = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)execute.Invoke(null,
                [client, client, options, 1, beforePath, before, queue, frame.StateHash, compiled.QueueId,
                 Write("plan", model), Write("ranking", ranking), queuePath, beforePath, frame.StateHash,
                 "", -1, queuePath, continuation, new List<JsonObject>(), true, null, null])!;
            Assert.Equal(1, transport.Executions);
            Assert.Equal(items.Count - 1, (int?)result["final_pending_item_count"]);
            var step = Assert.Single(result["step_results"]!.AsArray())!;
            Assert.False((bool?)step["queue_replan_applied"]);
            if (limit == 1)
                Assert.Equal(scenario == "stale" ? "stale_after_snapshot" : "max_queue_item_attempts_reached",
                    (string?)step["queue_replan_stop_reason"]);
            Assert.Equal(resume != 0, (bool?)step["selected_queue_candidate_completed"] == true);
            Assert.Equal(resume != 0, (bool?)result["selected_candidate_completed"]);
            Assert.Equal(resume == -1, (bool?)result["selected_queue_decision_complete"]);
            Assert.Equal(resume, (int?)result["selected_queue_resume_index"]);
            Assert.Equal(resume switch { -1 => "", 1 => "next", _ => ranked[0].CandidateId },
                (string?)result["selected_queue_resume_candidate_id"]);
            if (continuation is not null)
                Assert.Equal("Emily", (string?)result["objective_continuation"]!["npc_name"]);
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class QueueLimitTransport(HttpMessageHandler backend, LiveTrainingOptions options,
        JsonObject before, string scenario) : DelegatingHandler(backend)
    {
        public int Executions { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            // The reduced arrival fixture is already in the backend state store.
            if (path == "/api/v1/snapshots")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) };
            if (path == "/fixture/snapshot")
            {
                var frame = before.DeepClone();
                if (scenario != "stale") frame["game_tick"] = (long)before["game_tick"]! + Executions;
                if (scenario == "story" && Executions > 0)
                    frame["state"]!["player"]!["story_event"] = JsonSerializer.SerializeToNode(new
                        { status = "available", value = new { active = true, event_up = true, event_id = "intro" } });
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(frame) };
            }
            if (path != options.ExecutorEndpointPath) return await base.SendAsync(request, token);
            Executions++;
            var row = (await request.Content!.ReadFromJsonAsync<TrainingExecutionRequest>(token))!;
            Assert.Equal("rewards.claim_starter_gift", row.OptionId);
            var response = JsonSerializer.SerializeToNode(new TrainingExecutionResult
            {
                RunId = row.RunId, QueueId = row.QueueId, QueueItemId = row.QueueItemId,
                BeforeStateHash = row.BeforeStateHash, OptionId = row.OptionId,
                Status = scenario is "blocked" or "no_op" ? scenario : "applied",
                PrimitiveVerificationStatus = scenario is "blocked" or "unverified" ? scenario : "verified"
            })!;
            if (scenario == "drift") response["product_replan_required"] = true;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
        }
    }
}
