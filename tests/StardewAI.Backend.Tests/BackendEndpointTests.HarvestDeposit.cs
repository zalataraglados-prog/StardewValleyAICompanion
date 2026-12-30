using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Tests;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope FullBagOnReturn(SnapshotEnvelope frame, string state)
    {
        var bag = MaterialTransferTestFixture.DepositSnapshot(state);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        foreach (var item in bag.State["player"].EnumerateObject())
            player[item.Name] = item.Value.Deserialize<JsonNode>();
        if (state != "beside") player["tile_x"]!["value"] = 1;
        if (state == "unknown") player.Remove("inventory_capacity");
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.State["farm"] = bag.State["farm"];
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("ready", true)]
    [InlineData("beside", true)]
    [InlineData("near_locked", true)]
    [InlineData("locked", false)]
    [InlineData("protected", false)]
    [InlineData("food", false)]
    [InlineData("unknown", false)]
    [InlineData("space", false)]
    [InlineData("changed", false)]
    [InlineData("late", false)]
    [InlineData("explicit", false)]
    [InlineData("menu", false)]
    public async Task ManagedHarvestCapacityQuotesOnlyAnEligibleWholeStack(string state, bool deposit)
    {
        var frame = FullBagOnReturn(ManagedLastLeg(state is "late" or "menu" ? state : "none"), state);
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var client = app.CreateClient();
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var opt = JointStockOptions(client);
        opt.RequireNativeSaveBoundary = true;
        opt.RequireStructuredPolicy = state == "explicit";
        var folder = Directory.CreateTempSubdirectory("harvest-deposit-");
        try
        {
            opt.Root = folder.FullName;
            Directory.CreateDirectory(opt.SnapshotDir);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("TryBuildStageOneCollectionTeacherQueueAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            var input = JsonSerializer.SerializeToNode(frame)!.AsObject();
            var task = (Task)method.Invoke(null, [client, opt, 1, input.ToJsonString(), input, frame.StateHash,
                true, true, false, null, null])!;
            await task;
            var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            var queue = (JsonObject?)result.GetType().GetProperty("Queue")!.GetValue(result);
            if (!deposit)
            {
                Assert.Null(queue);
                return;
            }

            Assert.NotNull(queue);
            var ranking = (JsonObject)result.GetType().GetProperty("Ranking")!.GetValue(result)!;
            var original = ranking["unscoped_ranked_event_candidates"]!.AsArray();
            Assert.Contains(original, row => (string?)row!["kind"] == "social_talk_current");
            Assert.Single(ranking["ranked_event_candidates"]!.AsArray());
            var transfer = Assert.Single(SelectedQueueDecisionLease.Create(queue, ranking).Candidates);
            Assert.Equal("inventory.transfer_item", transfer.OptionId);
            var items = queue["items"]!.AsArray();
            Assert.Equal(state == "beside" ? new[] { "executor.transfer_material" }
                : new[] { "executor.move_to_tile", "executor.transfer_material" },
                items.Select(i => (string)i!["option_id"]!));
            var args = items.Last()!["normalized_command"]!["parameters"]!.AsArray();
            string Value(string field) => (string)args.Single(p => (string?)p!["name"] == field)!["value"]!;
            Assert.Equal("40", Value("quantity"));
            Assert.Equal(Value("expected_source_stack"), Value("quantity"));
            Assert.Equal("player:1", Value("source_node_id"));
            Assert.Equal(state == "near_locked" ? "chest:Farm:8,5" : "chest:Farm:4,5", Value("destination_node_id"));
        }
        finally { folder.Delete(recursive: true); }
    }
}
