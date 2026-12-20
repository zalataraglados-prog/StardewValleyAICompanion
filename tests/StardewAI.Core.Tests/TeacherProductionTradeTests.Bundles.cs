using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    private static JsonObject Bundle(int count = 1, int quality = 0, int id = 1) =>
        JsonSerializer.SerializeToNode(new
        {
            projection_status = "exact", area_id = 0, bundle_id = id, area_complete = false, complete = false,
            completed_ingredient_count = 0, required_slot_count = 1,
            ingredients = new[] { new { ingredient_index = 0, item_id_or_category = "388",
                required_stack = count, minimum_quality = quality, completed = false } }
        })!.AsObject();

    private static TeacherProductionTradeBudget? WithBundles((SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) stock,
        JsonObject[] rows, string route = "undecided", string preferred = "community_center",
        int firstQuality = 0, int secondQuality = 0, int chestQuality = 0)
    {
        var (snapshot, ledger) = stock;
        var progress = JsonSerializer.SerializeToNode(snapshot.State["world_progress"])!;
        progress["community_center"] = JsonSerializer.SerializeToNode(new { status = "available", value = new
        {
            completed = false, route_state = route, max_grandpa_score_route = preferred, areas_complete = new[] { false },
            location_accessible = false, bundle_rows = rows
        } });
        snapshot.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        var nodes = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]!;
        var bag = nodes[0]!["slots"]!.AsArray();
        bag[0]!["quality"] = firstQuality;
        if (bag.Count > 1) bag[1]!["quality"] = secondQuality;
        nodes[1]!["slots"]![0]!["quality"] = chestQuality;
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["inventory"]!["value"] = bag.DeepClone();
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        ledger.SourceStateHash = snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return TeacherProductionTradeBudget.Create(snapshot, ledger, null);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void UnopenedRequiredSlotProtectsAgainstAutomaticFirstShipmentAndBothSaleSurfaces(int count, bool spare)
    {
        var budget = WithBundles(Stock(count, true, days: 2), [Bundle()])!;
        var deposit = Trade(2, 1, true);
        var connector = Trade(2, 1, true);
        connector.Kind = "route_connector_tile";
        connector.AllowedToday = true;
        budget.Apply(Ship, [deposit, connector], [], []);
        Assert.Equal(spare, deposit.Available);
        Assert.Equal(spare, connector.Available);
        Assert.DoesNotContain(deposit.Parameters, p => p.Name == "teacher_first_shipment_only");
        var store = new EconomicCandidate { Available = true, QualifiedItemId = Wood, SlotIndex = 2, Quantity = count };
        var approach = Trade(2, count);
        budget.Apply("economy.sell_items", [approach], [store], []);
        Assert.False(store.Available);
        Assert.False(approach.Available);
        Assert.Equal(count, store.Quantity);
    }

    [Theory]
    [InlineData("choice")]
    [InlineData("done")]
    [InlineData("completed")]
    [InlineData("area_done")]
    [InlineData("post_restoration")]
    [InlineData("unknown")]
    [InlineData("category")]
    [InlineData("no_quality")]
    [InlineData("no_completed")]
    [InlineData("duplicate")]
    [InlineData("joja")]
    [InlineData("conflict")]
    [InlineData("no_route")]
    public void NeverInventAnExactMissingSlot(string reason)
    {
        var row = Bundle();
        var slot = row["ingredients"]![0]!;
        switch (reason)
        {
            case "choice":
                var extra = slot.DeepClone();
                extra["ingredient_index"] = 1;
                extra["item_id_or_category"] = "other";
                row["ingredients"]!.AsArray().Add(extra);
                break;
            case "done": slot["completed"] = true; row["completed_ingredient_count"] = 1; break;
            case "completed": row["complete"] = true; break;
            case "area_done": row["area_complete"] = true; break;
            case "post_restoration": row["area_id"] = 1; break;
            case "unknown": row["projection_status"] = "unavailable"; break;
            case "category": slot["item_id_or_category"] = "-81"; break;
            case "no_quality": slot.AsObject().Remove("minimum_quality"); break;
            case "no_completed": slot.AsObject().Remove("completed"); break;
        }
        Assert.Null(WithBundles(Stock(1, true, days: 2), reason == "duplicate" ? [row, row] : [row],
            reason switch { "joja" => "joja_locked", "conflict" => "conflicting_irreversible_flags", _ => "undecided" },
            reason == "no_route" ? "" : "community_center"));
    }

    [Theory]
    [InlineData(0, 2, true, false)]
    [InlineData(4, 0, false, true)]
    [InlineData(1, 0, true, true)]
    [InlineData(4, 2, true, false)]
    public void GoldRequirementUsesOnlyQualifyingStockOnce(int first, int second, bool sellFirst, bool sellSecond)
    {
        var budget = WithBundles(Stock(1, true, second: 1, days: 2), [Bundle(1, 2)],
            firstQuality: first, secondQuality: second)!;
        var a = Trade(2, 1);
        var b = Trade(3, 1);
        budget.Apply(Ship, [a, b], [], []);
        Assert.Equal(sellFirst, a.Available);
        Assert.Equal(sellSecond, b.Available);
    }

    [Theory]
    [InlineData(false, 2, 0, true, false)]
    [InlineData(false, 2, 1, false, false)]
    [InlineData(true, 2, 0, false, false)]
    [InlineData(false, 0, 0, false, true)]
    public void ConstrainedUsesGoFirstAndCannotSpendChestStockTwice(bool locked, int quality, int reserved,
        bool goldSpare, bool normalSpare)
    {
        var budget = WithBundles(Stock(1, locked, second: 1, days: 2, reserved: reserved),
            [Bundle(1), Bundle(5, 2, 2)], firstQuality: 2, chestQuality: quality)!;
        var gold = Trade(2, 1);
        var normal = Trade(3, 1);
        budget.Apply(Ship, [gold, normal], [], []);
        Assert.Equal(goldSpare, gold.Available);
        Assert.Equal(normalSpare, normal.Available);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void OnlyUnclaimedBagStockCountsForTheBundle(int count, bool spare)
    {
        var stock = Stock(count, true, days: 2, reserved: 1);
        var claim = Assert.Single(stock.Ledger.MaterialReservations);
        claim.NodeId = "player:1";
        claim.SlotIndex = 2;
        var budget = WithBundles(stock, [Bundle()])!;
        var unit = Trade(2, 1, true);
        budget.Apply(Ship, [unit], [], []);
        Assert.Equal(spare, unit.Available);
    }

    [Theory]
    [InlineData("economy.ship_items")]
    [InlineData("economy.sell_items")]
    public void StaleOrRedirectedTradeCannotReuseTheSurplusBinding(string option)
    {
        var stock = Stock(2, false, days: 2);
        var budget = WithBundles(stock, [Bundle()])!;
        var route = Trade(2, option == Ship ? 1 : 2);
        budget.Apply(option, [route], [], []);
        Assert.True(route.Available);
        Assert.Contains(route.Parameters, p => p.Name == TeacherBundleTrade.Marker);
        var row = new StardewAI.Contracts.Training.PolicyEventCandidatePrediction
        {
            OptionId = option, SlotIndex = 2, QualifiedItemId = Wood, Quantity = route.Quantity, Parameters = route.Parameters
        };
        bool Bound() => TeacherBundleTrade.Matches(row, stock.Snapshot.StateHash, stock.Ledger);
        Assert.True(Bound());
        row.SlotIndex = 3;
        Assert.False(Bound());
        row.SlotIndex = 2;
        Assert.False(TeacherBundleTrade.Matches(row, "new", stock.Ledger));
        stock.Ledger.Revision++;
        Assert.False(Bound());
    }

    [Theory]
    [InlineData(451, false)]
    [InlineData(452, true)]
    public void BundleAndConstructionCannotPromiseTheSameUnit(int count, bool spare)
    {
        var budget = WithBundles(Stock(count, true), [Bundle()])!;
        var unit = Trade(2, 1);
        budget.Apply(Ship, [unit], [], []);
        Assert.Equal(spare, unit.Available);
    }
}
