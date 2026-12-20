using StardewAI.Contracts.Options;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(40)]
    public void UnclaimedDevelopmentStockIsNotSurplusAtAnyTransactionStage(int count)
    {
        var budget = Budget(count, true, days: 2, development: true)!;
        var quote = Trade(2, count);
        var sale = new EconomicCandidate { Available = true, SlotIndex = 2, QualifiedItemId = Wood, Quantity = count };
        var ship = Trade(2, 1);
        var food = new EventCandidate { Available = true, SlotIndex = 3, QualifiedItemId = "(O)16", Quantity = 1 };
        budget.Apply("economy.sell_items", [quote], [sale], []);
        budget.Apply(Ship, [ship, food], [], []);
        Assert.False(sale.Available);
        Assert.False(quote.Available);
        Assert.False(ship.Available);
        Assert.True(food.Available);
        Assert.Equal(count, sale.Quantity);
    }

    [Theory]
    [InlineData(450, false)]
    [InlineData(451, true)]
    public void ExactDemandReleasesOnlyVerifiedSpareUnits(int held, bool canShip)
    {
        var budget = Budget(held, true, shops: Quotes("ordinary"), development: true)!;
        var sale = Trade(2, held);
        var ship = Trade(2, 1);
        sale.UnitPrice = ship.UnitPrice = 20;
        sale.ShopId = "Carpenter";
        budget.Apply("economy.sell_items", [sale], [], []);
        budget.Apply(Ship, [ship], [], []);
        Assert.False(sale.Available);
        Assert.Equal(held, sale.Quantity);
        Assert.Equal(canShip, ship.Available);
    }

    [Theory]
    [InlineData("ordinary", 4, 11, true)]
    [InlineData("ordinary", 4, 10, false)]
    [InlineData("ordinary", 51, 12, false)]
    [InlineData("low_stock", 4, 11, false)]
    [InlineData("stale_balance", 4, 11, false)]
    [InlineData("random", 4, 11, false)]
    [InlineData("barter", 4, 11, false)]
    [InlineData("unknown", 4, 11, false)]
    public void SaleDoesNotFundItsOwnReplenishment(string quote, int count, int price, bool allowed)
    {
        var budget = Budget(count, true, days: 2, shops: Quotes(quote), development: true)!;
        var sale = Trade(2, count);
        sale.ShopId = "Carpenter";
        sale.UnitPrice = price;
        sale.CandidateId = "sale";
        budget.Apply("economy.sell_items", [sale], [], []);
        Assert.Equal(allowed, sale.Available);
        if (allowed) Assert.Equal(10L * count, budget.ReplacementGold["sale"]);
        else Assert.Empty(budget.ReplacementGold);
    }

    [Fact]
    public void ProtectedResourceIsOnlyExposedForItsBoundCollection()
    {
        var budget = Budget(40, true, days: 2, development: true)!;
        var ship = Trade(2, 1, true);
        budget.Apply(Ship, [ship], [], []);
        var row = new StardewAI.Contracts.Training.PolicyEventCandidatePrediction
            { CandidateId = "first", OptionId = Ship, Parameters = ship.Parameters };
        Assert.True(ship.Available);
        Assert.Empty(TeacherProductionTradeBudget.WithoutCollectionOnly([row]));
        Assert.Single(TeacherProductionTradeBudget.WithoutCollectionOnly([row], ["first"]));
    }

    [Fact]
    public void NoLedgerCannotTurnUnknownSupplyIntoOrdinarySurplus()
    {
        var snapshot = MaterialTransferTestFixture.Snapshot(true);
        snapshot.State["player"] = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            inventory = new { status = "available", value = new[] { new { qualified_item_id = Wood, category = -16 } } }
        });
        var budget = TeacherProductionTradeBudget.Create(snapshot, null, null)!;
        var ship = Trade(2, 1);
        budget.Apply(Ship, [ship], [], []);
        Assert.False(ship.Available);
    }
}
