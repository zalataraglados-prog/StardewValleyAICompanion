using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    private static (SnapshotEnvelope, StrategyCommitmentLedger, PolicyEventCandidatePrediction[])
        SaleAndShippingRoutes()
    {
        var (snapshot, ledger) = ReservedSalePreparationSource();
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        player["inventory"]!["value"]![0]!["can_be_shipped"] = true;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var farm = JsonNode.Parse(snapshot.State["farm"].GetRawText())!;
        farm["shipping_bins"] = JsonNode.Parse("""
            {"status":"available","value":[{"days_of_construction_left":0,"tile_x":68,"tile_y":15,
              "tile_width":2,"tile_height":1,"interaction_stand_tile_x":67,"interaction_stand_tile_y":15}]}
            """);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var progress = snapshot.State.TryGetValue("world_progress", out var existing)
            ? JsonNode.Parse(existing.GetRawText())! : new JsonObject();
        progress["shipping_collection"] = JsonNode.Parse("""{"status":"available","value":{}}""");
        snapshot.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!;
        locations["route_connectors"]!["value"]!["connectors"]!.AsArray().Add(JsonNode.Parse("""
            {"kind":"warp","tile_x":6,"tile_y":3,"target_location":"Farm","target_x":8,"target_y":4,"resolved":true}
            """));
        locations["route_graph"]!["value"]!["edges"]!.AsArray().Add(JsonNode.Parse("""
            {"kind":"warp","from_location":"FarmHouse","from_x":6,"from_y":3,
             "target_location":"Farm","target_x":8,"target_y":4,"resolved":true}
            """));
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        ledger.SourceStateHash = snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["economy.sell_items", "economy.ship_items"], commitmentLedger: ledger);
        Assert.All(availability.Options, option => Assert.Single(option.EventCandidates));
        var ranked = new EventCandidateRanker().Rank(new(), availability, "grandpa.maximum_21");
        Assert.All(ranked, row =>
        {
            Assert.Equal("route_connector_tile", row.Kind);
            Assert.True(row.Available, string.Join(";", row.BlockReasons));
            Assert.True(row.AllowedNow);
        });
        return (snapshot, ledger, ranked);
    }

    [Theory]
    [InlineData("sell-first")]
    [InlineData("ship-first")]
    [InlineData("ship-only")]
    public void MoneyPreparationRechecksEachProducerWithoutClaimingPayment(string order)
    {
        var (snapshot, ledger, ranked) = SaleAndShippingRoutes();
        var sell = Assert.Single(ranked, row => row.OptionId == "economy.sell_items");
        var ship = Assert.Single(ranked, row => row.OptionId == "economy.ship_items");
        Assert.Equal(2, sell.Quantity);
        Assert.Equal(1, ship.Quantity);
        PolicyEventCandidatePrediction[] pool = order switch
        {
            "sell-first" => [sell, ship],
            "ship-first" => [ship, sell],
            _ => [ship]
        };
        var result = new GrandpaDirectionDailyCandidateBinding().Bind(new()
        {
            StateHash = snapshot.StateHash, DirectionId = "earn_money", RankedCandidates = pool
        }, snapshot, ledger);
        Assert.Equal(pool.Select(x => x.CandidateId), result.BoundCandidates.Select(x => x.CandidateId));
        Assert.All(result.BoundCandidates, row => Assert.Contains(row.Parameters, p =>
            p.Name == "grandpa_binding_stage" && p.Value == "preparation_not_realized_goal_progress"));
    }

    [Theory]
    [InlineData("current", 2)]
    [InlineData("detached", 0)]
    [InlineData("old_frame", 0)]
    [InlineData("different_instance", 0)]
    [InlineData("revision", 0)]
    [InlineData("empty_origin", 0)]
    [InlineData("wrong_save", 0)]
    [InlineData("wrong_player", 0)]
    public void TradeRoutesRequireAnExactReconciledViewAfterTheClockChanges(string mode, int expected)
    {
        var (snapshot, ledger, _) = SaleAndShippingRoutes();
        var old = new StrategyCommitmentRead(snapshot, _ => ledger);
        var time = JsonSerializer.SerializeToNode(snapshot.State["time"])!;
        time["time"]!["value"] = 910;
        snapshot.State["time"] = JsonSerializer.SerializeToElement(time);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        Assert.NotEqual(snapshot.StateHash, ledger.SourceStateHash);
        var current = new StrategyCommitmentRead(snapshot, _ => ledger);
        var offers = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["economy.sell_items", "economy.ship_items"], commitmentLedger: ledger, commitmentRead: current);
        var ranked = new EventCandidateRanker().Rank(new(), offers, "grandpa.maximum_21");
        Assert.Equal(2, ranked.Length);
        var read = mode switch { "detached" => null, "old_frame" => old, _ => current };
        if (mode == "different_instance") ledger = SaleAndShippingRoutes().Item2;
        if (mode == "revision") ledger.Revision++;
        if (mode == "empty_origin") ledger.SourceStateHash = "";
        if (mode == "wrong_save") ledger.SaveId = "another";
        if (mode == "wrong_player") ledger.PlayerId = "another";
        var result = new GrandpaDirectionDailyCandidateBinding().Bind(new()
        {
            StateHash = snapshot.StateHash, DirectionId = "earn_money", RankedCandidates = ranked
        }, snapshot, ledger, read);
        Assert.Equal(expected, result.BoundCandidates.Length);
    }

    [Theory]
    [InlineData("stale-state")]
    [InlineData("stale-ledger")]
    [InlineData("fully-reserved")]
    [InlineData("continuation.quantity")]
    [InlineData("continuation.bin_tile_x")]
    [InlineData("continuation.option_id")]
    [InlineData("expected_target_location")]
    [InlineData("wrong-producer")]
    public void ShippingPreparationStillRequiresFreshRouteAndFreeStock(string fault)
    {
        var (snapshot, ledger, ranked) = SaleAndShippingRoutes();
        var ship = Assert.Single(ranked, row => row.OptionId == "economy.ship_items");
        var request = new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash, DirectionId = "earn_money", RankedCandidates = [ship]
        };
        switch (fault)
        {
            case "stale-state": request.StateHash = new string('0', 64); break;
            case "stale-ledger": ledger.SourceStateHash = new string('0', 64); break;
            case "fully-reserved": ledger.MaterialReservations[0].Quantity = 5; break;
            case "wrong-producer": ship.OptionId = "economy.sell_items"; break;
            default: Assert.Single(ship.Parameters, p => p.Name == fault).Value = "changed"; break;
        }
        var result = new GrandpaDirectionDailyCandidateBinding().Bind(request, snapshot, ledger);
        Assert.Empty(result.BoundCandidates);
    }
}
