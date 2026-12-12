using StardewAI.RuntimePrimitives;

namespace StardewAI.Core.Tests;

public sealed class JunimoKartHazardWindowTests
{
    [Theory]
    [InlineData(16f, float.MaxValue)] // At x=116 the right edge only touches the rock.
    [InlineData(18f, 18f)]            // At x=118 there are two pixels of overlap.
    public void BoulderRequiresPositiveOverlapWithinLookahead(float lookahead, float expected)
    {
        var distance = JunimoKartHazardWindow.FirstOverlapDistance(
            100f, 120f, lookahead, 124f, 0f, -4, 8, (_, _) => true);
        Assert.Equal(expected, distance);
    }

    [Theory]
    [InlineData(12, 26f)] // Falls into the cart after the leading edge has passed.
    [InlineData(15, float.MaxValue)] // Activates just as the trailing edge clears.
    public void LateBoulderOnlyCountsWhileStillAlongside(int activationTick, float expected)
    {
        var distance = JunimoKartHazardWindow.FirstOverlapDistance(
            100f, 120f, 64f, 124f, 0f, -4, 8, (seconds, _) => seconds >= activationTick / 60f);
        Assert.Equal(expected, distance);
    }

    [Fact]
    public void ApproachingBubbleCanEnterFromBeyondCurrentLookahead()
    {
        // Initial gap 28. Closing by three pixels per tick, overlap starts on tick 10.
        var distance = JunimoKartHazardWindow.FirstOverlapDistance(
            100f, 120f, 22f, 136f, -60f, -4, 8, (_, _) => true);
        Assert.Equal(20f, distance);
    }

    [Fact]
    public void RecedingBubbleNeverOverlaps()
    {
        var distance = JunimoKartHazardWindow.FirstOverlapDistance(
            100f, 120f, 64f, 112f, 130f, -4, 8, (_, _) => true);
        Assert.Equal(float.MaxValue, distance);
    }

    [Fact]
    public void BubbleAlreadyBehindCartCenterMayStillOverlapItsRear()
    {
        var distance = JunimoKartHazardWindow.FirstOverlapDistance(
            100f, 120f, 64f, 94f, -60f, -4, 8, (_, _) => true);
        Assert.Equal(0f, distance);
    }
}
