using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    [Theory]
    [InlineData("(O)92", -81, 6)]
    [InlineData("(O)684", -28, 3)]
    [InlineData("(O)766", -28, 2)]
    [InlineData("(O)768", -28, 2)]
    [InlineData("(O)881", -15, 3)]
    public void ReusableInputsAreHeldBeforeLocalAndConnectingTrades(string id, int category, int uses)
    {
        var (snapshot, ledger) = InputStock(id, category);
        var budget = TeacherProductionTradeBudget.Create(snapshot, ledger, null)!;
        foreach (var option in new[] { Ship, "economy.sell_items" })
        {
            int quantity = option == Ship ? 1 : 6;
            var local = Trade(2, quantity);
            var approach = Trade(2, quantity);
            local.QualifiedItemId = approach.QualifiedItemId = id;
            approach.AllowedToday = true;
            approach.AllowedNow = true;
            var offer = new EconomicCandidate { QualifiedItemId = id, SlotIndex = 2, Quantity = quantity, Available = true };
            var notes = new List<string>();
            budget.Apply(option, [local, approach], option == Ship ? [] : [offer], notes);
            Assert.False(local.Available);
            Assert.False(approach.Available);
            Assert.False(approach.AllowedNow);
            if (option != Ship) Assert.False(offer.Available);
            Assert.Contains($"recurring_craft_outputs={uses}", Assert.Single(notes));
        }
    }

    [Theory]
    [InlineData("(O)16", -81)]
    [InlineData("(O)399", -81)]
    [InlineData("(O)24", -75)]
    [InlineData("(O)767", -28)]
    [InlineData("(O)92", -28)]
    [InlineData("(O)92", null)]
    [InlineData("(BC)92", -81)]
    [InlineData("(O)Custom", -81)]
    [InlineData("(O)92", -81, "other")]
    public void SingleUseOrUnmatchedFactsDoNotCreateDemand(string id, int? category, string version = "1.6.15")
    {
        var (snapshot, ledger) = InputStock(id, category);
        snapshot.GameVersion = version;
        Assert.Null(TeacherProductionTradeBudget.Create(snapshot, ledger, null));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public void ExactUseOverridesSoftStockButDoesNotSplitShopStack(int required, bool spare)
    {
        var (snapshot, ledger) = InputStock("(O)92", -81, required);
        var budget = TeacherProductionTradeBudget.Create(snapshot, ledger, null)!;
        var ship = Trade(2, 1);
        var sell = Trade(2, 6);
        ship.QualifiedItemId = sell.QualifiedItemId = "(O)92";
        budget.Apply(Ship, [ship], [], []);
        budget.Apply("economy.sell_items", [sell], [], []);
        Assert.Equal(spare, ship.Available);
        Assert.False(sell.Available);
        Assert.Equal(6, sell.Quantity);
    }

    [Theory]
    [InlineData(false, "box", 2)]
    [InlineData(true, "goal", 3)]
    public void FinalRankingCountsOnlyRetainedShipmentExceptions(bool bindGoal, string firstId, int count)
    {
        PolicyEventCandidatePrediction Shipment(int rank, string id) => new()
        {
            Rank = rank, OptionId = Ship, CandidateId = id,
            Parameters = [new() { Name = TeacherProductionTradeBudget.CollectionOnly, Value = "true" }]
        };
        PolicyEventCandidatePrediction[] source =
        [
            Shipment(1, "unused"), Shipment(2, "goal"),
            new() { Rank = 3, CandidateId = "box", Kind = "place_storage_item", Score = 0.5 },
            Shipment(4, "other"), new() { Rank = 5, CandidateId = "work", Score = 0.1 }
        ];
        var resolution = new GrandpaDailySubgoalResolution();
        resolution.GoalResolution.Status = "resolved";
        resolution.GoalResolution.DirectionId = bindGoal ? "complete_full_shipment" : "raise_friendships";
        resolution.GoalResolution.BoundCandidateIds = ["goal"];
        var published = new GrandpaDailySubgoalResolver().ApplyBindingProvenance(source, resolution);
        Assert.Equal(count, published.Length);
        Assert.Equal(firstId, published[0].CandidateId);
        Assert.Equal(Enumerable.Range(1, count), published.Select(c => c.Rank));
        Assert.Equal(0.5, published[^2].Score);
        Assert.Equal("work", published[^1].CandidateId);
        Assert.Equal(Enumerable.Range(1, 5), source.Select(c => c.Rank));
    }

    [Fact]
    public void CollectionExceptionCannotLeakIntoOrdinaryEarnings()
    {
        var (snapshot, ledger) = InputStock("(O)92", -81);
        var budget = TeacherProductionTradeBudget.Create(snapshot, ledger, null)!;
        var ship = Trade(2, 1, true);
        ship.QualifiedItemId = "(O)92";
        budget.Apply(Ship, [ship], [], []);
        Assert.True(ship.Available);
        var row = new PolicyEventCandidatePrediction { CandidateId = "ship", OptionId = Ship, Parameters = ship.Parameters };
        Assert.Empty(TeacherProductionTradeBudget.WithoutCollectionOnly([row]));
        Assert.Single(TeacherProductionTradeBudget.WithoutCollectionOnly([row], ["ship"]));
    }

    private static (SnapshotEnvelope, StrategyCommitmentLedger) InputStock(string id, int? category, int required = 0)
    {
        var (snapshot, ledger) = Stock(6, true, days: 2);
        snapshot.GameVersion = "1.6.15";
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]![0]!["qualified_item_id"] = id;
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["inventory"]!["value"] = JsonSerializer.SerializeToNode(new[]
            { new { slot_index = 2, qualified_item_id = id, category, stack = 6, quality = 0 } });
        if (required > 0)
            player["quest_building_construction"] = JsonSerializer.SerializeToNode(new
            {
                status = "available", value = new { rows = new[] { new
                {
                    target_building_type = "test", matching_building_count = 0,
                    build_materials = new[] { new { qualified_item_id = id, required_count = required } }
                } } }
            });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        ledger.SourceStateHash = snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return (snapshot, ledger);
    }
}
