using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope TrailFrame(int tick, int playerX, int held, params (int X, int Y)[] chunks)
    {
        var frame = ReturnPile(0, "origin");
        frame.GameTick = tick;
        frame.PlayerId.Value = "123";
        // The contact fixture has a villager standing in the middle of this walk.
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["social_interaction"]!["value"] = new JsonArray();
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["tile_x"]!["value"] = playerX;
        if (held > 0)
            player["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
                { slot_index = 7, qualified_item_id = "(O)388", quality = 0, stack = held, maximum_stack_size = 999, stack_group = "" }));
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        if (chunks.Length > 0)
            here["debris"] = HomewardGroup(0, chunks).State["current_location"].GetProperty("debris").Deserialize<JsonObject>();
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    private static ActionQueueItem StorageStop(bool craft, int slot = 7) => new()
    {
        OptionId = craft ? "executor.craft_storage_item" : "executor.place_storage",
        NormalizedCommand = new()
        {
            Parameters =
            [
                new() { Name = "target_location", Value = "Farm" },
                new() { Name = "native_storage_branch", Value = "native_object_placement_normal_chest" },
                new() { Name = "storage_role", Value = "ordinary_material" },
                new() { Name = "crafting_source", Value = "native_personal_crafting_menu" },
                new() { Name = "ingredient_rows_json", Value = JsonSerializer.Serialize(new[] { new
                {
                    required_count = 50, satisfied = true,
                    reverse_slot_consumption_plan = new[] { new { slot_index = slot, qualified_item_id = "(O)388", amount = 50 } }
                } }) }
            ]
        }
    };

    private static (SnapshotEnvelope End, EventCandidate? Choice) ReviewTrail(string scenario)
    {
        var origin = TrailFrame(100, 10, 50);
        var work = ProducingWork();
        work.NormalizedCommand.Parameters.Single(p => p.Name == "target_tile_x").Value = "10";
        var made = TrailFrame(101, 10, 50, (10, 6), (13, 6), (13, 6));
        var picked = TrailFrame(102, 10, 51, (13, 6), (13, 6));
        var first = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(origin, made, work)!;
        var take = ReviewedPickup(first);
        var craft = StorageStop(true, scenario == "wrong-slot" ? 8 : 7);
        var crafted = TrailFrame(103, 10, scenario == "wrong-cost" ? 2 : 1, (13, 6), (13, 6));
        var inventory = crafted.State["player"].Deserialize<JsonObject>()!;
        inventory["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
            { slot_index = 8, qualified_item_id = "(BC)130", quality = 0, stack = 1 }));
        crafted.State["player"] = JsonSerializer.SerializeToElement(inventory);
        crafted.StateHash = SnapshotHash.ComputeStateHash(crafted.State);
        var placed = TrailFrame(104, 10, 1, (13, 6), (13, 6));
        var end = TrailFrame(105, 5, 1, (13, 6), (13, 6), (4, 6));
        switch (scenario)
        {
            case "wrong-index": take.NormalizedCommand.Parameters.Single(p => p.Name == "debris_index").Value = "8"; break;
            case "no-progress": picked = TrailFrame(102, 10, 50, (10, 6), (13, 6), (13, 6)); break;
            case "unknown":
            case "blocked": end.State["locations"] = ManagedLastLeg(scenario).State["locations"]; break;
            case "stale":
            case "tomorrow": end.State["time"] = ReturnPile(0, scenario).State["time"]; break;
            case "quality":
            case "sinking":
            case "bad-index":
                var here = end.State["current_location"].Deserialize<JsonObject>()!;
                var group = here["debris"]!["value"]![0]!;
                if (scenario == "quality") group["item_quality"] = 2;
                if (scenario == "sinking") group["is_sinking"] = true;
                if (scenario == "bad-index") group["debris_index"] = 7;
                end.State["current_location"] = JsonSerializer.SerializeToElement(here);
                break;
            case "full":
                var bag = end.State["player"].Deserialize<JsonObject>()!;
                bag["inventory_capacity"]!["value"]!["empty_slots"] = 0;
                bag["inventory"]!["value"]!.AsArray().Last()!["stack_group"] = "incompatible";
                end.State["player"] = JsonSerializer.SerializeToElement(bag);
                break;
            case "newer": placed.GameTick = 106; break;
            case "lost": placed = TrailFrame(104, 10, 1, (12, 6), (12, 6)); break;
            case "different-player": end.PlayerId.Value = "999"; break;
            case "occupied": end.State["npcs"] = ReturnPile(0).State["npcs"]; break;
            case "broken": craft.OptionId = "executor.sell_shop_item"; break;
        }
        end.StateHash = SnapshotHash.ComputeStateHash(end.State);
        var choice = CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, made), (take, picked), (craft, crafted), (StorageStop(false), placed), (ProducingWork(), end)], "FarmHouse");
        return (end, choice);
    }

    [Theory]
    [InlineData("wrong-index")]
    [InlineData("no-progress")]
    [InlineData("wrong-slot")]
    [InlineData("wrong-cost")]
    [InlineData("newer")]
    [InlineData("lost")]
    [InlineData("different-player")]
    [InlineData("broken")]
    [InlineData("occupied")]
    [InlineData("blocked")]
    [InlineData("unknown")]
    [InlineData("tomorrow")]
    [InlineData("stale")]
    [InlineData("quality")]
    [InlineData("sinking")]
    [InlineData("bad-index")]
    [InlineData("full")]
    public void ManagedReturnTrailRejectsBrokenEvidence(string scenario) => Assert.Null(ReviewTrail(scenario).Choice);

    [Fact]
    public async Task ManagedReturnTrailRepricesOneOnRouteGroupAfterStorageAndLaterWork()
    {
        var (frame, choice) = ReviewTrail("valid");
        var row = Assert.IsType<EventCandidate>(choice);
        Assert.Equal(13, row.TileX);
        Assert.Equal(510, row.EstimatedTicks);
        Assert.Equal(frame.StateHash, row.Parameters.Single(p => p.Name == "drop_review_state").Value);
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var reviewed = await ReviewDrop(http, options, frame, row, null!, null!);
        Assert.NotNull(reviewed);
        var plan = reviewed.Value.Plan.Deserialize<SmallModelPlanEnvelope>()!;
        var queue = new ActionQueueCompiler().Compile(plan, frame);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.pickup_debris", Assert.Single(queue.Items).OptionId);
        VerifyDropBudget(frame, JsonSerializer.SerializeToNode(queue)!.AsObject(), row.EstimatedTicks);
        var step = Assert.Single(plan.Steps);
        var home = step.Parameters.Single(p => p.Name == "drop_review_home");
        home.Value = "OtherHouse";
        Assert.NotEqual("pending", new ActionQueueCompiler().Compile(plan, frame).Status);
        step.Parameters = step.Parameters.Where(p => p != home).ToArray();
        Assert.NotEqual("pending", new ActionQueueCompiler().Compile(plan, frame).Status);
    }

    [Theory]
    [InlineData("executor.clear_obstacle")]
    [InlineData("executor.harvest_tree_product")]
    [InlineData("executor.harvest_fruit_tree")]
    public void ManagedReturnTrailExcludesOldOrSidewaysChunksAndNeverCreditsThemTwice(string producer)
    {
        var work = ProducingWork(option: producer);
        work.NormalizedCommand.Parameters.Single(p => p.Name == "target_tile_x").Value = "10";
        var old = TrailFrame(100, 5, 0, (8, 6));
        var made = TrailFrame(101, 5, 0, (8, 6), (10, 7), (13, 6));
        var row = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(
            old, [(work, made)], "FarmHouse"));
        Assert.Equal(13, row.TileX);
        var take = ReviewedPickup(row);
        var collected = TrailFrame(102, 12, 1, (8, 6), (10, 7));
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(old, [(work, made), (take, collected)], "FarmHouse"));
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(old, [(work, made)], "NotHome"));
    }

    [Theory]
    [InlineData(9, true)]  // 3 tiles, then 8 to the same door, instead of 9 directly.
    [InlineData(12, true)] // 6 tiles cost the full local allowance.
    [InlineData(13, false)] // 7 tiles plus pickup exceed it.
    [InlineData(8, false)] // No improvement in the remaining walk.
    [InlineData(6, false)] // Backwards.
    public void ManagedReturnTrailRechecksLocalProgressAfterAnEarlyStop(int x, bool eligible)
    {
        var work = ProducingWork();
        work.NormalizedCommand.Parameters.Single(p => p.Name == "target_tile_x").Value = "10";
        var origin = TrailFrame(100, 5, 0);
        var made = TrailFrame(101, 5, 0, (9, 6), (x, 7));
        var first = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(
            origin, [(work, made)], "FarmHouse"));
        Assert.Equal((9, 6), (first.TileX!.Value, first.TileY!.Value));

        var stopped = TrailFrame(102, 7, 1, (x, 7));
        var take = ReviewedPickup(first);
        var next = CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(
            origin, [(work, made), (take, stopped)], "FarmHouse");
        if (!eligible)
        {
            Assert.Null(next);
            return;
        }

        Assert.NotNull(next);
        Assert.Equal((x, 7), (next.TileX!.Value, next.TileY!.Value));
        Assert.Equal(stopped.StateHash, next.Parameters.Single(p => p.Name == "drop_review_state").Value);
        Assert.Equal(60 * (x - 7 + 1) + 30, next.EstimatedTicks);
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, made), (take, stopped), (ReviewedPickup(next), TrailFrame(103, 8, 2))], "FarmHouse"));
    }

    [Fact]
    public void ManagedReturnTrailPrefersDirectChunkOverShorterLocalDetour()
    {
        var work = ProducingWork();
        work.NormalizedCommand.Parameters.Single(p => p.Name == "target_tile_x").Value = "10";
        var origin = TrailFrame(100, 5, 0);
        var made = TrailFrame(101, 5, 0, (9, 7), (13, 6));
        var next = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(
            origin, [(work, made)], "FarmHouse"));
        Assert.Equal((13, 6), (next.TileX!.Value, next.TileY!.Value));
    }

    [Fact]
    public void ManagedReturnTrailReobservesAfterEarlyAttractionEvenWhenTheFirstGroupIsGone()
    {
        var work = ProducingWork();
        work.NormalizedCommand.Parameters.Single(p => p.Name == "target_tile_x").Value = "10";
        var origin = TrailFrame(100, 5, 0);
        var produced = TrailFrame(101, 5, 0, (13, 6), (14, 6));
        var here = produced.State["current_location"].Deserialize<JsonObject>()!;
        var groups = here["debris"]!["value"]!.AsArray();
        groups[0]!["chunk_count"] = 1;
        groups[0]!["chunks"]!.AsArray().RemoveAt(1);
        var second = groups[0]!.DeepClone();
        second["debris_index"] = 1;
        second["chunks"]![0]!["tile_x"] = 14;
        groups.Add(second);
        produced.State["current_location"] = JsonSerializer.SerializeToElement(here);
        produced.StateHash = SnapshotHash.ComputeStateHash(produced.State);

        var first = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(
            origin, [(work, produced)], "FarmHouse"));
        Assert.Equal(13, first.TileX);
        var pickup = ReviewedPickup(first);
        var stop = TrailFrame(102, 11, 1, (14, 6));
        var next = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(
            origin, [(work, produced), (pickup, stop)], "FarmHouse"));
        Assert.Equal(14, next.TileX);
        Assert.Equal("0", next.Parameters.Single(p => p.Name == "debris_index").Value);
        Assert.Equal(stop.StateHash, next.Parameters.Single(p => p.Name == "drop_review_state").Value);
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, produced), (pickup, stop), (ReviewedPickup(next), TrailFrame(103, 12, 2))], "FarmHouse"));
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, produced), (pickup, TrailFrame(102, 11, 2))], "FarmHouse"));
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(origin,
            [(work, produced), (pickup, TrailFrame(102, 11, 1, (15, 6)))], "FarmHouse"));
    }
}
