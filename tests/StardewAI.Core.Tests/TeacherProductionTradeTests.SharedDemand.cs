using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    private static PolicyEventCandidatePrediction Pickup(string item, int x, int? quality = null, int rank = 1) => new()
    {
        CandidateId = $"collect:{x}", Kind = "collect_spawned_object", OptionId = "foraging.collect_spawned_objects",
        LocationId = "FarmHouse", TileX = x + 1, TileY = 2, Available = true, TimelineStatus = "ready_now",
        QualifiedItemId = item, Quantity = 1, EstimatedTicks = (x - 2) * 60 + 30, Rank = rank,
        ExpectedEffect = $"spawned_object_stand_tile={x},2;qualified_item_id={item};max_movement_tiles=512" +
            (quality.HasValue ? $";projected_harvest_quality={quality}" : ""),
        Parameters = [new() { Name = "stand_tile_x", Value = x.ToString() }, new() { Name = "stand_tile_y", Value = "2" },
            new() { Name = "route_distance_tiles", Value = (x - 2).ToString() }, new() { Name = "max_movement_tiles", Value = "512" }]
    };

    private static (SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) SharedStock(
        int bag, int stored, bool locked = false, int reserved = 0)
    {
        var stock = Stock(bag, locked, reserved: reserved);
        var row = Bundle(99);
        var ingredients = row["ingredients"]!.AsArray();
        var other = ingredients[0]!.DeepClone();
        other["ingredient_index"] = 1;
        ingredients.Add(other);
        row["required_slot_count"] = 2;
        var stone = Bundle(99, id: 2);
        stone["ingredients"]![0]!["item_id_or_category"] = "390";
        WithBundles(stock, [row, stone]);
        var farm = JsonSerializer.SerializeToNode(stock.Snapshot.State["farm"])!;
        var nodes = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]!;
        nodes[1]!["slots"]![0]!["stack"] = stored;
        if (bag == 0)
        {
            nodes[0]!["slots"]!.AsArray().Clear();
            var player = JsonSerializer.SerializeToNode(stock.Snapshot.State["player"])!;
            player["inventory"]!["value"]!.AsArray().Clear();
            stock.Snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        stock.Snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        stock.Ledger.SourceStateHash = stock.Snapshot.StateHash = SnapshotHash.ComputeStateHash(stock.Snapshot.State);
        return stock;
    }

    [Theory]
    [InlineData(0, 500, false, 0, 148)]
    [InlineData(1, 499, false, 0, 148)]
    [InlineData(4, 59, false, 0, 585)]
    [InlineData(0, 648, true, 0, 648)]
    [InlineData(0, 648, false, 1, 1)]
    [InlineData(0, 648, false, 0, 0)]
    public void BundleAndConstructionShareStockEvenWithoutBagSlot(int bag, int stored, bool locked, int reserved, long gap)
    {
        var (snapshot, ledger) = SharedStock(bag, stored, locked, reserved);
        var totals = new Dictionary<string, long>();
        TeacherProductionTradeBudget.Create(snapshot, ledger, null, shortfalls: totals);
        Assert.Equal(gap, totals.GetValueOrDefault(Wood));
        Assert.Equal(99, totals["(O)390"]);
        var plan = LocalPlan(snapshot, ledger, Pickup(Wood, 21));
        Assert.Equal(gap > 0, plan.Steps.Length > 0);
    }

    [Theory]
    [InlineData(646, false, false)]
    [InlineData(647, true, false)]
    [InlineData(648, true, true)]
    public void OnlyCombinedSpareCanShipOrSell(int stored, bool ship, bool sell)
    {
        var (snapshot, ledger) = SharedStock(2, stored);
        var budget = TeacherProductionTradeBudget.Create(snapshot, ledger, null)!;
        var unit = Trade(2, 1);
        var stack = Trade(2, 2);
        budget.Apply(Ship, [unit], [], []);
        budget.Apply("economy.sell_items", [stack], [], []);
        Assert.Equal(ship, unit.Available);
        Assert.Equal(sell, stack.Available);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecheckAlsoProtectsConstructionWhenStoredStockFalls(bool shipping)
    {
        var (source, ledger) = SharedStock(2, 648);
        var (lost, _) = SharedStock(2, 646);
        var row = Trade(2, shipping ? 1 : 2);
        TeacherProductionTradeBudget.Create(source, ledger, null)!
            .Apply(shipping ? Ship : "economy.sell_items", [row], [], []);
        Assert.True(row.Available);
        bool Ready(SnapshotEnvelope current) => TeacherBundleTrade.Matches(
            shipping ? "executor.ship_inventory_item_to_bin" : "executor.sell_shop_item",
            [.. row.Parameters, new() { Name = "qualified_item_id", Value = Wood },
                new() { Name = "slot_index", Value = "2" }, new() { Name = "quantity", Value = row.Quantity.ToString() }],
            source.StateHash, ledger, current, new StardewAI.Core.Strategy.StrategyCommitmentRead(current, _ => ledger));
        Assert.True(Ready(source));
        Assert.False(Ready(lost));
    }

    [Theory]
    [InlineData(646, true)]
    [InlineData(195, false)]
    public void CollectionExceptionCanUseConstructionStockButNeverTheLastBundleUnit(int stored, bool expected)
    {
        var (source, ledger) = SharedStock(2, 646);
        var (later, _) = SharedStock(2, stored);
        var row = Trade(2, 1, true);
        TeacherProductionTradeBudget.Create(source, ledger, null)!.Apply(Ship, [row], [], []);
        Assert.True(row.Available);
        var bound = new PolicyEventCandidatePrediction { OptionId = Ship, SlotIndex = 2, QualifiedItemId = Wood,
            Quantity = 1, FullShipmentContributes = true, Parameters = row.Parameters };
        Assert.True(TeacherBundleTrade.Matches(bound, source.StateHash, ledger));
        bound.FullShipmentContributes = false;
        Assert.False(TeacherBundleTrade.Matches(bound, source.StateHash, ledger));
        Assert.Equal(expected, TeacherBundleTrade.Matches("executor.ship_inventory_item_to_bin",
            [.. row.Parameters, new() { Name = "qualified_item_id", Value = Wood },
                new() { Name = "slot_index", Value = "2" }, new() { Name = "quantity", Value = "1" }],
            source.StateHash, ledger, later, new StardewAI.Core.Strategy.StrategyCommitmentRead(later, _ => ledger)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(4, true)]
    public void OnlySuitableQualityCanJustifyDetour(int? quality, bool useful)
    {
        var stock = Stock(2, false, days: 2);
        WithBundles(stock, [Bundle(quality: 2)]);
        var plan = LocalPlan(stock.Snapshot, stock.Ledger, Pickup(Wood, 21, quality));
        Assert.Equal(useful, plan.Steps.Length > 0);
    }

    [Theory]
    [InlineData(false, "collect:12")]
    [InlineData(true, "collect:2")]
    public void MissingBundleItemCompetesWithIncidentalWorkAndChoosesCheaperSource(bool done, string first)
    {
        var stock = Stock(1, false, days: 2);
        var row = Bundle();
        row["ingredients"]![0]!["item_id_or_category"] = "20";
        row["complete"] = done;
        WithBundles(stock, [row]);
        var plan = LocalPlan(stock.Snapshot, stock.Ledger, Pickup("(O)399", 2, 0),
            Pickup("(O)20", 21, 0, 2), Pickup("(O)20", 12, 0, 3));
        Assert.Equal(first, Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted")).CandidateId);
    }
}
