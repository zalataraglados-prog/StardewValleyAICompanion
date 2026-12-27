using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    private static SnapshotEnvelope WateringFrame(int time, int? water, bool dry = true, bool bottomless = false)
    {
        var frame = Arrival(time, inside: false);
        static JsonNode F(object value) => JsonSerializer.SerializeToNode(new { status = "available", value,
            read_at_tick = 1, confidence = 1, source = new { kind = "game_object", path = "test" }, adapter = "test" })!;
        var clock = frame.State["time"].Deserialize<JsonObject>()!;
        clock["weather"] = F("sun");
        frame.State["time"] = JsonSerializer.SerializeToElement(clock);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["money"] = F(0);
        player["total_money_earned"] = F(100);
        player["inventory"] = F(new[] { new { slot_index = 0, item_id = "723", qualified_item_id = "(O)723",
            is_empty = false, stack = 1, quality = 0, sell_to_store_price = 40, can_be_shipped = true,
            auto_sell_protection_reasons = Array.Empty<string>() } });
        if (water.HasValue)
            player["inventory"]!["value"]!.AsArray().Add(new JsonObject { ["slot_index"] = 1,
                ["qualified_item_id"] = "(T)WateringCan", ["runtime_type"] = "StardewValley.Tools.WateringCan", ["stack"] = 1 });
        player["watering_can_state"] = water.HasValue ? F(new
        {
            projection_status = "exact_vanilla_power_zero", runtime_type = "StardewValley.Tools.WateringCan",
            slot_index = 1, water_left = water.Value, capacity = 40, is_bottomless = bottomless,
            energy_cost_per_power_zero_action = 2
        }) : F(new { projection_status = "watering_can_missing" });
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var local = frame.State["current_location"].Deserialize<JsonObject>()!;
        local["crops"] = F(new[] { new { tile_x = 57, tile_y = 16, needs_watering = dry, ready_for_harvest = false } });
        local["planting_context"] = F(new { hoe_dirt_tiles = Array.Empty<object>() });
        frame.State["current_location"] = JsonSerializer.SerializeToElement(local);
        frame.State["farm"] = JsonSerializer.SerializeToElement(new { grandpa_score = F(0),
            shipping_bins = F(new[] { new { tile_x = 59, tile_y = 16, tile_width = 2, tile_height = 1,
                interaction_stand_tile_x = 58, interaction_stand_tile_y = 16, days_of_construction_left = 0,
                player_within_shipping_range = true } }) });
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(new { shipping_collection = F(new { }),
            full_shipment_progress = F(new { eligible_item_count = 1, items = new[] {
                new { item_id = "723", qualified_item_id = "(O)723", current_shipped_count = 0, shipped = false } } }) });
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Fact]
    public void MissingCanBlocksWateringProbeAndRecompilationWithoutClearingTheCrop()
    {
        var missing = WateringFrame(1000, null);
        var full = WateringFrame(1000, 40);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var options = StageOneDailyMaintenancePreemptionPolicy.CandidateOptionIds.ToArray();
        var ranked = new EventCandidateRanker().Rank(new(), evaluator.Evaluate(full, options));
        var water = Assert.Single(ranked.Where(c => c.Kind == "water_crop_tile"));
        var compiler = new ActionQueueCompiler();
        var plan = new DailyPlanCompiler().Compile([water], full.StateHash);
        Assert.Equal("pending", compiler.Compile(plan, full).Status);
        var probe = Assert.Single(evaluator.Evaluate(missing, options).Options
            .SelectMany(o => o.EventCandidates).Where(c => c.Kind == "water_crop_tile"));
        Assert.False(probe.Available);
        Assert.Contains("watering_can_missing", probe.BlockReasons);
        plan.StateHash = missing.StateHash;
        var blocked = compiler.Compile(plan, missing);
        Assert.Equal("blocked", blocked.Status);
        Assert.Contains("watering_can_missing", blocked.Items.SelectMany(i => i.BlockingReasons));
        Assert.Empty(ScheduleClose(missing, water).Steps);
        Assert.True(missing.State["current_location"].GetProperty("crops").GetProperty("value")[0]
            .GetProperty("needs_watering").GetBoolean());
    }

    [Fact]
    public void RemainingWateringTileUsesCurrentToolAndCropEvenWhenTheQueuePredatesTheFirstSwing()
    {
        SnapshotEnvelope Tiles(bool firstDry, int? left)
        {
            var frame = WateringFrame(1000, left, firstDry);
            var local = frame.State["current_location"].Deserialize<JsonObject>()!;
            local["crops"]!["value"]!.AsArray().Add(new JsonObject { ["tile_x"] = 58, ["tile_y"] = 15,
                ["needs_watering"] = true, ["ready_for_harvest"] = false });
            frame.State["current_location"] = JsonSerializer.SerializeToElement(local);
            frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
            return frame;
        }

        var initial = Tiles(true, 40);
        var first = Work("first", 1, 85);
        var second = Work("second", 2, 85);
        first.OptionId = second.OptionId = "farm.maintain_crops";
        (first.TileX, first.TileY) = (57, 16);
        (second.TileX, second.TileY) = (58, 15);
        var queue = new ActionQueueCompiler().Compile(ScheduleClose(initial, first, second), initial);
        Assert.Equal("pending", queue.Status);
        Assert.Equal(2, queue.Items.Length);
        var guard = new ActionQueueDispatchReadinessService();
        bool Ready(ActionQueueItem item, SnapshotEnvelope frame) =>
            guard.Evaluate(queue, item, new(), frame.StateHash, frame).Ready;
        var after = Tiles(false, 39);
        Assert.False(Ready(queue.Items[0], after));
        Assert.True(Ready(queue.Items[1], after));
        Assert.False(Ready(queue.Items[1], Tiles(false, null)));
        var legacy = after.State["player"].Deserialize<JsonObject>()!;
        legacy.Remove("watering_can_state");
        after.State["player"] = JsonSerializer.SerializeToElement(legacy);
        after.StateHash = SnapshotHash.ComputeStateHash(after.State);
        Assert.True(Ready(queue.Items[1], after));
    }

    [Fact]
    public async Task GlobalWateringYieldsToShippingOnlyWhileTheToolIsMissing()
    {
        using var factory = new WebApplicationFactory<global::Program>();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new BackendEndpointTests.InMemoryStrategyCommitmentRepository());
        }));
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var options = new LiveTrainingOptions
        {
            Root = Path.Combine(Path.GetTempPath(), "watering"), RunId = "client", Goal = "grandpa.maximum_21",
            BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseDailyPlan = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true, RequireNativeSaveBoundary = true
        };
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var daily = program.GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var dispatch = program.GetMethod("ReadDispatchReadinessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<JsonObject> Build(SnapshotEnvelope frame, string expected)
        {
            store.Snapshots[frame.StateHash] = frame;
            var snapshot = JsonSerializer.SerializeToNode(frame, Json)!.AsObject();
            var maintain = StageOneDailyMaintenancePreemptionPolicy.Evaluate(snapshot).ShouldPreempt;
            var (_, plan, queue, ranking) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)daily.Invoke(null,
                [http, options, frame.StateHash, Array.Empty<JsonObject>(),
                    maintain ? StageOneDailyMaintenancePreemptionPolicy.CandidateOptionIds : null, null,
                    maintain ? StageOneDailyMaintenancePreemptionPolicy.CandidateKind : null,
                    null, null, null, false, null, null])!;
            Assert.True((string?)queue["status"] == "pending", plan.ToJsonString() + ranking["goal_resolution"]?.ToJsonString());
            Assert.Equal(expected, (string?)queue["items"]![0]!["option_id"]);
            return queue;
        }

        const string water = "executor.water_crop";
        const string ship = "executor.ship_inventory_item_to_bin";
        var original = await Build(WateringFrame(950, 40), water);
        async Task<bool> Ready(SnapshotEnvelope frame)
        {
            store.Snapshots[frame.StateHash] = frame;
            var response = await (Task<JsonObject?>)dispatch.Invoke(null,
                [http, options, original["items"]![0], frame.StateHash, (string)original["queue_id"]!])!;
            Assert.NotNull(response);
            return (bool)response["ready"]!;
        }
        Assert.True(await Ready(WateringFrame(950, 40)));
        await Build(WateringFrame(1000, null, dry: false), ship);
        foreach (var time in new[] { 1000, 1010, 1020 })
        {
            var missing = WateringFrame(time, null);
            Assert.False(await Ready(missing));
            await Build(missing, ship);
        }
        await Build(WateringFrame(1030, 40), water);
        await Build(WateringFrame(1040, 0), water);
        Assert.True(await Ready(WateringFrame(1040, 0)));
        await Build(WateringFrame(1050, 0, bottomless: true), water);
        Assert.False(await Ready(WateringFrame(1100, 40, dry: false)));
        SnapshotEnvelope WithSources(int left, params int[] xs)
        {
            var frame = WateringFrame(1100, left);
            var locations = frame.State["locations"].Deserialize<JsonObject>()!;
            var grid = locations["collision_grid"]!["value"]!;
            grid["watering_can_refill_tile_indices"] = JsonSerializer.SerializeToNode(
                xs.Select(x => 16 * (int)grid["width"]! + x));
            frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
            frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
            return frame;
        }
        await Build(WithSources(0), ship);
        await Build(WithSources(1), water);
        var needsRefill = WithSources(0, 69);
        Assert.False(await Ready(needsRefill));
        original = await Build(needsRefill, water);
        Assert.True(await Ready(needsRefill));
        Assert.False(await Ready(WithSources(0, 76)));
        Assert.False(await Ready(WithSources(0)));
    }
}
