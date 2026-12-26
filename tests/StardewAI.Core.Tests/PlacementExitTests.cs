using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Tests;

public sealed class PlacementExitTests
{
    [Fact]
    public void CookoutKitBlocksAtCompilationAndOnFreshDispatchOnlyWhenItTakesTheLastExit()
    {
        var source = CookoutKitPlacementMainlineTests.Snapshot(2, true);
        var open = AtStand(source, 11, 10, (11, 9), (11, 11));
        var closed = AtStand(source, 11, 10, (11, 9), (11, 11), (10, 10));
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(CookoutKitPlacementMainlineTests.Request(open), open);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, new(), open.StateHash, open).Ready);

        var blocked = compiler.Compile(CookoutKitPlacementMainlineTests.Request(closed), closed);
        Assert.Equal("blocked", blocked.Status);
        Assert.Contains("place_cookout_kit_would_seal_stand", Assert.Single(blocked.Items).BlockingReasons);
        CheckDispatch(queue, closed, true);
    }

    [Fact]
    public void DispatchChecksTheActualSideEvenWhenTheQuotedStandRemainsOpen()
    {
        var source = CookoutKitPlacementMainlineTests.Snapshot(2, true);
        var queue = new ActionQueueCompiler().Compile(CookoutKitPlacementMainlineTests.Request(source), source);
        CheckDispatch(queue, AtStand(source, 12, 9, (11, 9), (13, 9), (12, 8)), true);
    }

    internal static SnapshotEnvelope AtStand(SnapshotEnvelope source, int x, int y, params (int X, int Y)[] walls)
    {
        var fresh = JsonSerializer.Deserialize<SnapshotEnvelope>(JsonSerializer.Serialize(source))!;
        var state = JsonSerializer.SerializeToNode(fresh.State)!;
        state["player"]!["tile_x"] = JsonSerializer.SerializeToNode(new { value = x, status = "available" });
        state["player"]!["tile_y"] = JsonSerializer.SerializeToNode(new { value = y, status = "available" });
        state["locations"]!["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
            walls.Select(t => new { tile_x = t.X, tile_y = t.Y, collision_blocked = true }));
        fresh.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        fresh.StateHash = SnapshotHash.ComputeStateHash(fresh.State);
        return fresh;
    }

    internal static void CheckDispatch(ActionQueueEnvelope queue, SnapshotEnvelope fresh, bool seals,
        StrategyCommitmentLedger? ledger = null)
    {
        var item = Assert.Single(queue.Items.Where(row => row.OptionId.StartsWith("executor.place_")));
        Assert.True(ActionQueueDispatchReadinessService.RequiresMaterialGuard(item.OptionId, null));
        var check = new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger ?? new(), fresh.StateHash, fresh);
        var reason = item.OptionId["executor.".Length..] + "_would_seal_stand";
        if (seals)
        {
            Assert.False(check.Ready);
            Assert.Contains(reason, check.BlockingReasons);
        }
        else
        {
            // A changed snapshot may independently invalidate the slot binding.
            Assert.DoesNotContain(reason, check.BlockingReasons);
        }
    }
}
