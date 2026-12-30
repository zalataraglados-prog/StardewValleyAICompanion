using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ReturnPile(int collected, string scenario = "normal")
    {
        var frame = ManagedLastLeg(scenario is "blocked" or "unknown" or "menu" or "late" ? scenario : "none");
        frame.GameTick = scenario == "origin" ? 99 : 100 + collected;
        var time = frame.State["time"].Deserialize<JsonObject>()!;
        time["total_days"] = JsonSerializer.SerializeToNode(new { status = "available", value = scenario == "tomorrow" ? 2 : 1 });
        if (scenario == "stale") time["total_days"]!["status"] = "stale";
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["tile_x"]!["value"] = 5 + collected;
        player["tile_y"]!["value"] = 6;
        if (scenario == "elsewhere") player["location_id"]!["value"] = "Town";
        if (scenario == "full") player["inventory_capacity"]!["value"]!["empty_slots"] = 0;
        if (scenario == "behind") player["tile_x"]!["value"] = 10;
        if ((collected > 0 || scenario == "full") && scenario != "lost")
            player["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
            {
                slot_index = 7, qualified_item_id = "(O)388", quality = 0,
                stack = scenario == "full" ? 998 + collected : scenario == "extra" ? collected + 1 : collected,
                maximum_stack_size = 999, stack_group = ""
            }));
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        var chunks = new JsonArray();
        var template = DropFrame().State["current_location"].GetProperty("debris").GetProperty("value")[0].Deserialize<JsonObject>()!;
        foreach (var x in new[] { 8, 7, 9 }.Skip(scenario == "origin" ? 3 : collected))
        {
            var drop = template.DeepClone();
            drop["debris_index"] = chunks.Count + (scenario == "bad-index" ? 1 : 0);
            drop["chunks"]![0]!["tile_x"] = scenario == "moved" ? 10 : x;
            if (scenario == "quality") drop["item_quality"] = 2;
            if (scenario == "sunk") drop["is_sinking"] = true;
            if (scenario == "other") drop["qualified_item_id"] = "(O)390";
            chunks.Add(drop);
        }
        here["debris"]!["value"] = chunks;
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    private static ActionQueueItem ReviewedPickup(EventCandidate drop) =>
        new() { OptionId = "executor.pickup_debris", NormalizedCommand = new() { Parameters = drop.Parameters } };

    [Theory]
    [InlineData("normal")]
    [InlineData("quality")]
    [InlineData("other")]
    [InlineData("bad-index")]
    [InlineData("moved")]
    [InlineData("sunk")]
    [InlineData("behind")]
    [InlineData("stale")]
    [InlineData("blocked")]
    [InlineData("unknown")]
    [InlineData("tomorrow")]
    [InlineData("elsewhere")]
    [InlineData("extra")]
    [InlineData("lost")]
    [InlineData("full")]
    public void ManagedHomewardDropsRequireAConservedShrinkingPileAndLiveGroup(string scenario)
    {
        var produced = ReturnPile(0, scenario == "full" ? "full" : "normal");
        var work = ProducingWork();
        var first = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(DropFrame("empty"), produced, work)!;
        var pickup = ReviewedPickup(first);
        var after = ReturnPile(1, scenario);
        EventCandidate? Review() => CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(
            ReturnPile(0, "origin"), produced, work, produced, pickup, after, "FarmHouse");
        if (scenario != "normal")
        {
            Assert.Null(Review());
            return;
        }
        var next = Assert.IsType<EventCandidate>(Review());
        Assert.Equal(after.StateHash, next.Parameters.Single(p => p.Name == "drop_review_state").Value);
        Assert.NotEqual(first.CandidateId, next.CandidateId);
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(
            produced, produced, work, produced, pickup, after, "FarmHouse"));
        var noGain = ReturnPile(0);
        noGain.GameTick++;
        var player = noGain.State["player"].Deserialize<JsonObject>()!;
        player["tile_x"]!["value"] = 6;
        noGain.State["player"] = JsonSerializer.SerializeToElement(player);
        noGain.StateHash = SnapshotHash.ComputeStateHash(noGain.State);
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(
            ReturnPile(0, "origin"), produced, work, produced, pickup, noGain, "FarmHouse"));
        var done = ReturnPile(3);
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(
            ReturnPile(0, "origin"), produced, work, after, ReviewedPickup(next), done, "FarmHouse"));
        Assert.Null(CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(
            ReturnPile(0, "origin"), produced, work, produced, pickup, after, "OtherHouse"));
        pickup.NormalizedCommand.Parameters.Single(p => p.Name == "debris_index").Value = "12";
        Assert.Null(Review());
        pickup.NormalizedCommand.Parameters = [];
        Assert.Null(Review());
    }

    private static SnapshotEnvelope HomewardGroup(int collected, params (int X, int Y)[] tiles)
    {
        var frame = ReturnPile(collected);
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        var rows = here["debris"]!["value"]!.AsArray();
        var group = rows[0]!.DeepClone();
        group["debris_type"] = "RESOURCE";
        group["chunks"] = JsonSerializer.SerializeToNode(tiles.Select(t => new { tile_x = t.X, tile_y = t.Y }));
        group["chunk_count"] = tiles.Length;
        here["debris"]!["value"] = new JsonArray(group);
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagedHomewardDropsEvaluateEveryChunkBeforeChoosingTheNearest(bool reverse)
    {
        var origin = ReturnPile(0, "origin");
        var work = ProducingWork();
        (int, int)[] remaining = reverse ? [(8, 6), (6, 7)] : [(6, 7), (8, 6)];
        var produced = HomewardGroup(0, [(6, 6), .. remaining]);
        var first = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(origin, produced, work)!;
        Assert.Equal((6, 6), (first.TileX!.Value, first.TileY!.Value));
        var after = HomewardGroup(1, remaining);
        var next = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(
            origin, produced, work, produced, ReviewedPickup(first), after, "FarmHouse"));
        Assert.Equal((8, 6), (next.TileX!.Value, next.TileY!.Value));
        Assert.Equal(2, next.Quantity);
        Assert.Equal(after.StateHash, next.Parameters.Single(p => p.Name == "drop_review_state").Value);
    }

    [Theory]
    [InlineData("executor.clear_obstacle")]
    [InlineData("executor.harvest_tree_product")]
    [InlineData("executor.harvest_fruit_tree")]
    public void ManagedHomewardDropsRebindSurvivingChunksWithoutRepeatingTheOldQuote(string option)
    {
        static SnapshotEnvelope Group(int collected) =>
            HomewardGroup(collected, Enumerable.Range(7 + collected, 3 - collected).Select(x => (x, 6)).ToArray());
        var origin = ReturnPile(0, "origin");
        var work = ProducingWork(option: option);
        var produced = Group(0);
        var before = produced;
        var choice = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(origin, produced, work)!;
        for (int collected = 1; collected <= 3; collected++)
        {
            Assert.Equal(4 - collected, choice.Quantity);
            Assert.Equal(6 + collected, choice.TileX);
            var after = collected == 3 ? ReturnPile(3) : Group(collected);
            var next = CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(
                origin, produced, work, before, ReviewedPickup(choice), after, "FarmHouse");
            if (collected == 3) Assert.Null(next);
            else choice = Assert.IsType<EventCandidate>(next);
            before = after;
        }
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("ready", false)]
    [InlineData("menu", false)]
    [InlineData("late", false)]
    public async Task ManagedHomewardDropsOnlyReopenAnEmptySafeLastLeg(string scenario, bool expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = scenario == "ready" ? ManagedLastLeg("ready") : ReturnPile(1, scenario);
        var produced = ReturnPile(0);
        var work = ProducingWork();
        var pickup = ReviewedPickup(CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(DropFrame("empty"), produced, work)!);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var called = false;
        EventCandidate? Review(bool empty)
        {
            if (!empty) return null;
            called = true;
            return CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(ReturnPile(0, "origin"), produced, work, produced, pickup, frame, "FarmHouse");
        }
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
            method.Invoke(null, [http, options, frame, CloseStep(CropTeacherRunStageKinds.RouteHome),
                Array.Empty<JsonObject>(), true, (Func<bool, EventCandidate?>)Review, true])!;
        Assert.Equal(expected, called);
        if (expected)
        {
            var (_, ranking, lease) = result!.Value;
            Assert.Null(ranking["deferred_candidate_id"]);
            Assert.Equal("executor.pickup_debris", Assert.Single(lease.Candidates).OptionId);
        }
        else if (scenario == "ready")
            Assert.Equal("foraging.chop_wild_tree", Assert.Single(result!.Value.Lease.Candidates).OptionId);
        else Assert.Null(result);
    }
}
