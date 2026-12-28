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
    [InlineData(true, true, 2, true)]
    [InlineData(true, true, 1, true)]
    [InlineData(true, false, 2, false)]
    [InlineData(false, true, 2, false)]
    public async Task ArrivalMaintenanceChecksTheFarmBeforeContinuingTheTrip(
        bool dry, bool hasCan, int limit, bool shouldYield)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        // Keep the existing multi-hop introduction fixture, but approach from the bus stop.
        var before = JsonSerializer.Deserialize<SnapshotEnvelope>(JsonSerializer.Serialize(IntroductionRoute(630))
            .Replace("\"Farm\"", "\"BusStop\"").Replace("\"Town\"", "\"Farm\""))!;
        before.StateHash = SnapshotHash.ComputeStateHash(before.State);
        var after = IntroductionRoute(640);
        if (!hasCan)
        {
            var player = after.State["player"].Deserialize<JsonObject>()!;
            player["watering_can_state"] = JsonSerializer.SerializeToNode(new
            {
                status = "available", value = new { projection_status = "watering_can_missing" }
            });
            after.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        var here = after.State["current_location"].Deserialize<JsonObject>()!;
        here["crops"] = JsonSerializer.SerializeToNode(new
        {
            status = "available", value = new[] { new { needs_watering = dry, tile_x = 6, tile_y = 7 } }
        });
        after.State["current_location"] = JsonSerializer.SerializeToElement(here);
        after.StateHash = SnapshotHash.ComputeStateHash(after.State);
        var store = app.Services.GetRequiredService<StateStore>();
        foreach (var frame in new[] { before, after }) store.Snapshots[frame.StateHash] = frame;
        var target = SocialObjective(false);
        target["target_location"] = "SeedShop";
        var (_, plan, queue, ranking) = await ContactPlan(http, before, target);
        Assert.Equal("executor.traverse_connector", (string?)queue["items"]![0]!["option_id"]);
        var root = Directory.CreateTempSubdirectory("arrival-maintenance-");
        try
        {
            var options = new LiveTrainingOptions
            {
                BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
                RunId = "arrival", SaveIsolationPath = "isolated", UseDailyPlan = true, MaxQueueItemAttempts = limit,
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
                queuePath, target, new List<JsonObject>(), true, options.BridgeSnapshotUrl, null })!;
            Assert.Equal(shouldYield ? 1 : 2, transport.Requests.Count);
            if (!shouldYield) return;
            Assert.True((bool?)result["selected_queue_redecision_required"]);
            Assert.Equal(StageOneDailyMaintenancePreemptionPolicy.PreemptionReason, (string?)result["queue_replan_stop_reason"]);
            Assert.False((bool?)result["selected_queue_candidate_completed"]);
            Assert.False((bool?)result["objective_continuation_completed"]);
            Assert.Equal("Abigail", (string?)result["objective_continuation"]!["npc_name"]);
        }
        finally { root.Delete(true); }
    }
}
