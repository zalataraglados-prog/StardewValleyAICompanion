using StardewAI.RuntimePrimitives;

namespace StardewAI.Core.Tests;

public sealed class JunimoKartApproachTests
{
    private const float Clear = float.MaxValue;

    [Theory]
    [InlineData(40, false, true)]  // Don't waste the jump on a clear approach.
    [InlineData(12, true, true)]   // A failed plan can still be retried.
    [InlineData(4, true, false)]   // No more rolling at the edge.
    public void BareGapReservesTheJumpForTheEdge(float gap, bool plan, bool retry)
    {
        var approach = new JunimoKartApproach(gap, Clear, 0, Clear, 2, 100);
        Assert.Equal(plan, approach.ShouldPlan(44));
        Assert.Equal(retry, approach.CanRetry);
        Assert.Equal(100 + gap, approach.MinimumLandingX);
    }

    [Fact]
    public void SolidObstacleRequiresRearClearance()
    {
        var approach = new JunimoKartApproach(60, 24, 140, Clear, 2, 100);
        Assert.True(approach.ShouldPlan(44));
        Assert.Equal(140, approach.MinimumLandingX);
    }

    [Fact]
    public void MovingThreatCanForceEarlierLaunchWithoutStaticPadding()
    {
        var approach = new JunimoKartApproach(24, Clear, 0, 16, 2, 100);
        Assert.True(approach.ShouldPlan(44));
        Assert.False(approach.CanRetry);
        Assert.Equal(116, approach.MinimumLandingX);
    }

    [Fact]
    public void AirborneThreatOpensEarlySearchWindowEvenOnAClearRail()
    {
        var approach = new JunimoKartApproach(32, Clear, 0, Clear, 2, 100);
        Assert.False(approach.ShouldPlan(44));
        Assert.True(approach.ShouldPlan(44, movingNearby: true));
        Assert.True(approach.CanRetry);
    }

    [Fact]
    public void FasterApproachRequiresMoreRoom()
    {
        var approach = new JunimoKartApproach(16, Clear, 0, Clear, 6, 100);
        Assert.True(approach.ShouldPlan(44));
    }
}
