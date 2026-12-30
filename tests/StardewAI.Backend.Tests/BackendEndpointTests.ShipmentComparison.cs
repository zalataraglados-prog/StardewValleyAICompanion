using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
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
