using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ManagedTradeFrame(string kind, bool held)
    {
        if (kind == "ship") return BundleStockFrame(held ? 1 : 2);
        if (kind == "sell") return BundleStockFrame(2, shop: true, stored: !held);
        if (kind == "gift") return ArrivalWithGift(held ? 1 : 2);
        var frame = CounterRoute(900);
        if (held)
        {
            frame.State["world_progress"] = BundleStockFrame(2).State["world_progress"];
            frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        }
        return frame;
    }

    private static LiveTrainingOptions JointStockOptions(HttpClient http, bool global = true) => new()
    {
        Root = Path.Combine(Path.GetTempPath(), "managed-stock"), RunId = "test", Goal = "grandpa_max_score_year3",
        BackendUrl = http.BaseAddress!.ToString().TrimEnd('/'), UseDailyPlan = true, UseJointDailyCalendar = true,
        ContinueGlobalDailyPlanAfterCropTeacherRun = global, UseManagedCropTeacher = true,
        UseProductExecutor = true, SkipTraining = true
    };

    private static async Task<JsonObject> JointStockRank(HttpClient http, LiveTrainingOptions options, SnapshotEnvelope frame)
    {
        var daily = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Func<DailyPlanCompileRequest, DailyPlanCompileRequest> compose = input => input;
        var (_, _, _, ranking) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)daily.Invoke(null,
            [http, options, frame.StateHash, Array.Empty<JsonObject>(), null, null, "", "", null, null, false, null, compose])!;
        return ranking;
    }

    [Fact]
    public async Task ManagedJointDevelopmentStockIsNotAnUnboundMoneySource()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var frame = BundleStockFrame(1);
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        var stock = player["inventory"]!["value"]![0]!;
        stock["category"] = -16;
        stock["item_id"] = "388";
        stock["qualified_item_id"] = "(O)388";
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var farm = frame.State["farm"].Deserialize<JsonObject>()!;
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]![0]!["qualified_item_id"] = "(O)388";
        frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        async Task<bool> Offers(LiveTrainingOptions options) =>
            (await JointStockRank(http, options, frame))["ranked_event_candidates"]!.AsArray()
                .Any(row => (string?)row!["option_id"] == "economy.ship_items");
        Assert.False(await Offers(JointStockOptions(http)));
        var scoped = JointStockOptions(http);
        scoped.DailyPlanCandidateOptionIds = ["economy.ship_items"];
        Assert.True(await Offers(scoped));
    }

    [Theory]
    [InlineData("complete_full_shipment", 1)]
    [InlineData("earn_money", 0)]
    [InlineData("", 0)]
    public void ManagedTradeLockCannotAcquireFirstShipmentAuthority(string direction, int expected)
    {
        const string option = "economy.ship_items";
        var original = new JsonObject { ["candidate_id"] = "deposit", ["option_id"] = option,
            ["parameters"] = new JsonArray(new JsonObject { ["name"] = "grandpa_direction_id", ["value"] = direction }) };
        var locked = new SelectedQueueCandidateLock(0, "deposit", option, original, null);
        JsonObject Refresh(string id) => new() { ["candidate_id"] = id, ["option_id"] = option,
            ["parameters"] = new JsonArray(new JsonObject { ["name"] = "teacher_first_shipment_only", ["value"] = "true" }) };
        var fresh = new JsonArray(Refresh("deposit"), Refresh("another-deposit"));
        Assert.Equal(expected, CropTeacherSharedCandidateSelection.FilterMaterializedCandidates(fresh, locked).Count);
    }

    [Theory]
    [InlineData("ship", "economy.ship_items")]
    [InlineData("sell", "economy.sell_items")]
    [InlineData("route", "economy.sell_items")]
    [InlineData("gift", "social.gift_npc")]
    public async Task ManagedJointOptionalWorkProtectsStockWithoutChangingExplicitWork(string kind, string option)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var held = ManagedTradeFrame(kind, true);
        var spare = ManagedTradeFrame(kind, false);
        store.Snapshots[held.StateHash] = held;
        store.Snapshots[spare.StateHash] = spare;
        IEnumerable<JsonObject> Offers(JsonObject ranking) => ranking["ranked_event_candidates"]!.AsArray()
            .OfType<JsonObject>().Where(row => (string?)row["option_id"] == option);
        Assert.NotEmpty(Offers(await JointStockRank(http, JointStockOptions(http, global: false), held)));
        var global = JointStockOptions(http);
        Assert.Empty(Offers(await JointStockRank(http, global, held)));
        var available = Assert.Single(Offers(await JointStockRank(http, global, spare)));
        if (kind == "route") Assert.Equal("route_connector_tile", (string?)available["kind"]);
        else Assert.Contains(TeacherBundleTrade.Marker, available.ToJsonString());
        if (kind == "gift") Assert.Null(available["allowed_now"]);
    }

    [Theory]
    [InlineData("ship", "economy.ship_items")]
    [InlineData("sell", "economy.sell_items")]
    [InlineData("route", "economy.sell_items")]
    public async Task ManagedTradeLockRechecksSupplyAtTheSameEndpoint(string kind, string option)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var held = ManagedTradeFrame(kind, true);
        var spare = ManagedTradeFrame(kind, false);
        store.Snapshots[held.StateHash] = held;
        store.Snapshots[spare.StateHash] = spare;
        var options = JointStockOptions(http);
        var original = await JointStockRank(http, options, spare);
        var offer = Assert.Single(original["ranked_event_candidates"]!.AsArray().OfType<JsonObject>(),
            row => (string?)row["option_id"] == option);
        var selected = new SelectedQueueCandidateLock(0, offer["candidate_id"]!.ToString(), option, offer, null);
        var refresh = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<(JsonObject, JsonObject, JsonObject, JsonObject)> Refresh(SnapshotEnvelope frame, bool global = true) =>
            await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
                [http, JointStockOptions(http, global), frame.StateHash, "goal.economy.earn_money", selected, null, true])!;
        var (_, _, _, manual) = await Refresh(held, global: false);
        Assert.Equal(1, (int?)manual["selected_candidate_count"]);
        var (_, _, denied, evidence) = await Refresh(held);
        Assert.Equal(0, (int?)evidence["selected_candidate_count"]);
        Assert.Empty(denied["items"]!.AsArray());
        var (_, _, allowed, restored) = await Refresh(spare);
        Assert.Equal(1, (int?)restored["selected_candidate_count"]);
        Assert.NotEmpty(allowed["items"]!.AsArray());
    }
}
