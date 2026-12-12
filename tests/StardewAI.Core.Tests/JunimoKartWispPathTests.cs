using StardewAI.RuntimePrimitives;

namespace StardewAI.Core.Tests;

public sealed class JunimoKartWispPathTests
{
    [Fact]
    public void PlayerSeesObservedBoxBeforeFirstWispMovement()
    {
        var path = new JunimoKartWispPath(0f, 100, 80, 100, 80);
        Assert.Equal((100, 80), path.TopLeftAtPlayerTick(1));
        Assert.Equal((163, 49), path.TopLeftAtPlayerTick(2));
    }

    [Theory]
    [InlineData(1f, 144, 73)]
    [InlineData(2f, 100, 64)]
    [InlineData(4f, 37, 77)]
    public void OffsetIsTruncatedBeforeTranslation(float age, int expectedLeft, int expectedTop)
    {
        var path = new JunimoKartWispPath(age, 100, 80, 120, 50);
        Assert.Equal((expectedLeft, expectedTop), path.TopLeftAtPlayerTick(2));
    }

    [Fact]
    public void LongJumpDoesNotAdvanceEarlierFramesForOtherCandidates()
    {
        var path = new JunimoKartWispPath(1f, 100, 80, 145, 73);
        var later = path.TopLeftAtPlayerTick(160);
        Assert.Equal((145, 73), path.TopLeftAtPlayerTick(1));
        Assert.Equal((144, 73), path.TopLeftAtPlayerTick(2));
        Assert.Equal(later, path.TopLeftAtPlayerTick(160));
    }
}
