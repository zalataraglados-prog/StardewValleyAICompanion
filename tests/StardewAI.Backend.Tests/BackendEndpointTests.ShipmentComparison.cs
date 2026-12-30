using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("global", true)]
    [InlineData("managed", true)]
    [InlineData("no_history", false)]
    [InlineData("scoped", false)]
    [InlineData("not_global", false)]
    public async Task ShipmentComparisonUsesExistingRankingTripOnlyForGlobalWork(string mode, bool expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        var frame = BundleStockFrame(2);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        using var transport = new ShipmentComparisonTransport(app.Server.CreateHandler());
        using var http = new HttpClient(transport) { BaseAddress = new Uri("http://test") };
        var options = JointStockOptions(http, mode != "not_global");
        if (mode == "scoped") options.DailyPlanCandidateOptionIds = ["economy.ship_items"];
        JsonObject[] history = mode == "no_history" ? [] : [new()
        {
            ["kind"] = "economy_shipping", ["option_id"] = "economy.ship_items",
            ["qualified_item_id"] = "(O)24", ["slot_index"] = "7"
        }];
        Func<DailyPlanCompileRequest, DailyPlanCompileRequest>? compose = mode == "managed" ? r => r : null;
        var daily = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        await (Task)daily.Invoke(null,
            [http, options, frame.StateHash, history, null, null, null, null, null, null, false, null, compose])!;

        Assert.Equal(["rank-options", "compile"], transport.Calls);
        var request = Assert.IsType<JsonObject>(transport.Ranking);
        Assert.Equal(frame.StateHash, request["state_hash"]!.ToString());
        Assert.True(JsonNode.DeepEquals(expected ? JsonSerializer.SerializeToNode(history) : null,
            request["local_work_suppressions"]));
        Assert.Null(request["review_suppressed_income"]);
    }

    [Theory]
    [InlineData("ordinary", true)]
    [InlineData("break_even", false)]
    [InlineData("managed_close", false)]
    [InlineData("homebound", false)]
    [InlineData("locked", false)]
    public async Task OnlyExhaustedAutonomousIncomeCanRequestCropReviewOnExistingRetry(string mode, bool review)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        var frame = BundleStockFrame(2);
        using var sample = SampleSnapshotContent();
        var facts = (await sample.ReadFromJsonAsync<SnapshotEnvelope>())!.State;
        foreach (var key in new[] { "time", "quests", "npcs" })
            frame.State[key] = facts[key];
        var progress = frame.State["world_progress"].Deserialize<JsonObject>()!;
        foreach (var field in facts["world_progress"].EnumerateObject())
            progress[field.Name] = JsonSerializer.SerializeToNode(field.Value);
        var shipped = progress["full_shipment_progress"]!["value"]!["items"]![0]!;
        shipped["shipped"] = true;
        shipped["current_shipped_count"] = 1;
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        var player = facts["player"].Deserialize<JsonObject>()!;
        foreach (var field in frame.State["player"].EnumerateObject())
            player[field.Name] = JsonSerializer.SerializeToNode(field.Value);
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        using var transport = new ShipmentComparisonTransport(app.Server.CreateHandler());
        using var http = new HttpClient(transport) { BaseAddress = new Uri("http://test") };
        var options = JointStockOptions(http);
        JsonObject[] history = [new()
        {
            ["kind"] = "economy_purchase", ["option_id"] = "economy.buy_supplies", ["qualified_item_id"] = "(O)24",
            ["verified_purchase"] = new JsonObject { ["paid"] = mode == "break_even" ? 17L : 18L, ["gained"] = 1L }
        }];
        var daily = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromDailyPlanExcludingDirectionsAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var args = daily.GetParameters().Select(p => p.Name switch
        {
            "http" => http, "options" => options, "stateHash" => frame.StateHash,
            "suppressedObjectiveContinuations" => history, "managedCloseReview" => mode == "managed_close",
            "homeboundMap" when mode == "homebound" => "Farm",
            "activeObjectiveContinuation" when mode == "locked" => history[0],
            _ => p.DefaultValue
        }).ToArray();
        var (_, _, _, rank) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)daily.Invoke(null, args)!;
        var request = Assert.IsType<JsonObject>(transport.Ranking);
        Assert.Equal(review, request["review_suppressed_income"]?.GetValue<bool>() == true);
        if (!review) return;
        var retry = Assert.Single(rank["direction_reselection_audit"]!.AsArray());
        Assert.Equal("primary_suppressed_on_current_day", retry!["reason"]!.ToString());
        Assert.Equal(["rank-options", "compile", "rank-options", "compile"], transport.Calls);
        Assert.Equal("earn_money", Assert.Single(request["excluded_direction_ids"]!.AsArray())!.ToString());
        Assert.Equal(frame.StateHash, request["state_hash"]!.ToString());
    }

    [Theory]
    [InlineData("scoped")]
    [InlineData("wrong_state")]
    [InlineData("missing_cost")]
    public async Task ShipmentComparisonRequiresSameUnscopedSourceAndValidCost(string fault)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var frame = BundleStockFrame(2);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var row = new JsonObject { ["kind"] = "economy_purchase", ["option_id"] = "economy.buy_supplies" };
        if (fault == "missing_cost") row["verified_purchase"] = new JsonObject { ["gained"] = 2 };
        var response = await http.PostAsJsonAsync("/api/v1/planner/baseline/rank-options",
            new BaselinePredictionRequest
            {
                GoalId = "grandpa.maximum_21", PrepareGrandpaPrerequisites = true, TrainingReport = new(),
                StateHash = fault == "wrong_state" ? "stale" : frame.StateHash,
                CandidateOptionIds = fault == "scoped" ? ["economy.ship_items"] : [],
                LocalWorkSuppressions = [row]
            });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private sealed class ShipmentComparisonTransport(HttpMessageHandler backend) : DelegatingHandler(backend)
    {
        public List<string> Calls { get; } = [];
        public JsonObject? Ranking { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var name = request.RequestUri!.Segments.Last();
            Calls.Add(name);
            if (name == "rank-options")
                Ranking = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject();
            return await base.SendAsync(request, token);
        }
    }
}
