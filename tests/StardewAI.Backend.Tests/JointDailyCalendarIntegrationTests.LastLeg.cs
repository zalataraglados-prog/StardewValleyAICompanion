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
    [Theory]
    [InlineData("ready")]
    [InlineData("progress")]
    [InlineData("first_chest")]
    [InlineData("spare_space")]
    [InlineData("late_chest")]
    [InlineData("same_tree")]
    [InlineData("move_only")]
    [InlineData("changed_frame")]
    [InlineData("broken_chain")]
    [InlineData("forced")]
    [InlineData("unknown")]
    [InlineData("late")]
    [InlineData("tired")]
    [InlineData("switched")]
    [InlineData("changed_day")]
    [InlineData("source_mismatch")]
    [InlineData("menu")]
    [InlineData("explicit")]
    public async Task NativeReturnOnlyReconsidersVerifiedLocalWorkOnTheLastLeg(string scenario)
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

        var ingress = new NativeSaveIngressRecovery();
        async Task<(JsonObject Queue, JsonObject Ranking)> Next(SnapshotEnvelope frame, bool departing = false)
        {
            store.Snapshots[frame.StateHash] = frame;
            var node = JsonSerializer.SerializeToNode(frame, Json)!.AsObject();
            var day = QueueReplanFilter.SnapshotDayKey(node);
            ingress.Refresh(day, "Farm");
            if (!departing && scenario == "source_mismatch") node["state_hash"] = "earlier";
            var (_, _, queue, ranking) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)
                method.Invoke(null, [http, options, frame.StateHash, ingress, !departing && scenario == "explicit" ? null : node, null, null])!;
            if (departing)
                ranking["global_primary_budget_recovery"] = new JsonObject { ["reason"] = scenario switch
                {
                    "forced" => "all_bound_primary_work_exceeds_daily_time_budget",
                    "unknown" => "unknown",
                    _ => NativeSaveIngressRecovery.NoWorkReason
                }};
            ingress.Observe(day, ranking, queue, departing ? node : null);
            return (queue, ranking);
        }

        static string Last(JsonObject queue) => (string)queue["items"]!.AsArray().Last()!["option_id"]!;
        Assert.Equal("executor.traverse_connector", Last((await Next(Arrival(1500, false), true)).Queue));
        var clock = scenario is "late" or "late_chest" ? 2430 : 1510;
        var current = Arrival(clock, false, scenario == "changed_day" ? 5 : 4);
        var local = current.State["current_location"].Deserialize<JsonObject>()!;
        var fixture = JsonNode.Parse(WildTreeFixture.StateJson("ready", false, false))!;
        var tree = fixture["current_location"]!["terrain_features"]!["value"]![0]!;
        tree["tile_x"] = 58;
        tree["tile_y"] = 17;
        tree["tree_chop_tool_slot_index"] = 0;
        local["terrain_features"] = fixture["current_location"]!["terrain_features"]!.DeepClone();
        local["debris"] = fixture["current_location"]!["debris"]!.DeepClone();
        current.State["current_location"] = JsonSerializer.SerializeToElement(local);
        var player = current.State["player"].Deserialize<JsonObject>()!;
        player["inventory_capacity"] = fixture["player"]!["inventory_capacity"]!.DeepClone();
        player["skills_detail"] = fixture["player"]!["skills_detail"]!.DeepClone();
        if (scenario is "first_chest" or "spare_space" or "late_chest")
        {
            var storage = JsonNode.Parse(StorageCraftFixture.StateJson)!;
            current.State["farm"] = JsonSerializer.SerializeToElement(storage["farm"]);
            var source = storage["player"]!;
            foreach (var name in new[] { "storage_crafting", "storage_placement", "inventory_capacity" })
                player[name] = source[name]!.DeepClone();
            var wood = source["inventory"]!["value"]![0]!.DeepClone();
            wood["slot_index"] = 1;
            wood["stack"] = 52;
            player["inventory"]!["value"]!.AsArray().Add(wood);
            var ingredient = player["storage_crafting"]!["value"]!["rows"]![0]!["ingredient_rows"]![0]!;
            ingredient["available_count_before_this_ingredient"] = 52;
            ingredient["reverse_slot_consumption_plan"]![0]!["slot_index"] = 1;
            if (scenario == "spare_space") player["inventory_capacity"]!["value"]!["empty_slots"] = 2;
        }
        if (scenario == "tired") player["energy"]!["value"] = 5;
        current.State["player"] = JsonSerializer.SerializeToElement(player);
        if (scenario == "switched") current.PlayerId.Value = "987";
        if (scenario == "menu")
        {
            var menus = current.State["menus"].Deserialize<JsonObject>()!;
            menus["active_menu"]!["value"]!["is_open"] = true;
            current.State["menus"] = JsonSerializer.SerializeToElement(menus);
        }
        current.StateHash = SnapshotHash.ComputeStateHash(current.State);
        var (queue, ranking) = await Next(current);
        if (scenario is "first_chest" or "spare_space" or "late_chest")
        {
            Assert.Equal(scenario switch
            {
                "first_chest" => "executor.craft_storage_item",
                "spare_space" => "executor.clear_obstacle",
                _ => "executor.traverse_connector"
            }, Last(queue));
            if (scenario == "first_chest")
            {
                Assert.Single(queue["items"]!.AsArray());
                Assert.True((bool?)ranking["homebound_work_review"]?["resume_native_save"]);
                Assert.Equal(current.StateHash, (string?)ranking["homebound_work_review"]!["source_state_hash"]);
                // An unverified or unchanged frame must not spend another 50 wood.
                Assert.Equal("executor.traverse_connector", Last((await Next(current)).Queue));
            }
            return;
        }
        if (scenario is not ("ready" or "progress" or "same_tree" or "move_only" or "changed_frame" or "broken_chain"))
        {
            Assert.Null(ranking["homebound_work_review"]);
            Assert.DoesNotContain(queue["items"]!.AsArray(), q => (string?)q!["option_id"] == "executor.clear_obstacle");
            return;
        }
        Assert.Equal("executor.clear_obstacle", Last(queue));
        Assert.True((bool?)ranking["homebound_work_review"]?["resume_native_save"]);
        if (scenario != "ready")
        {
            var before = current.StateHash;
            var id = (string)ranking["homebound_work_review"]!["selected_candidate_id"]!;
            var nextTree = local["terrain_features"]!["value"]![0]!;
            if (scenario != "same_tree") nextTree["tile_x"] = 59;
            nextTree["tree_chop_trees_chopped_before"] = 26;
            nextTree["tree_chop_trees_chopped_after"] = 27;
            current.State["current_location"] = JsonSerializer.SerializeToElement(local);
            current.StateHash = SnapshotHash.ComputeStateHash(current.State);
            var after = scenario == "changed_frame" ? "unrelated" : current.StateHash;
            var command = scenario == "move_only" ? "executor.move_to_tile" : "executor.clear_obstacle";
            ingress.ObserveLocalWork(JsonSerializer.SerializeToNode(new
            {
                source_state_hash = before, after_state_hash = after, selected_candidate_id = id,
                selected_queue_decision_complete = true, selected_candidate_completed = true, queue_progress_verified = true,
                option_id = command, status = "applied", primitive_verification_status = "verified", after_snapshot_fresh = true,
                step_results = new[] { new
                {
                    option_id = command, status = "applied", primitive_verification_status = "verified",
                    after_snapshot_fresh = true, selected_queue_candidate_completed = true, effective_selected_candidate_id = id,
                    before_state_hash = scenario == "broken_chain" ? "other" : before, after_state_hash = after
                }}
            })!.AsObject());
            if (scenario == "progress") Assert.Equal("executor.clear_obstacle", Last((await Next(current)).Queue));
        }
        Assert.Equal("executor.traverse_connector", Last((await Next(current)).Queue));
        Assert.Equal("rewards.claim_starter_gift", Last((await Next(Arrival(1600))).Queue));
        Assert.Equal("executor.sleep", Last((await Next(Arrival(1600))).Queue));
    }
}
