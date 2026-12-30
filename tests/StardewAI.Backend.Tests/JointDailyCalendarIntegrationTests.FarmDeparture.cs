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
    private static SnapshotEnvelope HarvestAtHome(string scenario)
    {
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var source = Arrival(scenario == "late" ? 1850 : 600);
        var local = source.State["current_location"].Deserialize<JsonObject>()!;
        local["crops"] = Field(Array.Empty<object>());
        if (scenario != "existing_work")
            local["starter_gift_claim"]!["value"]!["status"] = "absent_or_already_claimed";
        source.State["current_location"] = JsonSerializer.SerializeToElement(local);
        var player = source.State["player"].Deserialize<JsonObject>()!;
        var empty = scenario == "full" ? 0 : 1;
        player["inventory_capacity"] = Field(new { has_empty_slot = empty > 0, empty_slots = empty });
        source.State["player"] = JsonSerializer.SerializeToElement(player);
        var farm = new JsonObject
        {
            ["farm_identity"] = Field(new { location_id = "Farm", is_farm = true }),
            ["crops"] = Field(new[] { new
            {
                location_id = scenario == "elsewhere" ? "Greenhouse" : "Farm", tile_x = 70, tile_y = 17,
                is_garden_pot = false, dead = scenario == "dead", ready_for_harvest = scenario != "growing",
                harvest_method = scenario == "tool" ? "Scythe" : "Grab", forage_crop = false,
                harvest_item_projection_status = scenario == "unresolved_item" ? "unknown" : "exact_from_live_index_of_harvest",
                harvest_outcome_resolved = scenario != "unknown", harvest_item_id = "24", harvest_item_qualified_id = "(O)24"
            } })
        };
        if (scenario == "missing") farm["crops"]!["status"] = "unavailable";
        source.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var locations = source.State["locations"].Deserialize<JsonObject>()!;
        locations["route_connectors"] = Field(new { location_id = scenario == "wrong_source" ? "Farm" : "FarmHouse", connectors = new[] {
            new { kind = "warp", tile_x = 3, tile_y = 12, target_location = "Farm", target_x = 64, target_y = 15,
                resolved = scenario != "unresolved" } } });
        if (scenario == "no_return") locations["route_graph"]!["value"]!["edges"] = new JsonArray();
        if (scenario != "no_exit")
            locations["route_graph"]!["value"]!["edges"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
            {
                kind = "warp", from_location = "FarmHouse", from_x = 3, from_y = 12, target_location = "Farm",
                target_x = 64, target_y = 15, resolved = true
            }));
        if (scenario == "wall")
            locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
                Enumerable.Range(0, 100).Select(x => new { tile_x = x, tile_y = 10, collision_blocked = true }));
        source.State["locations"] = JsonSerializer.SerializeToElement(locations);
        source.StateHash = SnapshotHash.ComputeStateHash(source.State);
        return source;
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("growing")]
    [InlineData("dead")]
    [InlineData("elsewhere")]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("tool")]
    [InlineData("full")]
    [InlineData("unresolved")]
    [InlineData("wall")]
    [InlineData("no_exit")]
    [InlineData("no_return")]
    [InlineData("late")]
    [InlineData("wrong_source")]
    [InlineData("unresolved_item")]
    [InlineData("existing_work")]
    [InlineData("non_global")]
    [InlineData("explicit")]
    [InlineData("save")]
    [InlineData("stale")]
    public async Task NoWorkSleepCanYieldOnlyOneFreshFarmConnector(string scenario)
    {
        using var factory = new WebApplicationFactory<global::Program>();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new BackendEndpointTests.InMemoryStrategyCommitmentRepository());
        }));
        using var http = app.CreateClient();
        var frame = HarvestAtHome(scenario);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var current = JsonSerializer.SerializeToNode(frame, Json)!.AsObject();
        var options = new LiveTrainingOptions
        {
            Root = Path.Combine(Path.GetTempPath(), "home-harvest"), RunId = "client", Goal = "grandpa.maximum_21",
            BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseDailyPlan = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true, RequireNativeSaveBoundary = true
        };
        var type = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var daily = type.GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var proposed = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)daily.Invoke(null,
            [http, options, frame.StateHash, Array.Empty<JsonObject>(), null, null, null, null, null, null, false, null, null])!;
        if (scenario == "existing_work")
            Assert.Equal("rewards.claim_starter_gift", (string?)Assert.Single(proposed.Item3["items"]!.AsArray())!["option_id"]);
        else
        {
            Assert.Equal("executor.sleep", (string?)Assert.Single(proposed.Item3["items"]!.AsArray())!["option_id"]);
            Assert.Equal(NativeSaveIngressRecovery.NoWorkReason, (string?)proposed.Item4["global_primary_budget_recovery"]?["reason"]);
        }
        var ingress = new NativeSaveIngressRecovery();
        ingress.Refresh(QueueReplanFilter.SnapshotDayKey(current), "FarmHouse");
        if (scenario == "explicit") options.DailyPlanCandidateKind = "claim_starter_gift";
        if (scenario == "non_global") options.ContinueGlobalDailyPlanAfterCropTeacherRun = false;
        if (scenario == "save") proposed.Item4["global_primary_budget_recovery"]!["reason"] = "native_home_action_selected";
        if (scenario == "stale") current["state_hash"] = "previous";
        var review = type.GetMethod("ReviewFarmDepartureAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Task<(JsonObject, JsonObject, JsonObject, JsonObject)> Choose() =>
            (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)review.Invoke(null, [http, options, current, ingress, proposed])!;
        var (_, plan, queue, rank) = await Choose();
        if (scenario != "ready")
        {
            Assert.Same(proposed.Item3, queue);
            return;
        }
        var item = Assert.Single(queue["items"]!.AsArray())!.AsObject();
        Assert.Equal("executor.traverse_connector", (string?)item["option_id"]);
        Assert.Equal("traverse_connector", (string?)Assert.Single(plan["steps"]!.AsArray())!["kind"]);
        Assert.True(QueueReplanFilter.RequiresFreshSnapshotReplan(item));
        Assert.NotNull(rank["farm_harvest_departure"]);
        Assert.Null(rank["global_primary_budget_recovery"]);
        ingress.Refresh(QueueReplanFilter.SnapshotDayKey(current), "Farm");
        ingress.Refresh(QueueReplanFilter.SnapshotDayKey(current), "FarmHouse");
        Assert.Same(proposed.Item3, (await Choose()).Item3);
    }
}
