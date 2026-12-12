using StardewAI.RuntimePrimitives;

namespace StardewAI.Core.Tests;

public sealed class JunimoKartPickupRouteTests
{
    [Fact]
    public void ARewardCrossedDuringFlightCountsOnlyOnce()
    {
        var route = new JunimoKartPickupRoute();
        foreach (var (x, y) in new[] { (90, 140), (96, 112), (100, 108), (104, 105), (140, 140) })
            route.Observe(0, false, 96, 96, 104, 104, x, y);
        Assert.Equal(1, route.Coins);
        Assert.Equal(30, route.Value(0));
    }

    [Theory]
    [InlineData(92.99f, 110f, 0)]
    [InlineData(93f, 110f, 1)]
    [InlineData(108f, 110f, 0)]
    [InlineData(100f, 116f, 0)]
    [InlineData(100f, 96f, 0)]
    public void PositiveAreaRequiredAfterIntegerTruncation(float x, float y, int expected)
    {
        var route = new JunimoKartPickupRoute();
        route.Observe(0, false, 96, 96, 104, 104, x, y);
        Assert.Equal(expected, route.Coins);
    }

    [Fact]
    public void StayOnRailForThirdFruitRatherThanJumpForCoins()
    {
        var ground = new JunimoKartPickupRoute();
        var air = new JunimoKartPickupRoute();
        ground.Observe(0, true, 90, 98, 102, 110, 95, 106);
        for (var i = 1; i <= 3; i++)
            air.Observe(i, false, 98, 50, 106, 58, 100, 60);
        var difference = air.Value(2) - ground.Value(2);
        Assert.Equal(-5910, difference);
        Assert.False(JunimoKartPickupRoute.MayPrefer(96, 96, true, difference));
        Assert.Equal(1000, ground.Value(1));
    }

    [Fact]
    public void FruitSetCompletionIsConsideredOnlyOnce()
    {
        var route = new JunimoKartPickupRoute();
        foreach (var index in new[] { 0, 31, 63, 63 })
            route.Observe(index, true, 95, 95, 107, 107, 100, 110);
        Assert.Equal(3, route.Fruits);
        Assert.Equal(8000, route.Value(0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            route.Observe(64, true, 95, 95, 107, 107, 100, 110));
    }

    [Theory]
    [InlineData(32, 96, true, 30, true)]
    [InlineData(28, 96, true, 6000, false)]
    [InlineData(96, 96, true, 0, false)]
    [InlineData(80, 96, false, 30, true)]
    [InlineData(76, 96, false, 6000, false)]
    [InlineData(12, 16, false, 1000, false)]
    public void ProtectRunwayBeforePreferringReward(
        float runway, float safest, bool optional, int gain, bool expected)
    {
        Assert.Equal(expected, JunimoKartPickupRoute.MayPrefer(runway, safest, optional, gain));
    }

    [Theory]
    [InlineData(4, 100, true, 0, true)]
    [InlineData(0, 100, false, 0.1f, true)]
    [InlineData(0, 100, false, 0.033f, false)]
    [InlineData(4, 8, true, 0, false)]
    public void WaitOnlyWhileNativeJumpRemainsAvailableAndNoThreatIsClose(
        float gap, float contact, bool grounded, float grace, bool wait)
    {
        Assert.Equal(wait, JunimoKartPickupRoute.CanRetryEdge(gap, contact, grounded, grace, 120));
    }
}
