using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    public static IEnumerable<object[]> CookingClaims()
    {
        foreach (var storage in new[] { "player", "built", "mini" })
        foreach (var item in new[] { "egg", "seasoning", "fridge-seasoning" })
        {
            if (storage == "player" && item == "fridge-seasoning") continue;
            yield return [storage, item, 1, false];
            yield return [storage, item, 2, false];
            yield return [storage, item, 2, true];
        }
    }

    [Theory]
    [MemberData(nameof(CookingClaims))]
    public async Task OrdinaryCookingDispatchRechecksLatestPhysicalClaims(string storage, string item, int count, bool split)
    {
        var seasoning = item != "egg";
        var inFridge = item == "fridge-seasoning";
        var (s, fridge) = CookingMainlineTests.CookingInputs(storage, count, seasoning, inFridge);
        var node = inFridge || !seasoning && storage != "player" ? fridge : "player:1";
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [CookingMainlineTests.Intent()], true);
        var ranked = new EventCandidateRanker().Rank(new(), available);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, "ordinary-meal");
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, s);
        var terminal = Assert.Single(queue.Items);
        Assert.Equal("pending", terminal.Status);
        Assert.Equal("executor.cook_recipe", terminal.OptionId);
        Assert.Null(terminal.NormalizedCommand.GoalId);
        var typed = BuildSlotRequest(terminal);
        Assert.Contains("(O)176", typed.IngredientRowsJson);
        Assert.Contains("(O)917", typed.SeasoningRowsJson);

        var directory = Directory.CreateTempSubdirectory("cooking-dispatch-");
        try
        {
            var repo = new FileStrategyCommitmentRepository(directory.FullName);
            using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IStrategyCommitmentRepository>();
                services.AddSingleton<IStrategyCommitmentRepository>(repo);
            }));
            var store = app.Services.GetRequiredService<StateStore>();
            store.Snapshots[s.StateHash] = s;
            store.ActionQueues[queue.QueueId] = queue;
            var options = new LiveTrainingOptions { BackendUrl = "http://test" };
            using var transport = new LoadTransport(app.Server.CreateHandler(), options, s);
            using var http = new HttpClient(transport) { BaseAddress = new Uri(options.BackendUrl) };
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ReadDispatchReadinessAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            var checks = new List<(bool Expected, bool? Live, bool Stored, string Status)>();
            async Task Check(bool expected)
            {
                var fromLive = await (Task<JsonObject?>)method.Invoke(null,
                    [http, options, JsonSerializer.SerializeToNode(terminal), s.StateHash, queue.QueueId])!;
                var stored = await http.GetFromJsonAsync<JsonObject>(
                    $"/api/v1/action-queues/{queue.QueueId}/items/{terminal.QueueItemId}/dispatch-readiness?stateHash={s.StateHash}");
                checks.Add((expected, fromLive?["ready"]?.GetValue<bool>(), stored!["ready"]!.GetValue<bool>(),
                    stored["status"]!.GetValue<string>()));
                Assert.Equal(expected, compiler.Compile(plan, s, repo.Get(s)).Status == "pending");
            }

            await Check(true);
            for (int i = 0; i < (split ? 2 : 1); i++)
            {
                var held = repo.UpsertMaterial(s, new()
                {
                    StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, ReservationId = "held-" + i,
                    SourceDecisionId = "other-" + i, GoalId = "other", Purpose = "trade", NodeId = node,
                    SlotIndex = seasoning ? 1 : 0, QualifiedItemId = seasoning ? "(O)917" : "(O)176", Quantity = split ? 1 : count
                });
                Assert.True(held.Accepted, string.Join(",", held.Errors));
                await Check(split && i == 0);
            }
            Assert.True(repo.CancelMaterial(s, "held-0", new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, Reason = "released"
            }).Accepted);
            await Check(true);
            foreach (var check in checks.OrderBy(c => c.Expected))
                Assert.Equal((check.Expected, (bool?)check.Expected, check.Expected, check.Expected ? "ready" : "blocked"), check);
            Assert.Equal(split ? 8 : 6, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            foreach (var file in directory.GetFiles()) file.Delete();
            directory.Delete();
        }
    }
}
