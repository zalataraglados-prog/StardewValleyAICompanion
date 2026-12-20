using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Training;
using StardewAI.Core.Tests;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Fact]
    public async Task OnlyGlobalTeacherOffersLocalPlantingAndLiveDispatchRechecksItsLedger()
    {
        var (snapshot, _) = TeacherLocalPlantingFixture.Source("ordinary");
        var repository = new InMemoryStrategyCommitmentRepository();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(repository);
        }));
        using var client = app.CreateClient();
        app.Services.GetRequiredService<StateStore>().Snapshots[snapshot.StateHash] = snapshot;
        async Task<PolicyEventCandidatePrediction[]> Rank(bool prepare, string goal = "grandpa.maximum_21")
        {
            using var response = await client.PostAsJsonAsync("/api/v1/planner/baseline/rank-options",
                new BaselinePredictionRequest { TrainingReport = new(), StateHash = snapshot.StateHash,
                    GoalId = goal, PrepareGrandpaPrerequisites = prepare });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<AvailabilityAwarePolicyPredictionEnvelope>())!.RankedEventCandidates;
        }

        Assert.DoesNotContain(await Rank(false), r => r.Kind == "plant_seed_tile");
        Assert.DoesNotContain(await Rank(true, "goal.social.raise_friendships"), r => r.Kind == "plant_seed_tile");
        var rows = await Rank(true);
        Assert.Equal(2, rows.Count(r => r.Kind == "plant_seed_tile"));
        using var compiled = await client.PostAsJsonAsync("/api/v1/planner/daily-plan/compile",
            new DailyPlanCompileRequest { StateHash = snapshot.StateHash, GoalId = "grandpa.maximum_21",
                UseJointCalendar = true, CompileActionQueue = true, RankedEventCandidates = rows });
        compiled.EnsureSuccessStatusCode();
        var queue = (await compiled.Content.ReadFromJsonAsync<JsonObject>())!["action_queue"]!;
        var item = Assert.Single(queue["items"]!.AsArray())!.AsObject();
        Assert.Equal("executor.plant_seed", item["option_id"]!.GetValue<string>());
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", throwOnError: true)!;
        var method = program.GetMethod("ReadDispatchReadinessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<bool> Ready()
        {
            var result = await (Task<JsonObject?>)method.Invoke(null, new object[]
            {
                client, new LiveTrainingOptions { BackendUrl = client.BaseAddress!.ToString().TrimEnd('/') },
                item, snapshot.StateHash, queue["queue_id"]!.GetValue<string>()
            })!;
            Assert.NotNull(result);
            return result!["ready"]!.GetValue<bool>();
        }
        Assert.True(await Ready());
        repository.Get(snapshot).Revision++;
        Assert.False(await Ready());
    }
}
