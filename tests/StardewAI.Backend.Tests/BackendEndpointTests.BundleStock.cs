using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope BundleStockFrame(int count, int time = 900, bool shop = false, bool stored = false)
    {
        var frame = MaterialTransferTestFixture.Snapshot(!stored);
        frame.SaveId = new() { Status = "available", Value = "test" };
        frame.PlayerId = new() { Status = "available", Value = "1" };
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        frame.State["time"] = JsonSerializer.SerializeToElement(new { time = Field(time) });
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        player["inventory"] = Field(new[] { new { slot_index = 2, item_id = "24", qualified_item_id = "(O)24",
            is_empty = false, category = -75, quality = 0, stack = count, sell_to_store_price = 17,
            sale_price = 17, can_be_shipped = true, auto_sell_protection_reasons = Array.Empty<string>() } });
        player["money"] = Field(500);
        player["energy"] = Field(200);
        player["total_money_earned"] = Field(100);
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var farm = JsonSerializer.SerializeToNode(frame.State["farm"])!;
        var stock = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]![0]!;
        stock["qualified_item_id"] = "(O)24";
        stock["stack"] = count;
        if (shop)
        {
            var chest = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![1]!["slots"]![0]!;
            chest["qualified_item_id"] = "(O)24";
            chest["stack"] = 1;
            frame.State["menus"] = JsonSerializer.SerializeToElement(new
            {
                active_menu = Field(new { is_open = true, type = "ShopMenu" }),
                sell_context = Field(new { kind = "shop_sell_context", shop_id = "SeedShop", currency = 0,
                    read_only = false, safety_timer = 0, held_item_present = false, storage_shop = false,
                    sell_percentage = 1.0, custom_on_sell_present = false, categories_to_sell = new[] { -75 },
                    tag_groups_to_sell = Array.Empty<string>() })
            });
        }
        farm["shipping_bins"] = Field(new[] { new { days_of_construction_left = 0, player_within_shipping_range = true,
            tile_x = 5, tile_y = 6, tile_width = 2, tile_height = 1, interaction_stand_tile_x = 4, interaction_stand_tile_y = 6 } });
        farm["grandpa_score"] = Field(0);
        frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var locations = JsonSerializer.SerializeToNode(frame.State["locations"])!;
        locations["route_graph"] = Field(new { edges = Array.Empty<object>() });
        locations["shops"] = Field(new { stores_closed_for_festival = false, shops = Array.Empty<object>() });
        locations["route_connectors"] = Field(new { location_id = "Farm", connectors = Array.Empty<object>() });
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(new
        {
            shipping_collection = Field(new { }),
            full_shipment_progress = Field(new { eligible_item_count = 1, items = new[] {
                new { item_id = "24", qualified_item_id = "(O)24", current_shipped_count = 0, shipped = false } } }),
            community_center = Field(new { route_state = "undecided", max_grandpa_score_route = "community_center",
                completed = false, areas_complete = new[] { false }, bundle_rows = new[] { new
                {
                    projection_status = "exact", bundle_id = 2, area_id = 0, area_complete = false,
                    complete = false, completed_ingredient_count = 0, required_slot_count = 1,
                    ingredients = new[] { new { ingredient_index = 0, item_id_or_category = "24",
                        completed = false, required_stack = 1, minimum_quality = 0 } }
                } } })
        });
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShippingReplansAgainstFreeUnitsWithoutRewritingTheReservation(bool autonomous)
    {
        SnapshotEnvelope Frame(int count, int time)
        {
            var s = BundleStockFrame(count, time);
            var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
            farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["owner_player_id"] = 1;
            s.State["farm"] = JsonSerializer.SerializeToElement(farm);
            s.StateHash = SnapshotHash.ComputeStateHash(s.State);
            return s;
        }

        var dir = Directory.CreateTempSubdirectory("shipping-replan-");
        try
        {
            var repository = new FileStrategyCommitmentRepository(dir.FullName);
            var initial = Frame(4, 900);
            var held = repository.UpsertMaterial(initial, new()
            {
                StateHash = initial.StateHash, ExpectedLedgerRevision = 0,
                ReservationId = "held", SourceDecisionId = "another", GoalId = "other", Purpose = "other work",
                NodeId = "player:1", SlotIndex = 2, QualifiedItemId = "(O)24", Quantity = 1
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
            using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IStrategyCommitmentRepository>();
                services.AddSingleton<IStrategyCommitmentRepository>(repository);
            }));
            using var client = app.CreateClient();
            const string goal = "grandpa.maximum_21";
            foreach (var (count, time) in new[] { (4, 900), (4, 910), (3, 920), (2, 930), (1, 940) })
            {
                var frame = Frame(count, time);
                app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
                using var ranked = await client.PostAsJsonAsync("/api/v1/planner/baseline/rank-options",
                    new BaselinePredictionRequest { TrainingReport = new(), StateHash = frame.StateHash,
                        GoalId = goal, PrepareGrandpaPrerequisites = autonomous });
                ranked.EnsureSuccessStatusCode();
                var result = (await ranked.Content.ReadFromJsonAsync<AvailabilityAwarePolicyPredictionEnvelope>())!;
                var offers = result.RankedEventCandidates.Where(r => r.Kind == "ship_inventory_item_to_bin" && r.Available).ToArray();
                var ledger = repository.Get(frame);
                Assert.Equal(initial.StateHash, ledger.SourceStateHash);
                Assert.Equal(held.Ledger!.Revision, ledger.Revision);
                // The autonomous plan also protects the one outstanding bundle ingredient.
                if (count <= (autonomous ? 2 : 1))
                {
                    Assert.Empty(offers);
                    continue;
                }
                Assert.True(offers.Length == 1, $"Expected one shipment at {time}, stack {count}.");
                using var compiled = await client.PostAsJsonAsync("/api/v1/planner/daily-plan/compile",
                    new DailyPlanCompileRequest { StateHash = frame.StateHash, GoalId = goal,
                        UseJointCalendar = true, CompileActionQueue = true, RankedEventCandidates = offers });
                compiled.EnsureSuccessStatusCode();
                var queue = (await compiled.Content.ReadFromJsonAsync<JsonObject>())!["action_queue"]!;
                Assert.Equal("pending", queue["status"]!.ToString());
                Assert.Contains(queue["items"]!.AsArray(), i => i!["option_id"]!.ToString() == "executor.ship_inventory_item_to_bin");
            }
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BundleStockIsScopedToAutonomousTradeAndRecheckedOnLiveDispatch(bool shop)
    {
        var repository = new InMemoryStrategyCommitmentRepository();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(repository);
        }));
        using var client = app.CreateClient();
        var kind = shop ? "sell_shop_item" : "ship_inventory_item_to_bin";
        var single = BundleStockFrame(1, shop: shop);
        var spare = BundleStockFrame(2, shop: shop, stored: shop);
        var later = BundleStockFrame(2, 910, shop, stored: shop);
        var lost = shop ? BundleStockFrame(2, shop: true) : single;
        var larger = BundleStockFrame(3, shop: shop, stored: shop);
        var drifted = BundleStockFrame(2, shop: shop, stored: shop);
        drifted.State["player"] = single.State["player"];
        drifted.StateHash = SnapshotHash.ComputeStateHash(drifted.State);
        foreach (var snapshot in new[] { single, spare, later, lost, larger, drifted })
            app.Services.GetRequiredService<StateStore>().Snapshots[snapshot.StateHash] = snapshot;

        async Task<PolicyEventCandidatePrediction[]> Rank(SnapshotEnvelope source, bool prepare, string goal = "grandpa.maximum_21")
        {
            using var response = await client.PostAsJsonAsync("/api/v1/planner/baseline/rank-options",
                new BaselinePredictionRequest { TrainingReport = new(), StateHash = source.StateHash,
                    GoalId = goal, PrepareGrandpaPrerequisites = prepare });
            response.EnsureSuccessStatusCode();
            var result = (await response.Content.ReadFromJsonAsync<AvailabilityAwarePolicyPredictionEnvelope>())!;
            return result.RankedEventCandidates.Where(r => r.Kind == kind).ToArray();
        }
        var manual = Assert.Single(await Rank(single, false));
        if (!shop) Assert.True(manual.FullShipmentContributes);
        Assert.Single(await Rank(single, true, "goal.economy.complete_full_shipment"));
        Assert.Empty(await Rank(single, true));
        Assert.Empty(await Rank(lost, true));
        Assert.Empty(await Rank(drifted, true));
        var rows = await Rank(spare, true);
        Assert.Contains(Assert.Single(rows).Parameters, p => p.Name == TeacherBundleTrade.Marker);
        using var compiled = await client.PostAsJsonAsync("/api/v1/planner/daily-plan/compile",
            new DailyPlanCompileRequest { StateHash = spare.StateHash, GoalId = "grandpa.maximum_21",
                UseJointCalendar = true, CompileActionQueue = true, RankedEventCandidates = rows });
        compiled.EnsureSuccessStatusCode();
        var queue = (await compiled.Content.ReadFromJsonAsync<JsonObject>())!["action_queue"]!;
        var item = Assert.Single(queue["items"]!.AsArray().Where(i =>
            i!["option_id"]!.ToString() == "executor." + kind))!.AsObject();
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", throwOnError: true)!;
        var method = program.GetMethod("ReadDispatchReadinessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<bool> Ready(SnapshotEnvelope current)
        {
            var result = await (Task<JsonObject?>)method.Invoke(null, new object[] {
                client, new LiveTrainingOptions { BackendUrl = client.BaseAddress!.ToString().TrimEnd('/') },
                item, current.StateHash, queue["queue_id"]!.GetValue<string>() })!;
            Assert.NotNull(result);
            return result!["ready"]!.GetValue<bool>();
        }
        Assert.True(await Ready(spare));
        Assert.True(await Ready(later));
        Assert.Equal(!shop, await Ready(larger));
        Assert.False(await Ready(lost));
        Assert.False(await Ready(drifted));
        repository.Get(spare).Revision++;
        Assert.False(await Ready(spare));
        using var stale = await client.PostAsJsonAsync("/api/v1/planner/daily-plan/compile",
            new DailyPlanCompileRequest { StateHash = spare.StateHash, GoalId = "grandpa.maximum_21",
                UseJointCalendar = true, CompileActionQueue = true, RankedEventCandidates = rows });
        stale.EnsureSuccessStatusCode();
        Assert.Contains("teacher_bundle_trade_changed", await stale.Content.ReadAsStringAsync());
    }
}
