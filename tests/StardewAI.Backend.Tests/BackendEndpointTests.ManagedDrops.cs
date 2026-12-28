using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope DropFrame(string scenario = "fresh")
    {
        var frame = ContactFrame(scenario == "blocked" ? "wall" : "walk");
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["inventory_capacity"] = Field(new { empty_slots = scenario is "full" or "stack" or "variant" ? 0 : 3 });
        player["inventory"]!["value"]![0]!["maximum_stack_size"] = 999;
        if (scenario == "variant") player["inventory"]!["value"]![0]!["stack_group"] = "different";
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        object Drop(int index, int x, string id) => new
        {
            debris_index = scenario == "stale" ? index + 1 : index, item_id = id, qualified_item_id = id,
            item_quality = scenario == "quality" ? 2 : 0, chunk_count = 1,
            item_projection_status = "exact_item_registry_projection", is_sinking = false,
            pickup_executor_status = "covered_by_current_location_debris_pickup",
            item = new { qualified_item_id = id, stack = 1, quality = 0, context_tags = Array.Empty<string>() },
            chunks = new[] { new { tile_x = x, tile_y = 6 } }
        };
        here["debris"] = Field(scenario == "empty" ? Array.Empty<object>() :
            new[] { Drop(0, 8, "(O)388"), Drop(1, 8, "(O)388"), Drop(2, 5, "(O)24") });
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    private static ActionQueueItem ProducingWork(string item = "(O)388", string option = "executor.clear_obstacle") =>
        new()
        {
            OptionId = option, NormalizedCommand = new()
            {
                Parameters =
                [
                    new() { Name = "target_location", Value = "Farm" },
                    new() { Name = "target_tile_x", Value = "5" }, new() { Name = "target_tile_y", Value = "6" },
                    new() { Name = "clear_completion_mode", Value = "wild_tree_removed" },
                    new() { Name = option == "executor.clear_obstacle" ? "tree_chop_guaranteed_minimum_outputs_json" :
                        "expected_output_items_json", Value = JsonSerializer.Serialize(new[]
                        {
                            new { qualifiedItemId = item, quality = 0, quantityMin = 1 }
                        }) }
                ]
            }
        };

    [Theory]
    [InlineData("fresh", "(O)388", true)]
    [InlineData("blocked", "(O)388", false)]
    [InlineData("full", "(O)388", false)]
    [InlineData("stack", "(O)24", true)]
    [InlineData("variant", "(O)24", false)]
    [InlineData("stale", "(O)388", false)]
    [InlineData("quality", "(O)388", false)]
    [InlineData("fresh", "(O)390", false)]
    [InlineData("empty", "(O)388", false)]
    public void ManagedDropsNeedNewMatchingReachableOutput(string scenario, string item, bool expected)
    {
        var before = DropFrame("empty");
        var after = DropFrame(scenario);
        foreach (var source in new[] { "executor.clear_obstacle", "executor.harvest_tree_product", "executor.harvest_fruit_tree" })
        {
            var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(before, after, ProducingWork(item, source));
            Assert.Equal(expected, drop is not null);
            if (expected) Assert.Equal(item, drop!.QualifiedItemId);
        }
        Assert.Null(CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(DropFrame("stack"), after, ProducingWork(item)));
        Assert.Null(CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(before, after, ProducingWork(item, "executor.pickup_debris")));
    }

    private static Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?> ReviewDrop(
        HttpClient http, LiveTrainingOptions options, SnapshotEnvelope frame, StardewAI.Contracts.Options.EventCandidate drop,
        JsonObject plan, SelectedQueueDecisionLease lease) =>
        (Task<(JsonObject, JsonObject, SelectedQueueDecisionLease)?>)typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("ReviewLocalDropAsync", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [http, options, frame, drop, plan, lease])!;

    [Fact]
    public async Task ManagedDropsOnlyPrecedeFreshDiscretionaryWorkWithTimeToReturn()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = DropFrame();
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var review = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
            method.Invoke(null, [http, options, frame, CloseStep(CropTeacherRunStageKinds.RouteHome), Array.Empty<JsonObject>()])!;
        Assert.NotNull(review);
        var (plan, _, lease) = review.Value;
        Assert.Equal("social.talk_npc", lease.CandidateAt(0).OptionId);
        var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(DropFrame("empty"), frame, ProducingWork())!;
        var result = await ReviewDrop(http, options, frame, drop, plan, lease);
        Assert.NotNull(result);
        Assert.Equal("executor.pickup_debris", Assert.Single(result.Value.Lease.Candidates).OptionId);
        Assert.Equal("pickup_debris", Assert.Single(result.Value.Plan["steps"]!.AsArray())!["kind"]!.GetValue<string>());
        var stale = new ActionQueueCompiler().Compile(result.Value.Plan.Deserialize<SmallModelPlanEnvelope>()!, DropFrame("full"));
        Assert.NotEqual("pending", stale.Status);
        lease.CandidateAt(0).RankedCandidate["closes_at"] = 910;
        Assert.Null(await ReviewDrop(http, options, frame, drop, plan, lease));
        lease.CandidateAt(0).RankedCandidate.Remove("closes_at");
        options.RequireStructuredPolicy = true;
        Assert.Null(await ReviewDrop(http, options, frame, drop, plan, lease));
        options.RequireStructuredPolicy = false;
        plan["steps"]![0]!["parameters"]!.AsArray().Single(p =>
            p!["name"]!.GetValue<string>() == "budget.planned_close_latest_start")!["value"] = "540";
        Assert.Null(await ReviewDrop(http, options, frame, drop, plan, lease));
    }

    [Fact]
    public async Task ManagedDropsRequireFreshSinglePickupAndDoNotWalkTwice()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = DropFrame();
        var store = app.Services.GetRequiredService<StateStore>();
        store.Snapshots[frame.StateHash] = frame;
        var refresh = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(DropFrame("empty"), frame, ProducingWork())!;
        var selected = new SelectedQueueCandidateLock(0, drop.CandidateId, "executor.pickup_debris",
            new JsonObject { ["parameters"] = JsonSerializer.SerializeToNode(drop.Parameters) }, null);
        async Task<JsonObject> Compile(SnapshotEnvelope source)
        {
            store.Snapshots[source.StateHash] = source;
            var result = await (Task<(JsonObject, JsonObject, JsonObject Queue, JsonObject Evidence)>)refresh.Invoke(null,
                [http, options, source.StateHash, options.Goal, selected, null, true])!;
            return result.Queue;
        }
        var queue = await Compile(frame);
        var item = Assert.Single(queue["items"]!.AsArray());
        Assert.Equal("executor.pickup_debris", item!["option_id"]!.GetValue<string>());
        Assert.Equal("pending", queue["status"]!.GetValue<string>());
        Assert.Empty((await Compile(DropFrame("empty")))["items"]!.AsArray());
        Assert.Empty((await Compile(DropFrame("stale")))["items"]!.AsArray());
    }
}
