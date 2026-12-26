using StardewAI.Contracts.Options;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class TeacherTradeComparisonTests
{
    private static EventCandidate Route(int slot, string item, int price, int quantity = 1, int ticks = 420) => new()
    {
        CandidateId = $"route:{slot}:{item}", QualifiedItemId = item, SlotIndex = slot,
        Kind = "route_connector_tile", UnitPrice = price, Quantity = quantity, TotalValue = quantity * price,
        EstimatedTicks = ticks, Available = true, AllowedNow = true, AllowedToday = true
    };

    private static OptionAvailabilityEnvelope TradePool(EventCandidate[] ship, EventCandidate[] sell) => new()
    {
        TeacherTradeReplacementGold = new(),
        Options = [new() { OptionId = "economy.ship_items", EventCandidates = ship },
                   new() { OptionId = "economy.sell_items", EventCandidates = sell }]
    };

    [Theory]
    [InlineData(6, 10)]
    [InlineData(10, 6)]
    public void SameHopDifferentUnprotectedGoodsDoNotFollowSlotOrder(int first, int second)
    {
        var high = Route(first, "(O)16", 150);
        var low = Route(second, "(O)399", 110);
        var pool = TradePool([low, high], []);
        foreach (var goal in new[] { "grandpa.maximum_21", "goal.economy.earn_money" })
        {
            var ranked = new EventCandidateRanker().Rank(new(), pool, goal);
            Assert.Equal([high.CandidateId, low.CandidateId], ranked.Select(c => c.CandidateId));
            Assert.Equal([1, 2], ranked.Select(c => c.Rank));
        }
        pool.TeacherTradeReplacementGold = null;
        Assert.StartsWith("route:10:", new EventCandidateRanker().Rank(new(), pool, "grandpa.maximum_21")[0].CandidateId);
    }

    [Theory]
    [InlineData(9, 420, 0, true)]
    [InlineData(6, 420, 0, false)]
    [InlineData(9, 840, 0, false)]
    [InlineData(9, 420, 30, false)]
    [InlineData(9, 420, 22, true)]
    public void CompareActualStackAgainstOneOvernightUnit(int count, int ticks, int cost, bool sell)
    {
        var shop = Route(9, "(O)399", 8, count, ticks);
        var ship = Route(1, "(O)16", 50);
        var pool = TradePool([ship], [shop]);
        pool.TeacherTradeReplacementGold![shop.CandidateId] = cost;
        var ranked = new EventCandidateRanker().Rank(new(), pool, "goal.economy.earn_money");
        Assert.Equal(sell ? shop.CandidateId : ship.CandidateId, ranked.First().CandidateId);
        Assert.Equal(count, ranked.Single(c => c.CandidateId == shop.CandidateId).Quantity);
    }
}
