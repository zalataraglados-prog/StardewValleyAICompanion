using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope DepartureFrame(int tick, int x, int stack, params (int, int)[] chunks)
    {
        var frame = TrailFrame(tick, x, stack, chunks);
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        var edges = locations["route_graph"]!["value"]!["edges"]!.AsArray();
        edges[0]!["target_location"] = "Intermediate";
        locations["route_connectors"]!["value"]!["connectors"]![0]!["target_location"] = "Intermediate";
        edges.Add(JsonSerializer.SerializeToNode(new { kind = "warp", from_location = "Intermediate", from_x = 5,
            from_y = 9, target_location = "FarmHouse", target_x = 3, target_y = 9, resolved = true }));
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        if (stack > 0)
        {
            var player = frame.State["player"].Deserialize<JsonObject>()!;
            player["inventory_capacity"]!["value"] = new JsonObject { ["empty_slots"] = 0, ["has_empty_slot"] = false };
            frame.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(64, false)]
    [InlineData(64, true)]
    public async Task ManagedDepartureDropsSelectOneRepricedPickupWithoutCreditingTheConnector(int stack, bool compareGateWork)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var origin = DepartureFrame(100, 5, stack);
        var made = DepartureFrame(101, 5, stack, (8, 6), (10, 7));
        var work = ProducingWork();
        Assert.False(ActionQueueCompiler.HasDirectHomeRoute(made, "FarmHouse"));
        var first = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.BeforeHomeDepartureDrop(
            origin, [(work, made)], "FarmHouse"));
        Assert.Equal(8, first.TileX);
        app.Services.GetRequiredService<StateStore>().Snapshots[made.StateHash] = made;
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?> Review(string stage, bool returning = false) =>
            (Task<(JsonObject, JsonObject, SelectedQueueDecisionLease)?>)method.Invoke(null,
                [http, options, made, CloseStep(stage), Array.Empty<JsonObject>(), returning,
                    (Func<bool, EventCandidate?>)(leaving => leaving ? first : null), compareGateWork])!;
        var selected = await Review(CropTeacherRunStageKinds.RouteHome);
        Assert.NotNull(selected);
        Assert.Equal(first.CandidateId, Assert.Single(selected.Value.Lease.Candidates).CandidateId);
        Assert.Equal("pickup_debris", (string?)Assert.Single(selected.Value.Plan["steps"]!.AsArray())!["kind"]);
        Assert.Null(await Review(CropTeacherRunStageKinds.RouteToFarm));
        Assert.Null(await Review(CropTeacherRunStageKinds.RouteHome, returning: true));
        Assert.Null(await Review(CropTeacherRunStageKinds.NativeSleep));

        // Early attraction can stop short. Only a new, conserved remainder
        // that advances the same leg may use the short local budget.
        var after = DepartureFrame(102, 6, stack + 1, (10, 7));
        var pickup = ReviewedPickup(first);
        var next = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.BeforeHomeDepartureDrop(
            origin, [(work, made), (pickup, after)], "FarmHouse"));
        Assert.Equal(10, next.TileX);
        Assert.Equal(after.StateHash, next.Parameters.Single(p => p.Name == "drop_review_state").Value);
        Assert.Null(CandidateOptionAvailabilityEvaluator.BeforeHomeDepartureDrop(origin,
            [(work, made), (pickup, after), (ReviewedPickup(next), DepartureFrame(103, 9, stack + 2))], "FarmHouse"));
    }

    [Theory]
    [InlineData("gain-only")]
    [InlineData("loss-only")]
    [InlineData("changed-tile")]
    [InlineData("wrong-actor")]
    [InlineData("stale-index")]
    [InlineData("tomorrow")]
    [InlineData("no-progress")]
    [InlineData("foreign-step")]
    public void ManagedDepartureDropsRejectUnprovedRemainder(string fault)
    {
        var origin = DepartureFrame(100, 5, 0);
        var made = DepartureFrame(101, 5, 0, (8, 6), (10, 7));
        var work = ProducingWork();
        var first = Assert.IsType<EventCandidate>(CandidateOptionAvailabilityEvaluator.BeforeHomeDepartureDrop(
            origin, [(work, made)], "FarmHouse"));
        var pickup = ReviewedPickup(first);
        var after = DepartureFrame(102, 6, 1, (10, 7));
        switch (fault)
        {
            case "gain-only": after = DepartureFrame(102, 6, 1, (8, 6), (10, 7)); break;
            case "loss-only": after = DepartureFrame(102, 6, 0, (10, 7)); break;
            case "changed-tile": after = DepartureFrame(102, 6, 1, (10, 6)); break;
            case "wrong-actor": after.PlayerId.Value = "456"; break;
            case "stale-index": pickup.NormalizedCommand.Parameters.Single(p => p.Name == "debris_index").Value = "5"; break;
            case "tomorrow": after.State["time"] = ReturnPile(1, "tomorrow").State["time"]; break;
            case "no-progress": after = DepartureFrame(102, 6, 0, (8, 6), (10, 7)); break;
            case "foreign-step": pickup.OptionId = "executor.move_to_tile"; break;
        }
        after.StateHash = SnapshotHash.ComputeStateHash(after.State);
        Assert.Null(CandidateOptionAvailabilityEvaluator.BeforeHomeDepartureDrop(origin, [(work, made), (pickup, after)], "FarmHouse"));
    }

    [Fact]
    public void ManagedDepartureDropsRequireSpaceAndAnOnPathFirstTarget()
    {
        var work = ProducingWork();
        foreach (var (held, x, y) in new[] { (999, 8, 6), (0, 8, 7), (0, 4, 6), (0, 12, 6) })
            Assert.Null(CandidateOptionAvailabilityEvaluator.BeforeHomeDepartureDrop(DepartureFrame(100, 5, held),
                [(work, DepartureFrame(101, 5, held, (x, y)))], "FarmHouse"));
    }
}
