using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("other_goal", true)]
    [InlineData("already_suppressed", false)]
    [InlineData("different_map", false)]
    [InlineData("same_goal", false)]
    [InlineData("stale", false)]
    [InlineData("unavailable", false)]
    public async Task DisplacedContactDoesNotLoseTheRestOfTheDay(string scenario, bool keep)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var frame = IntroductionRoute(630);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var contact = SocialObjective(false);
        contact["target_location"] = "SeedShop";
        var (_, _, queue, ranking) = await ContactPlan(http, frame, contact);
        Assert.Equal("executor.traverse_connector", (string?)queue["items"]![0]!["option_id"]);
        var ranked = ranking["ranked_event_candidates"]!.AsArray();
        var travel = Assert.Single(ranked.OfType<JsonObject>().Where(row =>
            (string?)row["option_id"] == "social.talk_npc" && (string?)row["kind"] == "route_connector_tile"));
        if (scenario == "unavailable") travel["available"] = false;
        if (scenario == "different_map") contact["target_location"] = "Town";
        var resolution = new JsonObject
        {
            ["status"] = "resolved", ["source_state_hash"] = frame.StateHash,
            ["bound_candidate_ids"] = new JsonArray(scenario == "same_goal" ? travel["candidate_id"]!.DeepClone() : "other")
        };
        ranking["goal_resolution"] = resolution;
        ranking["objective_continuation_filter"] = new JsonObject
        {
            ["active"] = true, ["objective"] = contact.DeepClone(), ["selected_candidate_count"] = 0
        };
        var day = new List<JsonObject>();
        if (scenario == "already_suppressed") QueueReplanFilter.AddSuppressedContinuation(day, contact);
        var hash = scenario == "stale" ? "stale" : frame.StateHash;
        Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(contact, ranking));
        var displaced = QueueReplanFilter.IsDisplacedGreeting(contact, ranking, hash, day);
        Assert.Equal(keep, displaced);
        if (!displaced) QueueReplanFilter.AddSuppressedContinuation(day, contact);
        Assert.Equal(keep, day.Count == 0);
    }
}
