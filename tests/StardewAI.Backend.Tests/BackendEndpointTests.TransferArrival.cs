using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("same", true)]
    [InlineData("other_stack", true)]
    [InlineData("quantity", false)]
    [InlineData("item", false)]
    [InlineData("quality", false)]
    [InlineData("slot", false)]
    [InlineData("unavailable", false)]
    [InlineData("moved_away", false)]
    public async Task TransferArrivalRecompilesOnlyTheSelectedStack(string change, bool allowed)
    {
        var (source, ranked) = TransferPair(false, otherChest: true);
        var pair = ranked.Skip(2).ToArray();
        var plan = new DailyPlanCompiler().Compile(pair, source.StateHash);
        var compiled = new ActionQueueCompiler().Compile(plan, source);
        Assert.Equal(new[] { "executor.move_to_tile", "executor.transfer_material" },
            compiled.Items.Select(x => x.OptionId));
        var queue = JsonSerializer.SerializeToNode(compiled)!.AsObject();
        var before = JsonSerializer.SerializeToNode(source)!.AsObject();
        var arrival = before.DeepClone();
        var player = arrival["state"]!["player"]!;
        var target = compiled.Items[1].NormalizedCommand.Parameters;
        int Stand(string axis) => int.Parse(target.Single(x => x.Name == "stand_tile_" + axis).Value);
        if (change != "moved_away")
        {
            player["tile_x"]!["value"] = Stand("x");
            player["tile_y"]!["value"] = Stand("y");
        }
        var nodes = arrival["state"]!["farm"]!["material_inventory_graph"]!["value"]!["inventory_nodes"]!.AsArray();
        var slots = nodes[0]!["slots"]!.AsArray();
        var selected = slots.Single(x => (int)x!["slot_index"]! == 4)!;
        switch (change)
        {
            case "other_stack": slots[1]!["stack"] = 48; break;
            case "quantity": selected["stack"] = 41; break;
            case "item": selected["qualified_item_id"] = "(O)388"; break;
            case "quality": selected["quality"] = 1; break;
            case "slot": selected["slot_index"] = 5; break;
            case "unavailable": nodes.Single(x => (string?)x!["node_id"] == "chest:Farm:8,5")!["actor_use_authorized"] = false; break;
        }
        arrival["game_tick"] = 2;
        var hash = SnapshotHash.ComputeStateHash(arrival.Deserialize<SnapshotEnvelope>()!.State);
        arrival["state_hash"] = hash;
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        app.Services.GetRequiredService<StateStore>().Snapshots[source.StateHash] = source;
        var root = Directory.CreateTempSubdirectory("transfer-arrival-");
        var options = new LiveTrainingOptions
        {
            Root = root.FullName, BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot",
            ExecutorUrl = "http://test", RunId = "arrival", SaveIsolationPath = "isolated", UseDailyPlan = true,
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
            using var transport = new ArrivalProbe(app.Server.CreateHandler(), options, before, arrival);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)method.Invoke(null, new object?[] {
                client, client, options, 1, beforePath, before, queue, source.StateHash, compiled.QueueId,
                Write("plan", plan), Write("ranking", new { ranked_event_candidates = pair }), queuePath,
                beforePath, source.StateHash, "", -1, queuePath, null, new List<JsonObject>(), true, null, null })!;
            var walk = result["step_results"]![0]!;
            Assert.Equal("applied", (string?)walk["status"]);
            Assert.False((bool)walk["selected_queue_candidate_completed"]!);
            if (!allowed)
            {
                Assert.Single(transport.Seen);
                Assert.True((bool)walk["selected_queue_redecision_required"]!);
                return;
            }
            Assert.True((bool)walk["queue_replan_applied"]!);
            Assert.Equal(2, transport.Seen.Count);
            var sent = transport.Seen.Last();
            Assert.Equal("executor.transfer_material", sent.OptionId);
            Assert.Equal(hash, sent.BeforeStateHash);
            Assert.NotEqual(source.StateHash, hash);
            Assert.Equal("(O)330", sent.MaterialTransferIntent!.QualifiedItemId);
            Assert.Equal(4, sent.MaterialTransferIntent.SourceSlotIndex);
            Assert.Equal("chest:Farm:8,5", sent.MaterialTransferIntent.DestinationNodeId);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    // Observe dispatch only. This fixture never supplies a successful native transfer.
    private sealed class ArrivalProbe(HttpMessageHandler backend, LiveTrainingOptions options,
        JsonNode before, JsonNode arrival) : DelegatingHandler(backend)
    {
        internal List<TrainingExecutionRequest> Seen { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/fixture/snapshot")
            {
                var frame = (Seen.Count == 0 ? before : arrival).DeepClone();
                frame["game_tick"] = Seen.Count + 1;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(frame) };
            }
            if (path != options.ExecutorEndpointPath) return await base.SendAsync(request, token);

            var row = (await request.Content!.ReadFromJsonAsync<TrainingExecutionRequest>(token))!;
            Seen.Add(row);
            var walk = Seen.Count == 1;
            var receipt = new TrainingExecutionResult
            {
                RunId = row.RunId, QueueId = row.QueueId, QueueItemId = row.QueueItemId,
                BeforeStateHash = row.BeforeStateHash, OptionId = row.OptionId,
                Status = walk ? "applied" : "blocked", PrimitiveVerificationStatus = walk ? "verified" : "blocked"
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(receipt) };
        }
    }
}
