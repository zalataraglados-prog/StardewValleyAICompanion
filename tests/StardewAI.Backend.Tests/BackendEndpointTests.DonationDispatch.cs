using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("executor.donate_community_center_item", false, true)]
    [InlineData("executor.donate_community_center_item", true, true)]
    [InlineData("executor.read_first_junimo_note", true, false)]
    [InlineData("executor.donate_field_office_piece", false, true)]
    [InlineData("executor.donate_field_office_piece", true, true)]
    [InlineData("executor.quest_drop_box_donate", false, true)]
    [InlineData("executor.quest_drop_box_donate", true, true)]
    [InlineData("executor.quest_npc_interact", false, true)]
    [InlineData("executor.quest_npc_interact", true, true)]
    [InlineData("executor.quest_npc_interact", false, false)]
    [InlineData("executor.quest_npc_interact", true, false)]
    [InlineData("executor.quest_npc_interact", false, true, true)]
    [InlineData("executor.quest_npc_interact", true, true, true)]
    public async Task DonationDispatchConsultsLatestLedgerOnlyForConsumptiveWork(
        string action, bool route, bool guarded, bool gift = false)
    {
        var s = LoadSource(false);
        if (gift)
        {
            // The machine fixture omits the player-inventory identity required for gifts.
            var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
            var node = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!;
            node["inventory_kind"] = "player_inventory";
            node["owner_player_id"] = 123;
            s.State["farm"] = JsonSerializer.SerializeToElement(farm);
            s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        }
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
            if (route) Add("continuation.option_id", action switch
            {
                "executor.donate_field_office_piece" => "island.field_office_donate",
                "executor.quest_npc_interact" or "executor.quest_drop_box_donate" => "quest.advance",
                _ => "community_center.donate_bundle_items"
            });
            if (action == "executor.quest_npc_interact")
            {
                Add("quest_interaction_kind", gift ? "gift" : guarded ? "offer_item" : "report");
                Add("quest_family", gift ? "special_order" : "ordinary_quest");
                Add("quest_expected_target_count", gift ? "2" : "1");
                if (gift) Add("quest_expected_current_count", "0");
            }
            if (action == "executor.quest_drop_box_donate")
            {
                Add("quest_drop_box_id", "Box");
                Add("quest_drop_box_expected_accepted_count", "1");
            }
            if (guarded && action is ("executor.quest_npc_interact" or "executor.quest_drop_box_donate"))
            {
                Add(prefix + "slot_index", "0");
                Add(prefix + "qualified_item_id", "(O)262");
                if (!route || !gift) Add(prefix + "item_stack_before", "2");
            }
            if (action is "executor.donate_community_center_item" or "executor.donate_field_office_piece")
            {
                Add(prefix + "inventory_slot_index", "0");
                Add(prefix + "qualified_item_id", "(O)262");
                Add(prefix + "expected_stack_before", "2");
            }
            if (action == "executor.donate_community_center_item")
            {
                Add(prefix + "bundle_ingredient_index", "0");
                Add(prefix + "expected_item_quality", "0");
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
            if (gift)
            {
                var partial = repo.UpsertMaterial(s, new()
                {
                    StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, ReservationId = "first",
                    SourceDecisionId = "craft", GoalId = "craft", Purpose = "later",
                    NodeId = "player:123", SlotIndex = 0, QualifiedItemId = "(O)262", Quantity = 1
                });
                Assert.True(partial.Accepted, string.Join(",", partial.Errors));
                Assert.True((await Read())?["ready"]?.GetValue<bool>());
            }
            var held = repo.UpsertMaterial(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "later",
                NodeId = "player:123", SlotIndex = 0, QualifiedItemId = "(O)262", Quantity = gift ? 1 : 2
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
            Assert.False((await Read())?["ready"]?.GetValue<bool>());
            Assert.Equal(gift ? 3 : 2, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            foreach (var file in directory.GetFiles()) file.Delete();
            directory.Delete();
        }
    }
}
