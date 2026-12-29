using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed class NativePickupSettlementTests
{
    [Fact]
    public void ReleasesAsSoonAsTheLastMovingChunkIsGone()
    {
        // First day, pickup 186. Two units entered; one was still moving at tick 40.
        Assert.True(NativePickupSettlement.ShouldWait(0, 40, 3600, true));
        Assert.False(NativePickupSettlement.ShouldWait(1, 41, 3600, false));
        Assert.False(NativePickupSettlement.ShouldWait(0, 40, 3600, false));
    }

    [Theory]
    [InlineData(40, 3600, 30)]
    [InlineData(3599, 3600, 1)]
    [InlineData(3600, 3600, 0)]
    public void CannotConvertSuccessfulPickupIntoParentTimeout(int elapsed, int limit, int expected)
    {
        var waited = 0;
        while (waited <= 30 && NativePickupSettlement.ShouldWait(waited, elapsed + waited, limit, true))
            waited++;
        Assert.Equal(expected, waited);
        Assert.False(NativeCombatBudget.ParentTimedOut(elapsed + waited, 0, limit));
    }
}
