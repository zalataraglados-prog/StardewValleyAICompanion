using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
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

    private static SnapshotEnvelope DropByOpenDoor()
    {
        var frame = IntroductionRoute(930);
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        var edges = locations["route_graph"]!["value"]!["edges"]!.AsArray();
        var door = edges[1]!;
        door["from_location"] = "Farm";
        door["gate"]!["allowed_now"] = true;
        edges[2]!["target_location"] = "Farm";
        edges.RemoveAt(3);
        edges.RemoveAt(0);
        var connector = door.DeepClone().AsObject();
        connector["source_property"] = "Buildings.Action";
        connector["tile_x"] = door["from_x"]!.DeepClone();
        connector["tile_y"] = door["from_y"]!.DeepClone();
        var gate = connector["gate"]!.DeepClone();
        foreach (var key in new[] { "kind", "tile_x", "tile_y", "target_location" })
            gate[key] = connector[key]!.DeepClone();
        locations["route_gate_context"] = JsonSerializer.SerializeToNode(new
        {
            status = "available", value = new { action_gates = new[] { gate } }
        });
        locations["route_connectors"]!["value"]!["connectors"] = new JsonArray(connector);
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var here = frame.State["current_location"].Deserialize<JsonObject>()!;
        var after = DropFrame();
        frame.State["player"] = after.State["player"];
        here["debris"] = after.State["current_location"].GetProperty("debris").Deserialize<JsonNode>();
        frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Fact]
    public void ManagedDropsRequireAnImmediateProvenGreetingForWindowedTravel()
    {
        var choices = GreetingChoices(DropByOpenDoor());
        Assert.False(DailyPlanCompiler.CanPrecedeWithLocalDrop(Assert.Single(choices, row => row.OptionId == "quest.advance")));
        var talk = Assert.Single(choices, row => row.OptionId == "social.talk_npc");
        Assert.True(DailyPlanCompiler.CanPrecedeWithLocalDrop(talk));
        talk.ScheduledWaitCost = 1;
        Assert.False(DailyPlanCompiler.CanPrecedeWithLocalDrop(talk));
        talk.ScheduledWaitCost = 0;
        talk.AllowedNow = false;
        Assert.False(DailyPlanCompiler.CanPrecedeWithLocalDrop(talk));
        talk.AllowedNow = true;
        var id = talk.CandidateId;
        talk.CandidateId = "social:talk:Other:route:Farm:46,6";
        Assert.False(DailyPlanCompiler.CanPrecedeWithLocalDrop(talk));
        talk.CandidateId = id;
        talk.Parameters = talk.Parameters.Where(p => p.Name != "route.latest_first_finish_minute").ToArray();
        Assert.False(DailyPlanCompiler.CanPrecedeWithLocalDrop(talk));
    }

    [Fact]
    public async Task ManagedDropsMayFitBeforeAnOpenDoorGreetingButCannotSpendTheReservedTrip()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = DropByOpenDoor();
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var drop = CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(DropFrame("empty"), frame, ProducingWork());
        Assert.NotNull(drop);
        var talk = Assert.Single(GreetingChoices(frame), row => row.OptionId == "social.talk_npc");
        Assert.Equal(900, talk.EffectiveOpenTime);
        Assert.Equal(1700, talk.ClosesAt);
        var trip = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, PlanDayClose = true, StateHash = frame.StateHash,
            RankedEventCandidates = [talk], PrimaryCandidateIds = [talk.CandidateId]
        }, frame, 930, 600, 242);
        var plan = JsonSerializer.SerializeToNode(trip)!.AsObject();
        var lease = SelectedQueueDecisionLease.CreateFromPlan(trip, JsonSerializer.SerializeToNode(new
        {
            ranked_event_candidates = new[] { talk }
        })!.AsObject());
        var result = await ReviewDrop(http, options, frame, drop, plan, lease);
        Assert.NotNull(result);
        Assert.Equal("executor.pickup_debris", Assert.Single(result.Value.Lease.Candidates).OptionId);
        Assert.Equal(talk.CandidateId, result.Value.Ranking["deferred_candidate_id"]!.GetValue<string>());
        var latest = plan["steps"]![0]!["parameters"]!.AsArray().Single(p =>
            p!["name"]!.GetValue<string>() == PlannedDayClose.DispatchParameter)!;
        int back = 570 + 2 * GameClockBudgetPolicy.TicksToGameMinutes(drop.EstimatedTicks);
        latest["value"] = back.ToString();
        Assert.NotNull(await ReviewDrop(http, options, frame, drop, plan, lease));
        latest["value"] = (back - 1).ToString();
        Assert.Null(await ReviewDrop(http, options, frame, drop, plan, lease));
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
            method.Invoke(null, [http, options, frame, CloseStep(CropTeacherRunStageKinds.RouteHome), Array.Empty<JsonObject>(), false, null, true])!;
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

    private static void VerifyDropBudget(SnapshotEnvelope frame, JsonObject queue, int ticks)
    {
        var source = queue.Deserialize<ActionQueueEnvelope>()!;
        var model = new Core.WorldModel.WorldModelProjector().Project(frame, source.GoalId, source.ExecutionMode);
        var validator = new TimeBudgetValidator();
        var minutes = GameClockBudgetPolicy.TicksToGameMinutes(ticks);
        var report = validator.Validate(model, source);
        Assert.Equal(minutes, report.RequiredMinutes);
        Assert.Equal(ticks, Assert.Single(Assert.Single(source.Items).NormalizedCommand.Steps).EstimatedTicks);
        Assert.True(report.FitsRequired);
        Assert.True(minutes > 1);
        // A shorter quote, a different group or a stale origin cannot buy the walk for one minute.
        foreach (var (name, value) in new[] { ("estimated_minutes", "1"), ("debris_index", "999"),
            ("budget.candidate_minutes", "1"), ("drop_review_state", "stale") })
        {
            var copy = queue.Deserialize<ActionQueueEnvelope>()!;
            copy.Items.Single().NormalizedCommand.Parameters.Single(p => p.Name == name).Value = value;
            Assert.False(validator.Validate(model, copy).FitsRequired);
        }

        var tight = queue.Deserialize<ActionQueueEnvelope>()!;
        var reserve = tight.Items.Single().NormalizedCommand.Parameters.Single(p => p.Name == "budget.planned_close_reserve");
        reserve.Value = (int.Parse(reserve.Value) + report.AvailableMinutes - minutes).ToString();
        Assert.True(validator.Validate(model, tight).FitsRequired);
        reserve.Value = (int.Parse(reserve.Value) + 1).ToString();
        Assert.False(validator.Validate(model, tight).FitsRequired);

        var legacy = source.Items.Single().NormalizedCommand;
        legacy.Parameters = legacy.Parameters.Where(p => p.Name != "drop_review_state").ToArray();
        Assert.Equal("unknown_option_rule.v1", Assert.Single(validator.Validate(model, source).Items).Estimator);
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
        VerifyDropBudget(frame, queue, drop.EstimatedTicks);
        Assert.Empty((await Compile(DropFrame("empty")))["items"]!.AsArray());
        Assert.Empty((await Compile(DropFrame("stale")))["items"]!.AsArray());
    }
}
