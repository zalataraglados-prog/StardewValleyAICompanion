using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    internal static SnapshotEnvelope Arrival(int time, bool inside = true, int day = 4)
    {
        var source = Evening(time, home: inside);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var clock = source.State["time"].Deserialize<JsonObject>()!;
        clock["day"] = Field(day);
        clock["season"] = Field("spring");
        clock["year"] = Field(1);
        source.State["time"] = JsonSerializer.SerializeToElement(clock);
        var local = source.State["current_location"].Deserialize<JsonObject>()!;
        if (!inside) local["terrain_features"] = Field(Array.Empty<object>());
        local["starter_gift_claim"] = inside ? Field(new
        {
            status = "ready", location_id = "FarmHouse", is_farmhouse = true, farmhouse_owned_by_current_player = true,
            exact_starter_gift_present = true, inventory_accepts_all_outputs = true, expected_quest_present_before = false,
            expected_quest_present_after = true, expected_quest_id = "6", content_slot_count = 1, farm_type = 0,
            target_tile_x = 5, target_tile_y = 6, target_runtime_type = "StardewValley.Objects.Chest", qualified_item_id = "(BC)130",
            expected_output_items_json = "[{\"qualifiedItemId\":\"(O)472\",\"quantity\":15,\"quality\":0}]",
            stand_tiles = new[] { new { tile_x = 5, tile_y = 7, on_map = true, collision_blocked = false, available = true } },
            interaction_kind = "location_object", expected_action_type = "StarterGiftChest",
            native_contract = "starter-test", projection_fingerprint = "present"
        }) : Field(new { status = "not_current_farmhouse", location_id = "Farm" });
        source.State["current_location"] = JsonSerializer.SerializeToElement(local);
        source.SaveId = new() { Status = FieldStatus.Available, Value = "Farm" };
        source.PlayerId = new() { Status = FieldStatus.Available, Value = "123" };
        source.StateHash = SnapshotHash.ComputeStateHash(source.State);
        return source;
    }

    [Theory]
    [InlineData(1200, "ready")]
    [InlineData(2000, "ready")]
    [InlineData(2350, "late")]
    [InlineData(1200, "explicit_save")]
    [InlineData(1200, "native_home_action_selected")]
    [InlineData(1200, "all_bound_primary_work_exceeds_daily_time_budget")]
    [InlineData(1200, "different_player")]
    [InlineData(1200, "other_house")]
    [InlineData(1200, "full")]
    [InlineData(1200, "claimed")]
    [InlineData(1200, "stale")]
    [InlineData(1200, "changed_snapshot")]
    [InlineData(1200, "unreadable")]
    [InlineData(1200, "no_energy")]
    [InlineData(1200, "day_changed")]
    public async Task HomeArrivalKeepsSleepAfterOneBoundedIndoorReview(int time, string scenario)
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
            Root = Path.Combine(Path.GetTempPath(), "home-arrival"), RunId = "client", Goal = "grandpa.maximum_21",
            BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseDailyPlan = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true, RequireNativeSaveBoundary = true
        };
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var method = program.GetMethod("BuildNativeSaveBoundaryQueueAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var daily = program.GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var ingress = new NativeSaveIngressRecovery();
        async Task<string> Select(SnapshotEnvelope frame, string? reason = null, bool explicitSave = false,
            bool changedSnapshot = false)
        {
            store.Snapshots[frame.StateHash] = frame;
            var node = JsonSerializer.SerializeToNode(frame, Json)!.AsObject();
            if (changedSnapshot) node["state_hash"] = "previous";
            var day = QueueReplanFilter.SnapshotDayKey(node);
            ingress.Refresh(day, (string)node["state"]!["player"]!["location_id"]!["value"]!);
            var autonomous = reason != null && scenario == "ready";
            var result = autonomous
                ? daily.Invoke(null, [http, options, frame.StateHash, Array.Empty<JsonObject>(),
                    null, null, null, null, null, null, false, null, null])
                : method.Invoke(null, [http, options, frame.StateHash, ingress, explicitSave ? null : node, null, null]);
            var (_, plan, queue, ranking) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)result!;
            Assert.True((string?)queue["status"] == "pending", plan.ToJsonString() + queue.ToJsonString());
            if (autonomous)
                Assert.Equal(reason, (string?)ranking["global_primary_budget_recovery"]?["reason"]);
            else if (reason is not null)
                ranking["global_primary_budget_recovery"] = new JsonObject { ["reason"] = reason };
            ingress.Observe(day, ranking, queue, reason is null ? null : node);
            var item = Assert.Single(queue["items"]!.AsArray())!;
            var id = (string)item["option_id"]!;
            if (id == "rewards.claim_starter_gift")
            {
                Assert.True(Dispatch(item.Deserialize<StardewAI.Contracts.Execution.ActionQueueItem>(Json)!, time, false));
                Assert.True((bool?)ranking["home_arrival_review"]?["resume_native_save"]);
                Assert.Equal("claim_starter_gift", (string?)Assert.Single(plan["steps"]!.AsArray())!["kind"]);
            }
            return id;
        }

        var source = Arrival(time, day: scenario == "day_changed" ? 5 : 4);
        var outside = Arrival(time, false);
        var trigger = scenario is "native_home_action_selected" or "all_bound_primary_work_exceeds_daily_time_budget"
            ? scenario : NativeSaveIngressRecovery.NoWorkReason;
        Assert.Equal("executor.traverse_connector", await Select(outside, trigger));
        Assert.Equal("executor.traverse_connector", await Select(outside));

        var local = source.State["current_location"].Deserialize<JsonObject>()!;
        var gift = local["starter_gift_claim"]!;
        switch (scenario)
        {
            case "other_house": gift["value"]!["farmhouse_owned_by_current_player"] = false; break;
            case "full": gift["value"]!["inventory_accepts_all_outputs"] = false; break;
            case "claimed": gift["value"]!["status"] = "absent_or_already_claimed"; break;
            case "unreadable": gift["status"] = "unavailable"; break;
            case "different_player": source.PlayerId.Value = "456"; break;
            case "no_energy":
                var player = source.State["player"].Deserialize<JsonObject>()!;
                player["energy"]!["value"] = 0;
                source.State["player"] = JsonSerializer.SerializeToElement(player);
                break;
        }
        source.State["current_location"] = JsonSerializer.SerializeToElement(local);
        source.StateHash = SnapshotHash.ComputeStateHash(source.State);
        if (scenario == "stale") source.StateHash = "old-state";
        Assert.Equal(scenario == "ready" ? "rewards.claim_starter_gift" : "executor.sleep",
            await Select(source, explicitSave: scenario == "explicit_save", changedSnapshot: scenario == "changed_snapshot"));

        // A refused attempt can return the identical source; a completion may
        // remove the gift. Neither case permits another operation before sleep.
        Assert.Equal("executor.sleep", await Select(Arrival(time)));
        if (scenario != "ready") return;
        Assert.Equal("executor.traverse_connector", await Select(outside, trigger));
        Assert.Equal("executor.sleep", await Select(Arrival(time)));
        Assert.Equal("executor.traverse_connector", await Select(Arrival(time, false, 5), trigger));
        Assert.Equal("rewards.claim_starter_gift", await Select(Arrival(time, day: 5)));
    }
}
