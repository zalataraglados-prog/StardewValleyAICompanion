using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("ready", true)]
    [InlineData("beside", true)]
    [InlineData("protected", false)]
    [InlineData("locked", false)]
    [InlineData("space", false)]
    [InlineData("unknown", false)]
    [InlineData("late", false)]
    public async Task HomeboundLocalRankDoesNotGiveAnExcludedVisitTheOnlyStorageSlot(string state, bool expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = FullBagOnReturn(ManagedLastLeg(state == "late" ? "late" : "none"), state);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildManagedClosePlanAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var step = CloseStep(CropTeacherRunStageKinds.RouteHome);
        var result = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
            method.Invoke(null, [http, options, frame, step, Array.Empty<JsonObject>(), true, null, true])!;
        if (!expected)
        {
            Assert.Null(result);
            return;
        }

        Assert.NotNull(result);
        var (_, ranking, lease) = result.Value;
        var chosen = Assert.Single(lease.Candidates);
        Assert.Equal("inventory.transfer_item", chosen.OptionId);
        var original = ranking["unscoped_ranked_event_candidates"]!.AsArray();
        Assert.Equal("social_talk_current", (string?)original[0]!["kind"]);
        var deposit = Assert.Single(original, r => (string?)r!["option_id"] == "inventory.transfer_item")!;
        Assert.True((int)deposit["rank"]! > 1);
        Assert.Equal(1, (int)chosen.RankedCandidate["rank"]!);
        Assert.Equal((string?)deposit["candidate_id"], (string?)chosen.RankedCandidate["candidate_id"]);
        Assert.Equal((int)deposit["quantity"]!, (int)chosen.RankedCandidate["quantity"]!);
    }
}
