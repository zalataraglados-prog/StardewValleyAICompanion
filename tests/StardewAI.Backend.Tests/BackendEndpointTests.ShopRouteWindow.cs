using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope CounterRoute(int clock)
    {
        var frame = IntroductionRoute(clock);
        var quests = frame.State["quests"].Deserialize<JsonObject>()!;
        quests["active_quests"]!["value"] = new JsonArray();
        frame.State["quests"] = JsonSerializer.SerializeToElement(quests);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["social_interaction"]!["value"] = new JsonArray();
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        var progress = frame.State["world_progress"].Deserialize<JsonObject>()!;
        progress["community_center"]!["value"]!["bundle_rows"] = new JsonArray();
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(progress);

        // Two unrestricted 30-minute legs. Only the counter has opening hours.
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        var connectors = locations["route_connectors"]!["value"]!["connectors"]!.AsArray();
        connectors[0]!["tile_x"] = 10;
        // A wait on the farm also needs a live way home from the current map.
        connectors.Add(JsonSerializer.SerializeToNode(new { kind = "building_door", tile_x = 6, tile_y = 5,
            target_location = "FarmHouse", target_x = 3, target_y = 9, resolved = true }));
        var edges = locations["route_graph"]!["value"]!["edges"]!.AsArray();
        edges[0]!["from_x"] = 10;
        edges[1]!["from_x"] = 7;
        edges[1]!["kind"] = "warp";
        edges[1]!.AsObject().Remove("gate");
        var open = clock is >= 900 and < 1700;
        edges.Add(JsonSerializer.SerializeToNode(new
        {
            kind = "shop_endpoint", from_location = "SeedShop", from_x = 3, from_y = 5, shop_id = "SeedShop",
            action_type = "OpenShop", direct_time_gate_known = true, direct_time_allowed = open, allowed_now = open,
            open_time = 900, close_time = 1700, resolved = false
        }));
        locations["shops"]!["value"]!["shops"] = JsonSerializer.SerializeToNode(new[] { new
        {
            shop_id = "SeedShop", sale_preview = new { kind = "shop_sale_preview", shop_id = "SeedShop", currency = 0,
                default_sell_percentage = 1.0, tag_groups_to_sell = new[] { new[] { "category_vegetable" } },
                executor_sale_preview_enabled = true, executor_block_reasons = Array.Empty<string>() }
        } });
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(820, "executor.wait_ticks")]
    [InlineData(830, "executor.traverse_connector")]
    [InlineData(1550, "executor.traverse_connector")]
    [InlineData(1600, null)]
    [InlineData(1610, null)]
    [InlineData(1700, null)]
    public async Task ShopRouteWindowRechecksCounterDeadlineWithAndWithoutSelection(int clock, string? expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var prior = CounterRoute(810);
        store.Snapshots[prior.StateHash] = prior;
        var before = await ContactPlan(http, prior, null);
        var first = Assert.Single(before.Queue["items"]!.AsArray())!.AsObject();
        var target = Assert.IsType<JsonObject>(QueueReplanFilter.ReadObjectiveContinuation(first));
        Assert.Equal("economy_sale", target["kind"]!.ToString());
        var frame = CounterRoute(clock);
        store.Snapshots[frame.StateHash] = frame;
        var options = new LiveTrainingOptions
        {
            BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseJointDailyCalendar = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, RequireExecutorFeedback = true,
            Goal = "grandpa_max_score_year3", UseDailyPlan = true, UseProductExecutor = true, UseManagedCropTeacher = true, SkipTraining = true
        };
        var selected = new SelectedQueueCandidateLock(0, "prior-route", "economy.sell_items", new(), target);
        var refresh = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, lockedPlan, locked, _) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, frame.StateHash, "grandpa.maximum_21", selected, target, null])!;
        var (_, plan, queue, ranking) = await ContactPlan(http, frame, target);
        foreach (var result in new[] { locked, queue })
        {
            if (expected is not null)
            {
                var step = Assert.Single(result["items"]!.AsArray())!.AsObject();
                Assert.Equal(expected, step["option_id"]!.ToString());
                Assert.True(JsonNode.DeepEquals(target, QueueReplanFilter.ReadObjectiveContinuation(step)));
            }
            else Assert.Empty(result["items"]!.AsArray());
        }
        if (expected is not null) return;
        if (clock >= 1700)
        {
            Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(target, ranking));
            return;
        }
        Assert.Contains("aggregate_route_gate_window_missed", lockedPlan.ToJsonString());
        Assert.Contains("aggregate_route_gate_window_missed", plan.ToJsonString());
        Assert.True(QueueReplanFilter.ShouldReleaseTimeBlockedRouteContinuation(target, ranking, queue));
    }
}
