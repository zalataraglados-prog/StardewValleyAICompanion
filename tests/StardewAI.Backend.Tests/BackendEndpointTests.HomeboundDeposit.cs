using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("larger", true)]
    [InlineData("same", false)]
    [InlineData("less", false)]
    [InlineData("quality", false)]
    [InlineData("other_chest", false)]
    [InlineData("protected", false)]
    [InlineData("moved_away", false)]
    [InlineData("stale", false)]
    [InlineData("unverified", false)]
    [InlineData("unrelated", false)]
    [InlineData("wrong_candidate", false)]
    [InlineData("wrong_frame", false)]
    [InlineData("late", false)]
    public async Task HomeboundDepositReconsidersOneGrowingStackAtItsStand(string change, bool allowed)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var client = app.CreateClient();
        var options = JointStockOptions(client);
        options.RequireNativeSaveBoundary = true;
        var ingress = new NativeSaveIngressRecovery();
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildNativeSaveBoundaryQueueAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<JsonObject> Next(SnapshotEnvelope frame, bool depart = false)
        {
            app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
            var node = JsonSerializer.SerializeToNode(frame)!.AsObject();
            var day = QueueReplanFilter.SnapshotDayKey(node);
            ingress.Refresh(day, "Farm");
            var (_, _, queue, ranking) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)
                method.Invoke(null, [client, options, frame.StateHash, ingress, node, null, null])!;
            if (depart) ranking["global_primary_budget_recovery"] =
                new JsonObject { ["reason"] = NativeSaveIngressRecovery.NoWorkReason };
            ingress.Observe(day, ranking, queue, depart ? node : null);
            return queue;
        }

        var source = FullBagOnReturn(JointDailyCalendarIntegrationTests.Arrival(1440, false), "ready");
        await Next(source, depart: true);
        var items = (await Next(source))["items"]!.AsArray();
        Assert.Equal(new[] { "executor.move_to_tile", "executor.transfer_material" },
            items.Select(item => (string?)item!["option_id"]));
        var id = EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(items[1]!.AsObject());
        static string Param(JsonNode item, string name) => (string)item["normalized_command"]!["parameters"]!
            .AsArray().Single(p => (string?)p!["name"] == name)!["value"]!;
        Assert.Equal("40", Param(items[1]!, "quantity"));

        var arrived = FullBagOnReturn(JointDailyCalendarIntegrationTests.Arrival(change == "late" ? 2500 : 1450, false), change switch
        {
            "other_chest" => "near_locked", "protected" or "late" => change, _ => "ready"
        });
        var player = arrived.State["player"].Deserialize<JsonObject>()!;
        var farm = arrived.State["farm"].Deserialize<JsonObject>()!;
        foreach (var axis in new[] { "x", "y" })
            if (change != "moved_away")
                player["tile_" + axis]!["value"] = int.Parse(Param(items[1]!, "stand_tile_" + axis));
        var slots = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!;
        foreach (var slot in new[] { slots[0]!, player["inventory"]!["value"]![0]! })
        {
            slot["stack"] = change switch { "same" => 40, "less" => 37, _ => 46 };
            if (change == "quality") slot["quality"] = 1;
        }
        arrived.State["player"] = JsonSerializer.SerializeToElement(player);
        arrived.State["farm"] = JsonSerializer.SerializeToElement(farm);
        arrived.StateHash = SnapshotHash.ComputeStateHash(arrived.State);
        var after = change == "wrong_frame" ? "unrelated" : arrived.StateHash;
        const string move = "executor.move_to_tile";
        var receipt = JsonSerializer.SerializeToNode(new
        {
            source_state_hash = source.StateHash, after_state_hash = after, selected_candidate_id = id,
            selected_queue_decision_complete = false, selected_candidate_completed = false, queue_progress_verified = true,
            status = "applied", option_id = move, primitive_verification_status = "verified", after_snapshot_fresh = true,
            step_results = new[] { new
            {
                option_id = move, status = "applied", primitive_verification_status = change == "unverified" ? "blocked" : "verified",
                after_snapshot_fresh = change != "stale", effective_selected_candidate_id = change == "wrong_candidate" ? "other" : id,
                before_state_hash = source.StateHash, after_state_hash = after, selected_queue_candidate_completed = false,
                selected_queue_redecision_required = true, selected_queue_lock_preserved = true, queue_replan_source_state_hash = after,
                queue_replan_stop_reason = change == "unrelated" ? "other" : "selected_transfer_could_not_rebind"
            }}
        })!.AsObject();
        ingress.ObserveLocalWork(receipt);
        var next = Assert.Single((await Next(arrived))["items"]!.AsArray())!;
        Assert.Equal(allowed ? "executor.transfer_material" : "executor.traverse_connector", (string?)next["option_id"]);
        if (allowed)
        {
            Assert.Equal("46", Param(next, "quantity"));
            Assert.Equal("46", Param(next, "expected_source_stack"));
            Assert.Equal(arrived.StateHash, (string?)next["normalized_command"]!["state_hash"]);
            Assert.NotEqual(id, EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(next.AsObject()));
        }
        Assert.Equal("executor.traverse_connector", (string?)(await Next(arrived))["items"]![0]!["option_id"]);
    }
}
