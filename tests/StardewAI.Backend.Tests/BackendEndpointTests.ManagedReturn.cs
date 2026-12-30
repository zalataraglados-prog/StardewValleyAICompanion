using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ManagedLastLeg(string scenario)
    {
        var frame = ContactFrame("walk");
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var wild = JsonNode.Parse(WildTreeFixture.StateJson("ready", false, false))!;
        var local = frame.State["current_location"].Deserialize<JsonObject>()!;
        local["home_context"] = Field(new
        {
            home_available = true, home_location_id = "FarmHouse", current_location_id = "Farm", current_location_is_home = false,
            entry_tile_x = 3, entry_tile_y = 9, bed_tile_x = 3, bed_tile_y = 8, bed_tile_has_bed = true, sleep_executor_enabled = true
        });
        local["objects"] = Field(Array.Empty<object>());
        local["debris"] = Field(Array.Empty<object>());
        local["terrain_features"] = wild["current_location"]!["terrain_features"]!.DeepClone();
        var tree = local["terrain_features"]!["value"]![0]!;
        tree["tile_x"] = 6;
        tree["tile_y"] = scenario == "unreachable" ? 10 : 7;
        tree["tree_chop_tool_slot_index"] = 0;
        if (scenario == "none") local["terrain_features"] = Field(Array.Empty<object>());
        frame.State["current_location"] = JsonSerializer.SerializeToElement(local);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["skills_detail"] = wild["player"]!["skills_detail"]!.DeepClone();
        player["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
            { slot_index = 0, runtime_type = "StardewValley.Tools.Axe", qualified_item_id = "(T)Axe", stack = 1 }));
        if (scenario == "tired") player["energy"]!["value"] = 5;
        if (scenario == "stale") player["location_id"]!["status"] = "stale";
        player["inventory_capacity"] = Field(new { has_empty_slot = scenario != "full", empty_slots = scenario == "full" ? 0 : 3 });
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        var edge = new { kind = "warp", from_location = "Farm", from_x = 16, from_y = 6,
            target_location = "FarmHouse", target_x = 3, target_y = 9, resolved = true };
        locations["route_graph"] = Field(new { edges = new[] { edge } });
        locations["route_connectors"] = Field(new { location_id = "Farm", connectors = new[] {
            new { edge.kind, tile_x = edge.from_x, tile_y = edge.from_y, edge.target_location, edge.target_x, edge.target_y, edge.resolved } } });
        if (scenario == "blocked")
            locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
                Enumerable.Range(0, 65).Select(tile_y => new { tile_x = 14, tile_y, collision_blocked = true }));
        if (scenario == "unreachable")
            locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
                Enumerable.Range(0, 80).Select(tile_x => new { tile_x, tile_y = 8, collision_blocked = true }));
        if (scenario == "unknown") locations["route_graph"]!["status"] = "unavailable";
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        if (scenario == "late")
            frame.State["time"] = JsonSerializer.SerializeToElement(new { time = Field(2350) });
        if (scenario == "menu")
            frame.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = true }) });
        if (scenario == "missing_menu") frame.State.Remove("menus");
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Fact]
    public async Task ManagedGateWorkRebindKeepsTheEarlierStartForEachExecutableStep()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = ManagedLastLeg("ready");
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var review = program.GetMethod("BuildManagedClosePlanAsync", flags)!;
        var local = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
            review.Invoke(null, [http, options, frame, CloseStep(CropTeacherRunStageKinds.RouteHome),
                Array.Empty<JsonObject>(), true, null, true])!;
        var (plan, ranking, lease) = local!.Value;
        var refresh = program.GetMethod("BuildQueueFromSelectedCandidateAsync", flags)!;
        Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Evidence)> Compile(SelectedQueueCandidateLock job) =>
            (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
                [http, options, frame.StateHash, (string)plan["goal_id"]!, job, null, true])!;

        // Isolate the handoff from gate pricing: start with an independently
        // compiled single job, then apply the compiler's tighter quote shape.
        var ordinary = await Compile(lease.CandidateAt(0));
        var original = ordinary.Plan.Deserialize<SmallModelPlanEnvelope>()!;
        Assert.Single(original.CandidateAudit, a => a.Decision == "accepted").Reasons =
            ["fits_aggregate_budget", DailyPlanCompiler.SocialGateWork];
        var expected = new Dictionary<string, string>();
        foreach (var step in original.Steps)
        {
            var limit = Assert.Single(step.Parameters, p => p.Name == PlannedDayClose.DispatchParameter);
            expected[step.StepId] = limit.Value = (int.Parse(limit.Value) - 30).ToString();
        }
        var selected = SelectedQueueDecisionLease.CreateFromPlan(original, ranking).CandidateAt(0);
        var bounded = await Compile(selected);
        Assert.Equal("pending", (string?)bounded.Queue["status"]);
        var items = bounded.Queue.Deserialize<ActionQueueEnvelope>()!.Items;
        Assert.NotEmpty(items);
        foreach (var item in items)
            Assert.Equal(expected[item.SourceActionId], Assert.Single(item.NormalizedCommand.Parameters,
                p => p.Name == PlannedDayClose.DispatchParameter).Value);
        Assert.Equal(lease.CandidateAt(0).CandidateId, selected.CandidateId);

        var bind = program.GetMethod("BindManagedGateBudget", flags)!;
        void Reject(Action<SmallModelPlanEnvelope> change)
        {
            var other = ordinary.Plan.Deserialize<SmallModelPlanEnvelope>()!;
            change(other);
            var error = Assert.Throws<TargetInvocationException>(() =>
                bind.Invoke(null, [original, JsonSerializer.SerializeToNode(other)]));
            Assert.IsType<InvalidDataException>(error.InnerException);
        }
        Reject(p => p.StateHash += "stale");
        Reject(p => p.Steps[^1].TargetTileX = 99);
        Reject(p => p.Steps[^1].EstimatedMinutes++);
        Reject(p => p.Steps[^1].Parameters = []);
        Reject(p => Assert.Single(p.Steps[0].Parameters, x => x.Name == PlannedDayClose.DispatchParameter).Value = "1");
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("tired")]
    [InlineData("late")]
    [InlineData("blocked")]
    [InlineData("unknown")]
    [InlineData("none")]
    [InlineData("full")]
    [InlineData("menu")]
    [InlineData("missing_menu")]
    [InlineData("unreachable")]
    [InlineData("stale")]
    public async Task ManagedLastLegQuotesOneLocalJobInsteadOfReopeningTheGlobalGoal(string scenario)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = ManagedLastLeg(scenario);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var method = program.GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var step = CloseStep(CropTeacherRunStageKinds.RouteHome);
        Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?> Review(bool returning) =>
            (Task<(JsonObject, JsonObject, SelectedQueueDecisionLease)?>)
                method.Invoke(null, [http, options, frame, step, Array.Empty<JsonObject>(), returning, null, true])!;
        if (scenario != "ready")
        {
            Assert.Null(await Review(true));
            return;
        }
        Assert.Equal("social.talk_npc", (await Review(false))!.Value.Lease.CandidateAt(0).OptionId);
        var review = await Review(true);
        Assert.NotNull(review);
        var (plan, ranking, lease) = review.Value;
        Assert.Equal("retained_return_only_quote_independent_local_work", (string?)ranking["goal_resolution_binding_filter"]?["policy"]);
        var selected = Assert.Single(lease.Candidates);
        Assert.Equal("foraging.chop_wild_tree", selected.OptionId);
        Assert.True(DailyPlanCompiler.IsHomeboundWork(frame, plan.Deserialize<SmallModelPlanEnvelope>()!,
            selected.RankedCandidate.Deserialize<PolicyEventCandidatePrediction>()!));
        var refresh = program.GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, _, queue, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, frame.StateHash, (string)plan["goal_id"]!, selected, null, true])!;
        Assert.Equal("pending", (string?)queue["status"]);
        Assert.Equal("executor.clear_obstacle", (string?)queue["items"]!.AsArray().Last()!["option_id"]);
    }
}
