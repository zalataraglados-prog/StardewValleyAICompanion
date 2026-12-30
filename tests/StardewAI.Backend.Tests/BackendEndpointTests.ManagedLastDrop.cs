using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("none", true)]
    [InlineData("tired", true)]
    [InlineData("picked", false)]
    [InlineData("expired", false)]
    [InlineData("full", false)]
    [InlineData("late", false)]
    [InlineData("blocked", false)]
    [InlineData("unknown", false)]
    [InlineData("menu", false)]
    [InlineData("missing_menu", false)]
    [InlineData("explicit", false)]
    [InlineData("mandatory", false)]
    public async Task ManagedLastDropNeedsItsOwnSafeReturnWhenNoNextJobFits(string scenario, bool expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        if (scenario == "explicit") options.RequireStructuredPolicy = true;
        var frame = ManagedLastLeg(scenario is "expired" or "picked" or "mandatory" or "explicit" ? "none" : scenario);
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        here["debris"] = DropFrame().State["current_location"].GetProperty("debris").Deserialize<JsonObject>();
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var last = ProducingWork(option: scenario == "picked" ? "executor.pickup_debris" : "executor.clear_obstacle");
        var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(DropFrame("empty"), frame, last);
        if (expected) Assert.NotNull(drop);
        if (scenario == "expired") drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(
            DropFrame("empty"), DropFrame(), last);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var step = CloseStep(scenario == "mandatory" ? CropTeacherRunStageKinds.ExecuteCropBatch : CropTeacherRunStageKinds.RouteHome);
        var method = program.GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
            method.Invoke(null, [http, options, frame, step, Array.Empty<JsonObject>(), true,
                (Func<bool, StardewAI.Contracts.Options.EventCandidate?>)(_ => drop), true])!;
        if (!expected)
        {
            Assert.Null(result);
            return;
        }

        var (plan, ranking, lease) = result!.Value;
        Assert.Null(ranking["deferred_candidate_id"]);
        var selected = Assert.Single(lease.Candidates);
        Assert.Equal(drop!.CandidateId, selected.CandidateId);
        Assert.Equal("executor.pickup_debris", selected.OptionId);
        var action = Assert.Single(plan["steps"]!.AsArray());
        Assert.Equal("pickup_debris", (string?)action!["kind"]);
        Assert.Contains(action["parameters"]!.AsArray(), p => (string?)p!["name"] == PlannedDayClose.ReserveParameter &&
            int.TryParse((string?)p["value"], out var reserve) && reserve > 0);
        var refresh = program.GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, _, queue, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, frame.StateHash, (string)plan["goal_id"]!, selected, null, true])!;
        Assert.Equal("pending", (string?)queue["status"]);
        Assert.Equal("executor.pickup_debris", (string?)Assert.Single(queue["items"]!.AsArray())!["option_id"]);
        VerifyDropBudget(frame, queue, drop.EstimatedTicks);
    }
}
