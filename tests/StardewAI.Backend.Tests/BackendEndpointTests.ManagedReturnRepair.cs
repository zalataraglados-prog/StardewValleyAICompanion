using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope BlockedLastLeg(string scenario)
    {
        var frame = ManagedLastLeg(scenario == "open" ? "none" : "blocked");
        if (scenario != "missing_menu")
        {
            var menus = frame.State["menus"].Deserialize<JsonObject>()!;
            menus["menu_specific_state"] = JsonSerializer.SerializeToNode(new { status = "available", value = new { type = "none" } });
            menus["sleep_prompt_context"] = JsonSerializer.SerializeToNode(new { status = "available", value = new { prompt_open = false } });
            frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
        }
        var local = frame.State["current_location"].Deserialize<JsonObject>()!;
        local["terrain_features"]!["value"] = new JsonArray();
        var objects = new JsonArray();
        if (scenario is not ("static" or "open"))
            objects.Add(JsonSerializer.SerializeToNode(new
            {
                tile_x = 14, tile_y = 6, qualified_item_id = "(O)343", name = "Stone",
                type = "StardewValley.Object", clear_kind = "", clear_obstacle_executor_status = "not_applicable"
            }));
        var maps = frame.State["locations"].Deserialize<JsonObject>()!;
        var wall = maps["collision_grid"]!["value"]!["notable_tiles"]?.AsArray();
        if (scenario == "detour") wall!.RemoveAt(4);
        if (scenario == "missing_connector") maps.Remove("route_connectors");
        if (scenario == "stale_grid") maps["collision_grid"]!["status"] = "stale";
        if (scenario == "two_barriers")
        {
            foreach (var tile in wall!.ToArray())
            {
                var second = tile!.DeepClone();
                second["tile_x"] = 15;
                wall!.Add(second);
            }
            var rock = objects[0]!.DeepClone();
            rock["tile_x"] = 15;
            objects.Add(rock);
        }
        frame.State["locations"] = JsonSerializer.SerializeToElement(maps);
        if (scenario == "no_bed") local["home_context"]!["value"]!["bed_tile_has_bed"] = false;
        local["objects"]!["value"] = objects;
        frame.State["current_location"] = JsonSerializer.SerializeToElement(local);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["tile_x"]!["value"] = scenario == "adjacent" ? 13 : 5;
        player["tile_y"]!["value"] = 6;
        player["energy"]!["value"] = scenario == "tired" ? 1 : 100;
        if (scenario != "no_tool")
            player["inventory"]!["value"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
            {
                slot_index = 4, runtime_type = "StardewValley.Tools.Pickaxe", qualified_item_id = "(T)Pickaxe", stack = 1
            }));
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        if (scenario is "late" or "too_short")
            frame.State["time"] = JsonSerializer.SerializeToElement(new
            {
                time = new { status = "available", value = scenario == "late" ? 2350 : 1840 }
            });
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("approach")]
    [InlineData("adjacent")]
    [InlineData("no_tool")]
    [InlineData("tired")]
    [InlineData("missing_menu")]
    [InlineData("missing_connector")]
    [InlineData("late")]
    [InlineData("two_barriers")]
    [InlineData("too_short")]
    [InlineData("no_bed")]
    [InlineData("open")]
    [InlineData("detour")]
    [InlineData("stale_grid")]
    [InlineData("static")]
    [InlineData("other_home")]
    public async Task ManagedHomeRepairRebindsOneClearBeforeReplanningTheDoor(string scenario)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var frame = BlockedLastLeg(scenario);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var step = CloseStep(CropTeacherRunStageKinds.RouteHome);
        if (scenario == "other_home") step = step with { HomeLocationId = "Cabin", TargetLocationId = "Cabin" };
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var method = program.GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var review = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
            method.Invoke(null, [http, options, frame, step, Array.Empty<JsonObject>(), true, null, true])!;
        if (scenario is not ("approach" or "adjacent"))
        {
            Assert.Null(review);
            if (scenario is "open" or "detour")
                Assert.True(ActionQueueCompiler.HasDirectHomeRoute(frame, step.HomeLocationId));
            if (scenario == "two_barriers")
                Assert.Null(ActionQueueCompiler.HomeRepairReserve(frame, step.HomeLocationId, 13, 6, 14, 6));
            return;
        }
        Assert.NotNull(review);
        var selected = Assert.Single(review.Value.Lease.Candidates);
        Assert.Equal("recovery.stabilize_day", selected.OptionId);
        Assert.Equal("clear_obstacle_tile", (string?)selected.RankedCandidate["kind"]);
        var refresh = program.GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, _, queue, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, frame.StateHash, (string)review.Value.Plan["goal_id"]!, selected, null, true])!;
        Assert.Equal("pending", (string?)queue["status"]);
        var items = queue["items"]!.AsArray();
        Assert.Equal(scenario == "adjacent" ? 1 : 2, items.Count);
        if (items.Count == 2) Assert.Equal("executor.move_to_tile", (string?)items[0]!["option_id"]);
        Assert.Equal("executor.clear_obstacle", (string?)items.Last()!["option_id"]);
        var command = items.Last()!["normalized_command"]!["parameters"]!.AsArray();
        string? Value(string key) => (string?)command.Single(p => (string?)p!["name"] == key)!["value"];
        Assert.Equal("14", Value("target_tile_x"));
        Assert.Equal("6", Value("target_tile_y"));
        Assert.Equal("clear_one_obstacle_then_fresh_snapshot", Value("route_repair.snapshot_policy"));
        Assert.Equal(step.HomeLocationId, Value("route_repair.expected_target_location"));
        Assert.False(ActionQueueCompiler.HasDirectHomeRoute(frame, step.HomeLocationId));

        // The recovery id alone also matches a connector after the repair.
        // A fresh return is legitimate, but not under the old work lease.
        var clear = BlockedLastLeg("open");
        Assert.True(ActionQueueCompiler.HasDirectHomeRoute(clear, step.HomeLocationId));
        app.Services.GetRequiredService<StateStore>().Snapshots[clear.StateHash] = clear;
        var (_, _, rebound, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, clear.StateHash, (string)review.Value.Plan["goal_id"]!, selected, null, true])!;
        Assert.NotEqual("pending", (string?)rebound["status"]);
    }
}
