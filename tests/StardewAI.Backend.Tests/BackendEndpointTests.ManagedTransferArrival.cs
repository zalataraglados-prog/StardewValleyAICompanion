using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("same", true)]
    [InlineData("unrelated", true)]
    [InlineData("other-item", false)]
    [InlineData("quality", false)]
    [InlineData("slot", false)]
    [InlineData("quantity", false)]
    [InlineData("locked", false)]
    [InlineData("off-stand", false)]
    [InlineData("reserved", false)]
    public async Task ManagedTransferReturnsTheWalkBeforeBindingOneFreshStack(string change, bool allowed)
    {
        var (source, ranked) = TransferPair(false, otherChest: true);
        var actor = JsonSerializer.SerializeToNode(source.State["player"])!;
        actor["energy"] = actor["tile_x"]!.DeepClone();
        actor["energy"]!["value"] = 100;
        source.State["player"] = JsonSerializer.SerializeToElement(actor);
        source.StateHash = SnapshotHash.ComputeStateHash(source.State);
        var pair = ranked.Skip(2).ToArray();
        var plan = new DailyPlanCompiler().Compile(pair, source.StateHash);
        var original = new ActionQueueCompiler().Compile(plan, source);
        Assert.Equal(2, original.Items.Length);
        var ranking = JsonSerializer.SerializeToNode(new { ranked_event_candidates = pair })!.AsObject();
        var lease = SelectedQueueDecisionLease.CreateFromPlan(plan, ranking);
        var repo = new InMemoryStrategyCommitmentRepository();
        using var app = SocialRecoveryApp(repo);
        using var guard = new TransferGuardProbe(app.Server.CreateHandler());
        using var http = new HttpClient(guard) { BaseAddress = new Uri("http://localhost") };
        var root = Directory.CreateTempSubdirectory("managed-stack-");
        try
        {
            var options = JointStockOptions(http, false);
            options.Root = root.FullName;
            Directory.CreateDirectory(options.SnapshotDir);
            var store = app.Services.GetRequiredService<StateStore>();
            store.Snapshots[source.StateHash] = source;
            var first = await ManagedContactRefresh(http, options, source, lease, goal: plan.GoalId);
            Assert.False(first.Released);
            var walk = Assert.Single(first.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.move_to_tile", (string?)walk["option_id"]);
            var cursor = QueueReplanFilter.ReadObjectiveContinuation(walk);
            Assert.NotNull(cursor);
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(walk, cursor, "applied"));
            Assert.Empty(guard.Checked);
            // Reopen the original selection as the retained-decision reader does.
            var reopened = SelectedQueueDecisionLease.CreateFromPlan(plan, ranking);
            var selected = reopened.CandidateAt(0);
            Assert.True(JsonNode.DeepEquals(selected.ObjectiveContinuation, cursor));
            var foreign = cursor.DeepClone().AsObject();
            foreign["source_slot_index"] = "5";
            Assert.Throws<InvalidDataException>(() => CropTeacherSharedCandidateSelection.ValidateContinuation(selected, foreign));

            var arrival = JsonSerializer.SerializeToNode(source)!;
            var player = arrival["state"]!["player"]!;
            if (change != "off-stand")
            {
                player["tile_x"]!["value"] = int.Parse((string)cursor["stand_tile_x"]!);
                player["tile_y"]!["value"] = int.Parse((string)cursor["stand_tile_y"]!);
            }
            var nodes = arrival["state"]!["farm"]!["material_inventory_graph"]!["value"]!["inventory_nodes"]!.AsArray();
            var slots = nodes[0]!["slots"]!.AsArray();
            var stack = slots.Single(s => (int)s!["slot_index"]! == 4)!;
            switch (change)
            {
                case "unrelated": slots[1]!["stack"] = 48; break;
                case "other-item": stack["qualified_item_id"] = "(O)388"; break;
                case "quantity": stack["stack"] = 41; break;
                case "slot": stack["slot_index"] = 5; break;
                case "quality": stack["quality"] = 1; break;
                case "locked": nodes.Single(n => (string?)n!["node_id"] == "chest:Farm:8,5")!["actor_use_authorized"] = false; break;
            }
            var current = arrival.Deserialize<SnapshotEnvelope>()!;
            current.GameTick++;
            current.StateHash = SnapshotHash.ComputeStateHash(current.State);
            if (change == "same")
            {
                var before = JsonSerializer.SerializeToNode(source)!.AsObject();
                options.EmitQueueExecutionReceipt = true;
                options.ManifestPath = Path.Combine(root.FullName, "manifest.json");
                options.SaveIsolationPath = "isolated";
                options.BridgeSnapshotUrl = "http://localhost/fixture/snapshot";
                options.ExecutorUrl = "http://localhost";
                options.SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode;
                string Write(string name, JsonObject value)
                {
                    var path = Path.Combine(root.FullName, name + ".json");
                    File.WriteAllText(path, value.ToJsonString());
                    return path;
                }
                var beforePath = Write("before", before);
                var queuePath = Write("queue", first.Queue);
                using var probe = new ArrivalProbe(app.Server.CreateHandler(), options, before,
                    JsonSerializer.SerializeToNode(current)!);
                using var client = new HttpClient(probe);
                var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                    .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                var receipt = await (Task<JsonObject>)method.Invoke(null, [client, client, options, 1, beforePath,
                    before, first.Queue, source.StateHash, (string)first.Queue["queue_id"]!, Write("plan", first.Plan),
                    Write("ranking", first.Evidence), queuePath, beforePath, source.StateHash, selected.CandidateId,
                    0, queuePath, cursor, new List<JsonObject>(), false, null, null])!;
                Assert.Equal("executor.move_to_tile", Assert.Single(probe.Seen).OptionId);
                Assert.True((bool)receipt["queue_progress_verified"]!);
                Assert.False((bool)receipt["selected_candidate_completed"]!);
                Assert.False((bool)receipt["objective_continuation_completed"]!);
                Assert.True(JsonNode.DeepEquals(cursor, receipt["objective_continuation"]));
                typeof(StardewAI.GoalConditionedBootstrap.CropTeacherSharedSourceReturn).Assembly
                    .GetType("StardewAI.GoalConditionedBootstrap.NativeExecutionActionSourceReader", true)!
                    .GetMethod("VerifyNativeWorkObjectiveContinuation", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, [first.Queue.Deserialize<ActionQueueEnvelope>()!, JsonSerializer.SerializeToElement(receipt), false]);
            }
            store.Snapshots[current.StateHash] = current;
            if (change == "reserved")
                guard.BeforeCheck = () => Assert.True(repo.UpsertMaterial(current, new()
                {
                    StateHash = current.StateHash, ExpectedLedgerRevision = repo.Get(current).Revision, ReservationId = "held",
                    SourceDecisionId = "other", GoalId = "other", Purpose = "craft",
                    NodeId = "player:1", SlotIndex = 4, QualifiedItemId = "(O)330", Quantity = 40
                }).Accepted);
            var next = await ManagedContactRefresh(http, options, current, reopened, goal: plan.GoalId, continuation: cursor);
            Assert.Equal(!allowed, next.Released);
            if (!allowed)
            {
                Assert.False((bool)next.Evidence["native_dispatch_performed"]!);
                Assert.False((bool)next.Evidence["selected_candidate_completed"]!);
                if (change == "reserved")
                {
                    Assert.Single(guard.Checked);
                    Assert.False((bool)next.Evidence["transfer_dispatch_readiness"]!["ready"]!);
                    Assert.Contains("dispatch_material_transfer_preparation_binding_drifted",
                        next.Evidence["transfer_dispatch_readiness"]!.ToJsonString());
                }
                return;
            }

            var transfer = Assert.Single(next.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.transfer_material", (string?)transfer["option_id"]);
            Assert.Equal(current.StateHash, (string?)transfer["normalized_command"]!["state_hash"]);
            Assert.NotEqual(original.QueueId, (string?)next.Queue["queue_id"]);
            Assert.Equal(current.StateHash, Assert.Single(guard.Checked));
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(transfer, cursor, "blocked"));
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(transfer, cursor, "applied"));
            VerifyManagedContactJournal(transfer, selected, cursor);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagedTransferReturnsIndependentStackLocksForASharedStand(bool withdraw)
    {
        var (source, pair) = TransferPair(withdraw);
        var plan = new DailyPlanCompiler().Compile(pair, source.StateHash);
        Assert.Equal(new[] { "move_to_tile", "transfer_material", "transfer_material" },
            plan.Steps.Select(step => step.Kind));
        var ranking = JsonSerializer.SerializeToNode(new { ranked_event_candidates = pair })!.AsObject();
        var lease = SelectedQueueDecisionLease.CreateFromPlan(plan, ranking);
        var first = lease.CandidateAt(0).ObjectiveContinuation!;
        var second = lease.CandidateAt(1).ObjectiveContinuation!;
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual((string?)first["source_slot_index"], (string?)second["source_slot_index"]);
        Assert.Throws<InvalidDataException>(() =>
            CropTeacherSharedCandidateSelection.ValidateContinuation(lease.CandidateAt(1), first));
        var remaining = QueueReplanFilter.FilterSuppressedContinuations(ranking["ranked_event_candidates"]!.AsArray(), [first]);
        Assert.Equal(lease.CandidateAt(1).CandidateId, (string?)Assert.Single(remaining)!["candidate_id"]);
    }

    [Theory]
    [InlineData("acquisition_contract")]
    [InlineData("crop_sale_stock_transfer_prepare_request_json")]
    [InlineData("museum_output_custody_version")]
    public void ManagedTransferReturnsNoOrdinaryCursorForControlledSelections(string control)
    {
        var (source, ranked) = TransferPair(false, otherChest: true);
        var pair = ranked.Skip(2).ToArray();
        var plan = new DailyPlanCompiler().Compile(pair, source.StateHash);
        var ranking = JsonSerializer.SerializeToNode(new { ranked_event_candidates = pair })!.AsObject();
        JsonObject? Cursor() => SelectedQueueDecisionLease.CreateFromPlan(plan, ranking).CandidateAt(0).ObjectiveContinuation;
        Assert.NotNull(Cursor());
        var step = plan.Steps.Last();
        var saved = step.Parameters;
        step.Parameters = [.. saved, new() { Name = control, Value = "1" }];
        Assert.Null(Cursor());
        step.Parameters = saved;
        step.TargetTileX++;
        Assert.Throws<InvalidDataException>(() => Cursor());
        step.TargetTileX--;
        ranking["ranked_event_candidates"]![0]!["parameters"]!.AsArray()
            .Add(new JsonObject { ["name"] = control, ["value"] = "1" });
        Assert.Null(Cursor());
    }

    private sealed class TransferGuardProbe(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public List<string> Checked { get; } = [];
        public Action? BeforeCheck { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/dispatch-readiness"))
            {
                Checked.Add(request.RequestUri.Query.Split('=').Last());
                BeforeCheck?.Invoke();
            }
            return base.SendAsync(request, token);
        }
    }
}
