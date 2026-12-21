using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static (SnapshotEnvelope Snapshot, PolicyEventCandidatePrediction[] Ranked) TransferPair(
        bool withdraw, bool otherChest = false)
    {
        var snapshot = MaterialTransferTestFixture.Snapshot(locked: false);
        snapshot.SaveId = new() { Status = "available", Value = "test" };
        snapshot.PlayerId = new() { Status = "available", Value = "1" };
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        var slots = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![withdraw ? 1 : 0]!["slots"]!.AsArray();
        var second = slots[0]!.DeepClone();
        second["slot_index"] = withdraw ? 1 : 3;
        second["qualified_item_id"] = "(O)388";
        slots.Add(second);
        if (otherChest)
        {
            var third = second.DeepClone();
            third["slot_index"] = 4;
            third["qualified_item_id"] = "(O)330";
            slots.Add(third);
        }
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snapshot.BridgeVersion = "test";
        foreach (var name in new[] { "environment", "identity", "mods", "npcs", "quests", "world_progress", "modded_state" })
            snapshot.State[name] = JsonSerializer.SerializeToElement(new JsonObject());
        snapshot.State["time"] = JsonSerializer.SerializeToElement(new
        {
            time = new { value = 900, status = "available", source = new { kind = "game_object", path = "test" },
                adapter = "test", read_at_tick = 1, confidence = 1 }
        });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        PolicyEventCandidatePrediction Rank(int index)
        {
            var parameters = MaterialTransferTestFixture.Parameters(includeStand: false, withdraw: withdraw);
            if (index == 1)
            {
                parameters.Single(p => p.Name == "source_slot_index").Value = withdraw ? "1" : "3";
                parameters.Single(p => p.Name == "qualified_item_id").Value = "(O)388";
                parameters.Single(p => p.Name == "quantity").Value = withdraw ? "5" : "40";
            }
            if (index == 2)
            {
                parameters.Single(p => p.Name == "source_slot_index").Value = "4";
                parameters.Single(p => p.Name == "qualified_item_id").Value = "(O)330";
                parameters.Single(p => p.Name == "destination_node_id").Value = "chest:Farm:8,5";
            }
            var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
                new[] { new OptionAvailabilityCandidate { OptionId = "inventory.transfer_item", Parameters = parameters } },
                includeExecutorCalibrationOptions: true);
            return Assert.Single(new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability));
        }
        return (snapshot, otherChest ? [Rank(0), Rank(1), Rank(2)] : [Rank(0), Rank(1)]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MaterialTransferBatchDispatchRequiresOneLedgerView(bool withdraw, bool drift)
    {
        var repository = new InMemoryStrategyCommitmentRepository();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(repository);
        }));
        using var client = app.CreateClient();
        var (snapshot, pair) = TransferPair(withdraw);
        app.Services.GetRequiredService<StateStore>().Snapshots[snapshot.StateHash] = snapshot;
        JsonObject? envelope = null;
        JsonObject Compile(int index)
        {
            var ranked = new[] { pair[index] };
            var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            envelope ??= JsonSerializer.SerializeToNode(queue)!.AsObject();
            var item = JsonSerializer.SerializeToNode(Assert.Single(queue.Items))!.AsObject();
            item["runtime_queue_id"] = "batch";
            item["queue_item_id"] = "line" + index;
            return item;
        }

        var items = new[] { Compile(0), Compile(1) };
        envelope!["queue_id"] = "batch";
        envelope["items"] = new JsonArray(items);
        TeacherPreferenceQueueLoader.Validate(envelope, snapshot.StateHash, "training_singleplayer");
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        MethodInfo Fn(string name) => program.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
        var options = new LiveTrainingOptions
        {
            BackendUrl = client.BaseAddress!.ToString().TrimEnd('/'), MaxQueueItemAttempts = 6,
            RunId = "batch-test", SaveIsolationPath = "isolated"
        };
        var readiness = await (Task<JsonObject?>)Fn("ReadDispatchReadinessAsync").Invoke(null,
            new object[] { client, options, items[0], snapshot.StateHash, "batch" })!;
        Assert.Equal("not_applicable", readiness?["status"]?.ToString());
        if (drift) repository.Get(snapshot).Revision++;
        var first = (TrainingExecutionRequest)Fn("BuildExecutionRequest").Invoke(null,
            new object[] { options, items[0], snapshot.StateHash, "batch", "inventory.transfer_item" })!;
        await (Task)Fn("TryBatchMaterialTransfersAsync").Invoke(null, new object?[] { client, options, items,
            0, 0, first, readiness, null, -1, JsonSerializer.SerializeToNode(snapshot), "daily.closed_loop" })!;
        if (drift)
        {
            Assert.Null(first.MaterialTransferBatch);
            return;
        }
        Assert.NotNull(first.MaterialTransferBatch);
        Assert.Equal(2, first.MaterialTransferBatch.DispatchChecks.Length);
        var following = Assert.Single(first.MaterialTransferBatch.Following);
        Assert.Equal("line1", following.QueueItemId);
        Assert.Equal("(O)388", following.MaterialTransferIntent!.QualifiedItemId);
        Assert.Equal(withdraw ? 5 : 40, following.MaterialTransferIntent.Quantity);
    }

    [Theory]
    [InlineData(false, true, "complete")]
    [InlineData(true, true, "complete")]
    [InlineData(false, false, "complete")]
    [InlineData(false, true, "next_chest")]
    [InlineData(false, true, "partial")]
    public async Task MaterialTransferBatchDispatchThroughRuntime(bool withdraw, bool daily, string scenario)
    {
        var otherChest = scenario == "next_chest";
        var (snapshot, pair) = TransferPair(withdraw, otherChest);
        var plan = new DailyPlanCompiler().Compile(pair, snapshot.StateHash);
        var compiled = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal(new[] { "executor.transfer_material", "executor.transfer_material" },
            compiled.Items.Take(2).Select(row => row.OptionId));
        if (otherChest)
            Assert.Equal(new[] { "executor.move_to_tile", "executor.transfer_material" },
                compiled.Items.Skip(2).Select(row => row.OptionId));
        var queue = JsonSerializer.SerializeToNode(compiled)!.AsObject();
        var before = JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new InMemoryStrategyCommitmentRepository());
        }));
        app.Services.GetRequiredService<StateStore>().Snapshots[snapshot.StateHash] = snapshot;
        var root = Directory.CreateTempSubdirectory("transfer-pair-");
        var options = new LiveTrainingOptions
        {
            BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
            RunId = "transfer-pair", SaveIsolationPath = "isolated", UseDailyPlan = daily,
            ManifestPath = Path.Combine(root.FullName, "manifest.json"), Goal = "daily.closed_loop",
            EmitQueueExecutionReceipt = true, SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
        };
        try
        {
            Directory.CreateDirectory(options.SnapshotDir);
            string Write(string name, object value)
            {
                var path = Path.Combine(root.FullName, name + ".json");
                File.WriteAllText(path, JsonSerializer.Serialize(value));
                return path;
            }
            var beforePath = Write("before", before);
            var queuePath = Write("queue", queue);
            using var backend = app.Server.CreateHandler();
            using var transport = new TransferTransport(backend, options, before, scenario == "partial");
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)method.Invoke(null, new object?[] {
                client, client, options, 1, beforePath, before, queue, snapshot.StateHash, compiled.QueueId,
                Write("plan", plan), Write("ranking", new { ranked_event_candidates = pair }), queuePath,
                beforePath, snapshot.StateHash, "", -1, queuePath, null, new List<JsonObject>(), true, null, null })!;
            Assert.Equal(1, transport.Requests);
            Assert.Equal("material_transfer_batch", result["queue_execution_mode"]!.ToString());
            if (scenario == "partial")
            {
                Assert.False(result["success"]!.GetValue<bool>());
                Assert.True(result["selected_queue_redecision_required"]!.GetValue<bool>());
                Assert.False(result["selected_queue_decision_complete"]!.GetValue<bool>());
                Assert.Equal("applied", result["material_transfer_receipts"]![0]!["status"]!.ToString());
                Assert.Equal("blocked", result["material_transfer_receipts"]![1]!["status"]!.ToString());
                return;
            }
            Assert.True(result["success"]!.GetValue<bool>());
            if (daily)
            {
                Assert.Equal(!otherChest, result["selected_queue_decision_complete"]!.GetValue<bool>());
                Assert.Equal(otherChest ? 2 : -1, result["selected_queue_resume_index"]!.GetValue<int>());
                if (otherChest) Assert.Equal(pair[2].CandidateId, result["selected_queue_resume_candidate_id"]!.ToString());
                Assert.Equal(1, result["effective_selected_queue_index"]!.GetValue<int>());
            }
            Assert.Equal(2, result["executed_item_count"]!.GetValue<int>());
            Assert.Equal(otherChest ? 2 : 0, result["final_pending_item_count"]!.GetValue<int>());
        }
        finally
        {
            foreach (var file in root.GetFiles()) file.Delete();
            foreach (var file in new DirectoryInfo(options.SnapshotDir).GetFiles()) file.Delete();
            Directory.Delete(options.SnapshotDir);
            root.Delete();
        }
    }

    private sealed class TransferTransport(HttpMessageHandler backend, LiveTrainingOptions options, JsonObject before, bool partial)
        : DelegatingHandler(backend)
    {
        public int Requests { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/fixture/snapshot")
            {
                var after = before.DeepClone();
                after["game_tick"] = 2;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(after) };
            }
            if (path == options.ExecutorEndpointPath)
            {
                Requests++;
                var head = (await request.Content!.ReadFromJsonAsync<TrainingExecutionRequest>(token))!;
                Assert.NotNull(head.MaterialTransferBatch);
                var next = Assert.Single(head.MaterialTransferBatch.Following);
                TrainingExecutionResult Done(TrainingExecutionRequest row) => new()
                {
                    RunId = row.RunId, QueueId = row.QueueId, QueueItemId = row.QueueItemId,
                    BeforeStateHash = row.BeforeStateHash, OptionId = row.OptionId,
                    Status = "applied", PrimitiveVerificationStatus = "verified",
                    MaterialTransferNativeMenuOpened = true, MaterialTransferNativeLockReleased = true,
                    MaterialTransferClickCount = 1, MaterialTransferIntent = row.MaterialTransferIntent,
                    MaterialTransferProjection = row.MaterialTransferProjection,
                    MaterialTransferSourceStackBefore = row.MaterialTransferIntent!.ExpectedSourceStack,
                    MaterialTransferSourceStackAfter = row.MaterialTransferProjection!.SourceStackAfter,
                    MaterialTransferDestinationQuantityBefore = row.MaterialTransferProjection.DestinationQuantityBefore,
                    MaterialTransferDestinationQuantityAfter = row.MaterialTransferProjection.DestinationQuantityAfter
                };
                var response = Done(head);
                response.MaterialTransferReceipts = [Done(head), Done(next)];
                if (partial)
                {
                    var failed = response.MaterialTransferReceipts[1];
                    failed.Status = failed.PrimitiveVerificationStatus = "blocked";
                    failed.MaterialTransferSourceStackAfter = failed.MaterialTransferSourceStackBefore;
                    failed.MaterialTransferDestinationQuantityAfter = failed.MaterialTransferDestinationQuantityBefore;
                    failed.BlockReasons = ["material_transfer_live_slot_or_capacity_changed"];
                    response.Status = response.PrimitiveVerificationStatus = "blocked";
                }
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
            }
            return await base.SendAsync(request, token);
        }
    }
}
