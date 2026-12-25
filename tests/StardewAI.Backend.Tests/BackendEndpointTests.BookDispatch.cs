using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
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
        await CheckMaterialDispatch(s, "skills.read_books", "executor.read_book", 12, "(O)SkillBook_3");
    }

    [Theory]
    [InlineData(0, 450, "(O)388")]
    [InlineData(1, 100, "(O)709")]
    public async Task HousingDispatchRechecksThePaymentSource(int level, int count, string itemId)
    {
        var s = MarriageHouseMainlineTests.Supply(level, count);
        await CheckMaterialDispatch(s, "housing.advance_farmhouse", "executor.purchase_farmhouse_upgrade", 2, itemId);
    }

    [Theory]
    [InlineData("gift", "(O)24")]
    [InlineData("bouquet", "(O)458")]
    [InlineData("propose_marriage", "(O)460")]
    [InlineData("propose_roommate", "(O)808")]
    [InlineData("talk", "")]
    public async Task SocialDispatchRequestsCurrentSupplyOnlyForConsumption(string kind, string id)
    {
        // Simulate the already compiled terminal command, not relationship eligibility.
        var s = MarriageHouseMainlineTests.Supply(0, 1, firstItem: id.Length > 0 ? id : null);
        await CheckMaterialDispatch(s, "", "executor.social_interact", 2, id, kind);
    }

    private async Task CheckMaterialDispatch(SnapshotEnvelope s, string source, string option,
        int slot, string itemId, string? social = null)
    {
        var directory = Directory.CreateTempSubdirectory("material-dispatch-");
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
            var compiler = new ActionQueueCompiler();
            SmallModelPlanEnvelope? plan = null;
            string queueId = "social";
            ActionQueueItem terminal;
            if (social is null)
            {
                var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [source], false, initial);
                plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
                var queue = compiler.Compile(plan, s, initial);
                Assert.Equal("pending", queue.Status);
                queueId = queue.QueueId;
                terminal = Assert.Single(queue.Items, i => i.OptionId == option);
            }
            else
            {
                terminal = new ActionQueueItem
                {
                    OptionId = option, QueueItemId = "social", Status = "pending",
                    NormalizedCommand = new() { OptionId = option, StateHash = s.StateHash, Parameters =
                    [
                        new() { Name = "social_action_kind", Value = social },
                        new() { Name = "slot_index", Value = slot.ToString() },
                        new() { Name = "qualified_item_id", Value = itemId }
                    ] }
                };
            }
            var item = JsonSerializer.SerializeToNode(terminal);
            async Task<bool?> Ready()
            {
                var result = await (Task<JsonObject?>)method.Invoke(null, [client, options, item, s.StateHash, queueId])!;
                return result?["ready"]?.GetValue<bool>();
            }
            if (social == "talk")
            {
                Assert.Null(await Ready());
                Assert.Equal(0, transport.Checks);
                return;
            }
            Assert.True(await Ready());
            var held = repo.UpsertMaterial(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = initial.Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "trade",
                NodeId = "player:123", SlotIndex = slot, QualifiedItemId = itemId, Quantity = 1
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
            Assert.False(await Ready());
            if (plan is not null) Assert.Equal("blocked", compiler.Compile(plan, s, repo.Get(s)).Status);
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
