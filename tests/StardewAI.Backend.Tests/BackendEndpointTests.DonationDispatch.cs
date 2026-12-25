using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Execution;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("executor.donate_community_center_item", false, true)]
    [InlineData("executor.donate_community_center_item", true, true)]
    [InlineData("executor.read_first_junimo_note", true, false)]
    public async Task DonationDispatchConsultsLatestLedgerOnlyForConsumptiveWork(string action, bool route, bool guarded)
    {
        var s = LoadSource(false);
        var directory = Directory.CreateTempSubdirectory("donation-dispatch-");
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
            var parameters = new List<SmallModelActionParameter>();
            void Add(string name, string value) => parameters.Add(new() { Name = name, Value = value });
            var prefix = route ? "continuation." : "";
            if (route) Add("continuation.option_id", "community_center.donate_bundle_items");
            if (action == "executor.donate_community_center_item")
            {
                Add(prefix + "bundle_ingredient_index", "0");
                Add(prefix + "inventory_slot_index", "0");
                Add(prefix + "qualified_item_id", "(O)262");
                Add(prefix + "expected_item_quality", "0");
                Add(prefix + "expected_stack_before", "2");
                Add(prefix + "required_stack", "1");
            }
            var option = route ? "executor.traverse_connector" : action;
            var item = JsonSerializer.SerializeToNode(new ActionQueueItem
            {
                OptionId = option, QueueItemId = "donation", NormalizedCommand = new()
                {
                    OptionId = option, StateHash = s.StateHash, Parameters = parameters.ToArray()
                }
            });
            async Task<JsonObject?> Read() => await (Task<JsonObject?>)method.Invoke(null,
                [client, options, item, s.StateHash, "donation-queue"])!;
            if (!guarded)
            {
                Assert.Null(await Read());
                Assert.Equal(0, transport.Checks);
                return;
            }
            Assert.True((await Read())?["ready"]?.GetValue<bool>());
            var held = repo.UpsertMaterial(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "later",
                NodeId = "player:123", SlotIndex = 0, QualifiedItemId = "(O)262", Quantity = 2
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
            Assert.False((await Read())?["ready"]?.GetValue<bool>());
            Assert.Equal(2, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            foreach (var file in directory.GetFiles()) file.Delete();
            directory.Delete();
        }
    }
}
