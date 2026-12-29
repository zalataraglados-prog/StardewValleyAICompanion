using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("same", true)]
    [InlineData("first", true)]
    [InlineData("future", false)]
    [InlineData("idle", false)]
    [InlineData("stale", false)]
    [InlineData("crossing", false)]
    [InlineData("short", false)]
    [InlineData("closing", false)]
    public async Task OrdinaryTalkMayStageOnlyTheWalk(string scenario, bool stage)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var before = ScheduledContactFrame(4, scenario == "short" ? 6 : 12, scenario);
        if (scenario is "first" or "future")
        {
            var npcs = before.State["npcs"].Deserialize<JsonObject>()!;
            npcs["schedules"]!["value"]![0]!["entries"]!.AsArray().RemoveAt(0);
            before.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
            before.StateHash = SnapshotHash.ComputeStateHash(before.State);
        }
        var after = ScheduledContactFrame(stage ? 6 : scenario == "short" ? 5 : 11, scenario == "short" ? 6 : 12);
        var store = app.Services.GetRequiredService<StateStore>();
        foreach (var frame in new[] { before, after }) store.Snapshots[frame.StateHash] = frame;
        var (_, plan, queue, ranking) = await ContactPlan(http, before, null);
        var original = queue["items"]![0]!.AsObject();
        Assert.Equal("executor.move_to_tile", (string?)original["option_id"]);
        var root = Directory.CreateTempSubdirectory("ordinary-contact-");
        try
        {
            var options = new LiveTrainingOptions
            {
                BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
                RunId = "arrival", SaveIsolationPath = "isolated", UseDailyPlan = true, MaxQueueItemAttempts = 1,
                ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true, SkipTraining = true,
                Goal = "grandpa_max_score_year3", UseProductExecutor = true, UseManagedCropTeacher = true,
                ManifestPath = Path.Combine(root.FullName, "manifest.json"),
                SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
            };
            Directory.CreateDirectory(options.SnapshotDir);
            string Write(string name, JsonObject value)
            {
                var path = Path.Combine(root.FullName, name + ".json");
                File.WriteAllText(path, value.ToJsonString());
                return path;
            }
            var initial = JsonSerializer.SerializeToNode(before)!.AsObject();
            var beforePath = Write("before", initial);
            var queuePath = Write("queue", queue);
            using var transport = new ApproachTransport(app.Server.CreateHandler(), options, before, after, after);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)method.Invoke(null, new object?[] {
                client, client, options, 1, beforePath, initial, queue, before.StateHash, (string)queue["queue_id"]!,
                Write("plan", plan), Write("ranking", ranking), queuePath, beforePath, before.StateHash, "", -1,
                queuePath, null, new List<JsonObject>(), true, options.BridgeSnapshotUrl, null })!;
            var request = Assert.Single(transport.Requests);
            Assert.Equal("executor.move_to_tile", request.OptionId);
            Assert.False((bool?)result["objective_continuation_completed"]);
            Assert.False((bool?)result["selected_queue_decision_complete"]);
            var leg = result["step_results"]![0]!["scheduled_contact_leg"];
            Assert.Equal(stage, leg is not null);
            if (!stage)
            {
                Assert.Equal((string?)original["queue_item_id"], request.QueueItemId);
                return;
            }
            Assert.False((bool?)result["selected_queue_candidate_completed"]);
            Assert.True((bool?)result["selected_queue_redecision_required"]);
            Assert.Null(result["objective_continuation"]);
            Assert.Equal(6, request.TargetTileX);
            Assert.Equal(6, request.TargetTileY);
            var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(options.SnapshotDir, "scheduled-walk-0001-queue.json")))!;
            Assert.Equal(request.QueueId, (string?)saved["queue_id"]);
            Assert.Equal(request.QueueItemId, (string?)Assert.Single(saved["items"]!.AsArray())!["queue_item_id"]);
            Assert.Equal("executor.social_interact", (string?)queue["items"]![1]!["option_id"]);
        }
        finally { root.Delete(true); }
    }
}
