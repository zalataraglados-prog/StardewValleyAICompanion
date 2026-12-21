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
        var snapshot = MaterialTransferTestFixture.Snapshot(locked: false);
        snapshot.SaveId = new() { Status = "available", Value = "test" };
        snapshot.PlayerId = new() { Status = "available", Value = "1" };
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        var slots = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![withdraw ? 1 : 0]!["slots"]!.AsArray();
        var second = slots[0]!.DeepClone();
        second["slot_index"] = withdraw ? 1 : 3;
        second["qualified_item_id"] = "(O)388";
        slots.Add(second);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[snapshot.StateHash] = snapshot;

        JsonObject? envelope = null;
        JsonObject Compile(int index)
        {
            var parameters = MaterialTransferTestFixture.Parameters(includeStand: false, withdraw: withdraw);
            if (index == 1)
            {
                parameters.Single(p => p.Name == "source_slot_index").Value = withdraw ? "1" : "3";
                parameters.Single(p => p.Name == "qualified_item_id").Value = "(O)388";
                parameters.Single(p => p.Name == "quantity").Value = withdraw ? "5" : "40";
            }
            var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
                new[] { new OptionAvailabilityCandidate { OptionId = "inventory.transfer_item", Parameters = parameters } },
                includeExecutorCalibrationOptions: true);
            var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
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
        await (Task)Fn("TryBatchMaterialTransfersAsync").Invoke(null, new object[] { client, options, items, first, readiness! })!;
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
}
