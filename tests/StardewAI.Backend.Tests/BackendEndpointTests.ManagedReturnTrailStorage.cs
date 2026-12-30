using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope StorageTrailFrame(int tick, int held, bool chest, params int[] columns)
    {
        var frame = TrailFrame(tick, 10, held, columns.Select(x => (x, 6)).ToArray());
        if (chest)
        {
            var player = frame.State["player"].Deserialize<JsonObject>()!;
            player["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
                { slot_index = 8, qualified_item_id = "(BC)130", quality = 0, stack = 1 }));
            frame.State["player"] = JsonSerializer.SerializeToElement(player);
            frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        }
        return frame;
    }

    private static ActionQueueItem StorageTrailWork()
    {
        var work = ProducingWork();
        work.NormalizedCommand.Parameters.Single(p => p.Name == "target_tile_x").Value = "10";
        return work;
    }

    [Theory]
    [InlineData("(O)92", 0, true)]
    [InlineData("(O)92", 1, false)]
    [InlineData("(O)390", 0, false)]
    public void ManagedReturnTrailKeepsASeparateProductOnlyWhenItsOwnBalanceMatches(
        string received, int quality, bool eligible)
    {
        var work = StorageTrailWork();
        work.NormalizedCommand.Parameters.Single(p => p.Name == "tree_chop_guaranteed_minimum_outputs_json").Value =
            JsonSerializer.Serialize(new[]
            {
                new { qualifiedItemId = "(O)388", quality = 0, quantityMin = 1 },
                new { qualifiedItemId = "(O)92", quality = 0, quantityMin = 1 }
            });
        var made = StorageTrailFrame(101, 52, false, 13);
        var here = made.State["current_location"].Deserialize<JsonObject>()!;
        var sap = here["debris"]!["value"]![0]!.DeepClone();
        sap["debris_index"] = 1;
        sap["item_id"] = "(O)92";
        sap["qualified_item_id"] = "(O)92";
        sap["item"]!["qualified_item_id"] = "(O)92";
        sap["chunks"]![0]!["tile_x"] = 10;
        here["debris"]!["value"]!.AsArray().Add(sap);
        made.State["current_location"] = JsonSerializer.SerializeToElement(here);
        made.StateHash = SnapshotHash.ComputeStateHash(made.State);

        var after = StorageTrailFrame(102, 2, true, 13);
        var player = after.State["player"].Deserialize<JsonObject>()!;
        player["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
            { slot_index = 9, qualified_item_id = received, quality, stack = 1 }));
        after.State["player"] = JsonSerializer.SerializeToElement(player);
        after.StateHash = SnapshotHash.ComputeStateHash(after.State);

        var choice = CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(TrailFrame(100, 10, 52),
            [(work, made), (StorageStop(true), after)], "FarmHouse");
        if (eligible) Assert.Equal("(O)388", choice?.QualifiedItemId);
        else Assert.Null(choice);
    }

    [Fact]
    public void ManagedReturnTrailRebindsACompressedGroupAfterCraftAndPartialAttractionDuringPlacement()
    {
        var origin = TrailFrame(100, 10, 52);
        var work = StorageTrailWork();
        var produced = StorageTrailFrame(101, 52, false, 10);
        var here = produced.State["current_location"].Deserialize<JsonObject>()!;
        var group = HomewardGroup(0, (13, 6), (13, 6)).State["current_location"]
            .GetProperty("debris").GetProperty("value")[0].Deserialize<JsonObject>()!;
        group["debris_index"] = 1;
        here["debris"]!["value"]!.AsArray().Add(group);
        produced.State["current_location"] = JsonSerializer.SerializeToElement(here);
        produced.StateHash = SnapshotHash.ComputeStateHash(produced.State);

        var craft = StorageStop(true);
        var crafted = StorageTrailFrame(102, 3, true, 13, 13);
        var placed = StorageTrailFrame(103, 4, false, 13);
        var first = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, produced), (craft, crafted)], "FarmHouse"));
        Assert.Equal(13, first.TileX);
        Assert.Equal("0", first.Parameters.Single(p => p.Name == "debris_index").Value);
        var next = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, produced), (craft, crafted), (StorageStop(false), placed)], "FarmHouse"));
        Assert.Equal(13, next.TileX);
        Assert.Equal("4", next.Parameters.Single(p => p.Name == "inventory_item_total_before").Value);
        Assert.Equal(placed.StateHash, next.Parameters.Single(p => p.Name == "drop_review_state").Value);
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, produced), (craft, crafted), (StorageStop(false), placed),
                (ReviewedPickup(next), TrailFrame(104, 13, 5))], "FarmHouse"));
    }

    [Theory]
    [InlineData(true, 3)] // Spend fifty, absorb one.
    [InlineData(false, 53)] // No recipe when placing.
    public void ManagedReturnTrailPreservesPartialStorageRemainders(bool craft, int held)
    {
        var work = StorageTrailWork();
        var before = StorageTrailFrame(101, 52, !craft, 12, 12, 12, 13);
        var after = StorageTrailFrame(102, held, craft, 12, 12, 13);
        var choice = CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(TrailFrame(100, 10, 52),
            [(work, before), (StorageStop(craft), after)], "FarmHouse");
        Assert.NotNull(choice);
        Assert.Equal(12, choice.TileX);
    }

    [Theory]
    [InlineData(2, 12, 12, 13)] // Loss without absorption.
    [InlineData(4, 12, 12, 13)] // Gain exceeds the missing chunks.
    [InlineData(1, 12, 12, 12, 13, 13)] // Extra expense with new ground units.
    [InlineData(3, 12, 13, 14)] // New tile.
    [InlineData(3, 12, 13, 13)] // An existing tile grew.
    [InlineData(2, 12, 12, 13, 13)] // Same totals and tile set, different distribution.
    [InlineData(6)] // Nothing left.
    public void ManagedReturnTrailRejectsUnprovenStorageBalances(int held, params int[] remaining)
    {
        var work = StorageTrailWork();
        var produced = StorageTrailFrame(101, 52, false, 12, 12, 12, 13);
        var after = StorageTrailFrame(102, held, true, remaining);
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(TrailFrame(100, 10, 52),
            [(work, produced), (StorageStop(true), after)], "FarmHouse"));
    }
}
