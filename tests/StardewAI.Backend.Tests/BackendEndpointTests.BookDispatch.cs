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
    [Fact]
    public async Task QueuedBookRechecksTradeClaimAtTheLiveBoundary()
    {
        var s = BookReadingMainlineTests.Books(12, 1, false);
        var directory = Directory.CreateTempSubdirectory("book-dispatch-");
        try
        {
            var repo = new FileStrategyCommitmentRepository(directory.FullName);
            using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IStrategyCommitmentRepository>();
                services.AddSingleton<IStrategyCommitmentRepository>(repo);
            }));
            app.Services.GetRequiredService<StateStore>().Snapshots[s.StateHash] = s;
            var options = new LiveTrainingOptions { BackendUrl = "http://test" };
            using var transport = new LoadTransport(app.Server.CreateHandler(), options, s);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ReadDispatchReadinessAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            var initial = repo.Get(s);
            var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["skills.read_books"], false, initial);
            var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
            var compiler = new ActionQueueCompiler();
            var queue = compiler.Compile(plan, s, initial);
            Assert.Equal("pending", queue.Status);
            var item = JsonSerializer.SerializeToNode(Assert.Single(queue.Items, i => i.OptionId == "executor.read_book"));
            async Task<bool?> Ready()
            {
                var result = await (Task<JsonObject?>)method.Invoke(null, [client, options, item, s.StateHash, queue.QueueId])!;
                return result?["ready"]?.GetValue<bool>();
            }
            Assert.True(await Ready());
            var held = repo.UpsertMaterial(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = initial.Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "trade",
                NodeId = "player:123", SlotIndex = 12, QualifiedItemId = "(O)SkillBook_3", Quantity = 1
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
            Assert.False(await Ready());
            Assert.Equal("blocked", compiler.Compile(plan, s, repo.Get(s)).Status);
            Assert.True(repo.CancelMaterial(s, "held", new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, Reason = "release"
            }).Accepted);
            Assert.True(await Ready());
            Assert.Equal(3, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            foreach (var file in directory.GetFiles()) file.Delete();
            directory.Delete();
        }
    }
}
