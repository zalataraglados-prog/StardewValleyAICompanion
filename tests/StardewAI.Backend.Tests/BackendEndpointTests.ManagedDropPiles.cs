using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope PileFrame(int held, params (int X, int Quantity)[] piles)
    {
        var frame = DropFrame();
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        if (held > 0)
            player["inventory"]!["value"]!.AsArray().Add(new JsonObject
            {
                ["qualified_item_id"] = "(O)388", ["quality"] = 0, ["stack"] = held, ["slot_index"] = 2
            });
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        var list = here["debris"]!["value"]!.AsArray();
        var sample = list[0]!;
        list.Clear();
        foreach (var (x, quantity) in piles)
        {
            var item = sample.DeepClone();
            item["debris_index"] = list.Count;
            item["debris_type"] = "RESOURCE";
            item["chunk_count"] = quantity;
            item["chunks"] = JsonSerializer.SerializeToNode(Enumerable.Range(0, quantity)
                .Select(_ => new { tile_x = x, tile_y = 6 }));
            list.Add(item);
        }
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    private static SnapshotEnvelope SplitPile(int first, int second, params int[] blocked)
    {
        var frame = PileFrame(1, (first, 3));
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        here["debris"]!["value"]![0]!["chunks"] = JsonSerializer.SerializeToNode(
            new[] { first, second, second }.Select((x, i) => new { chunk_index = i, tile_x = x, tile_y = 6 }));
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
            blocked.Select(x => new { tile_x = x, tile_y = 6, collision_blocked = true }));
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("collision")]
    [InlineData("old_tile")]
    [InlineData("too_far")]
    public void ManagedDropPilesRefreshTheExactReachableChunk(string reason)
    {
        var before = reason == "old_tile" ? PileFrame(1, (5, 1)) : PileFrame(1);
        var frame = reason switch
        {
            "old_tile" => SplitPile(5, 7),
            "too_far" => SplitPile(20, 7),
            _ => SplitPile(8, 7, 8)
        };
        var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(before, frame, ProducingWork());
        Assert.NotNull(drop);
        Assert.Equal(7, drop.TileX);
        Assert.Equal(3, drop.Quantity);

        EventCandidate[] Refresh(string key, string value) => Assert.Single(
            new CandidateOptionAvailabilityEvaluator().Evaluate(frame, new[]
            {
                new OptionAvailabilityCandidate
                {
                    OptionId = "executor.pickup_debris",
                    Parameters = drop.Parameters.Select(p => p.Name == key
                        ? new StardewAI.Contracts.Execution.SmallModelActionParameter { Name = key, Value = value }
                        : p).ToArray()
                }
            }, includeExecutorCalibrationOptions: true).Options).EventCandidates;

        var refreshed = Assert.Single(Refresh("debris_index", "0"));
        Assert.Equal(drop.CandidateId, refreshed.CandidateId);
        Assert.Equal(drop.EstimatedTicks, refreshed.EstimatedTicks);
        Assert.Empty(Refresh("debris_index", "1"));
        Assert.Empty(Refresh("target_tile_x", "9"));
        Assert.Empty(Refresh("item_quality", "2"));
        Assert.Empty(Refresh("qualified_item_id", "(O)390"));
        Assert.Empty(Refresh(CandidateOptionAvailabilityEvaluator.DropReviewState, before.StateHash));
        if (reason == "collision") Assert.Empty(Refresh("target_tile_x", "8"));
    }

    [Fact]
    public void ManagedDropPilesRejectGroupsWithNoReachableChunk()
    {
        Assert.Null(CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(
            PileFrame(1), SplitPile(8, 7, 8, 7), ProducingWork()));
    }

    [Theory]
    [InlineData("executor.clear_obstacle")]
    [InlineData("executor.harvest_tree_product")]
    [InlineData("executor.harvest_fruit_tree")]
    public void ManagedDropPilesSelectFreshTileEvenWithOldMaterialElsewhere(string work)
    {
        var old = PileFrame(1, (20, 3), (5, 1));
        var after = PileFrame(1, (5, 1), (20, 3), (7, 2));
        var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(old, after, ProducingWork(option: work));
        Assert.NotNull(drop);
        Assert.Equal(7, drop.TileX);
        Assert.Equal("1", drop.Parameters.Single(p => p.Name == "inventory_item_total_before").Value);
    }

    [Fact]
    public void ManagedDropPilesAllowSimultaneousCollectionAndFreshOutput()
    {
        var old = PileFrame(1, (5, 3), (20, 2));
        var after = PileFrame(4, (20, 2), (7, 3));
        var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(old, after, ProducingWork());
        Assert.NotNull(drop);
        Assert.Equal(7, drop.TileX);
        Assert.Equal("4", drop.Parameters.Single(p => p.Name == "inventory_item_total_before").Value);
    }

    [Theory]
    [InlineData("object_stack")]
    [InlineData("truncated_chunks")]
    [InlineData("unknown_quality")]
    [InlineData("other_inventory_quality")]
    public void ManagedDropPilesRejectUnprovenGains(string scenario)
    {
        var old = PileFrame(1, (5, 1));
        var after = PileFrame(3, (7, 1));
        var here = old.State["current_location"].Deserialize<JsonObject>()!;
        var row = here["debris"]!["value"]![0]!.AsObject();
        switch (scenario)
        {
            case "object_stack":
                row["debris_type"] = "OBJECT";
                row["item"]!["stack"] = 3;
                break;
            case "truncated_chunks": row["chunk_count"] = 2; break;
            case "unknown_quality": row.Remove("item_quality"); break;
            case "other_inventory_quality":
                var player = after.State["player"].Deserialize<JsonObject>()!;
                player["inventory"]!["value"]!.AsArray().Last()!["quality"] = 2;
                after.State["player"] = JsonSerializer.SerializeToElement(player);
                after.StateHash = SnapshotHash.ComputeStateHash(after.State);
                break;
        }
        old.State["current_location"] = JsonSerializer.SerializeToElement(here);
        old.StateHash = SnapshotHash.ComputeStateHash(old.State);
        Assert.Null(CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(old, after, ProducingWork()));
    }

    [Fact]
    public void ManagedDropPilesDoNotChaseReindexedShiftedOrAlreadyAbsorbedResources()
    {
        var old = PileFrame(1, (5, 3), (20, 2));
        foreach (var after in new[]
        {
            PileFrame(1, (20, 2), (5, 3)), PileFrame(1, (7, 3), (20, 2)),
            PileFrame(1, (6, 1), (7, 2), (20, 2)), PileFrame(3, (7, 1), (20, 2)),
            PileFrame(4, (5, 3), (20, 2)), PileFrame(1, (5, 3), (20, 2), (21, 5)),
            PileFrame(1, (7, 3), (20, 2), (21, 5))
        })
            Assert.Null(CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(old, after, ProducingWork()));
    }
}
