using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Fact]
    public async Task SpringOnionDispatchRejectsLegacyNormalStackBeforeCallingTheHarness()
    {
        var s = new SnapshotEnvelope
        {
            SaveId = new() { Status = "available", Value = "harvest" },
            PlayerId = new() { Status = "available", Value = "123" },
            InGameTime = new() { Status = "available", Value = 900 },
            GameTick = 1
        };
        static object Field(object value) => new { status = "available", value };
        s.State["player"] = JsonSerializer.SerializeToElement(new
        {
            location_id = Field("Forest"), tile_x = Field(10), tile_y = Field(10),
            skills_detail = Field(new { profession_ids = new[] { 13, 16 } }),
            inventory_capacity = Field(new { has_empty_slot = false, empty_slots = 0 }),
            inventory = Field(Enumerable.Range(0, 12).Select(i => new
            {
                qualified_item_id = i == 0 ? "(O)399" : "(O)388", slot_index = i,
                stack = i == 0 ? 1 : 999, quality = 0, maximum_stack_size = 999
            }))
        });
        s.State["time"] = JsonSerializer.SerializeToElement(new { time = Field(900) });
        s.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = false, type = "none" }) });
        s.State["locations"] = JsonSerializer.SerializeToElement(new
        {
            collision_grid = Field(new { location_id = "Forest", width = 120, height = 120, notable_tiles = Array.Empty<object>() })
        });
        s.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            crops = Field(new[] { new
            {
                tile_x = 11, tile_y = 10, ready_for_harvest = true, forage_crop = true, forage_crop_id = "1",
                harvest_item_id = "399", harvest_item_qualified_id = "(O)399", harvest_method = "Grab",
                harvest_item_projection_status = SpringOnionHarvestPolicy.Projection,
                harvest_experience_skill_id = "foraging", harvest_experience_on_success_min = 3,
                harvest_experience_on_success_max = 3, harvest_experience_projection_status = "exact_from_decompiled_native_harvest"
            } })
        });
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        // Recreate the legacy decision using the old normal-quality assumption. Keep the
        // original hash so that a stale-hash rejection cannot mask a missed capacity check.
        var original = s.State["player"];
        var input = JsonSerializer.SerializeToNode(original)!;
        input["skills_detail"]!["value"] = JsonSerializer.SerializeToNode(new
        {
            profession_ids = Array.Empty<int>(), skills = new[] { new { skill_id = "foraging", effective_level = 0 } }
        });
        s.State["player"] = JsonSerializer.SerializeToElement(input);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["foraging.harvest_spring_onions"]);
        var ranked = new EventCandidateRanker().Rank(new(), available);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, s);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.harvest_crop", Assert.Single(queue.Items).OptionId);
        s.State["player"] = original;
        var dir = Directory.CreateTempSubdirectory("harvest-guard-");
        var options = new LiveTrainingOptions
        {
            BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
            RunId = "harvest", SaveIsolationPath = "isolated", UseDailyPlan = true,
            ManifestPath = Path.Combine(dir.FullName, "manifest.json"),
            SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
        };
        try
        {
            using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IStrategyCommitmentRepository>();
                services.AddSingleton<IStrategyCommitmentRepository>(new FileStrategyCommitmentRepository(dir.FullName));
            }));
            app.Services.GetRequiredService<StateStore>().Snapshots[s.StateHash] = s;
            using var transport = new LoadTransport(app.Server.CreateHandler(), options, s);
            using var client = new HttpClient(transport);
            Directory.CreateDirectory(options.SnapshotDir);
            var before = Path.Combine(dir.FullName, "before.json");
            var compiled = Path.Combine(dir.FullName, "queue.json");
            File.WriteAllText(before, JsonSerializer.Serialize(s));
            File.WriteAllText(compiled, JsonSerializer.Serialize(queue));
            var planPath = Path.Combine(dir.FullName, "plan.json");
            var ranking = Path.Combine(dir.FullName, "ranking.json");
            File.WriteAllText(planPath, JsonSerializer.Serialize(plan));
            File.WriteAllText(ranking, JsonSerializer.Serialize(new { ranked_event_candidates = ranked }));
            var execute = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)execute.Invoke(null,
                [client, client, options, 1, before, JsonSerializer.SerializeToNode(s), JsonSerializer.SerializeToNode(queue),
                 s.StateHash, queue.QueueId, planPath, ranking, compiled, before, s.StateHash, "", -1, compiled, null,
                 new List<JsonObject>(), true, null, null])!;
            Assert.True(result["selected_queue_redecision_required"]!.GetValue<bool>());
            Assert.Contains("harvest_crop_inventory_cannot_accept_grab_yield", result.ToJsonString());
            Assert.Equal(1, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            var snapshots = new DirectoryInfo(options.SnapshotDir);
            if (snapshots.Exists)
            {
                foreach (var file in snapshots.GetFiles()) file.Delete();
                snapshots.Delete();
            }
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }
}
