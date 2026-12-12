using StardewAI.RuntimePrimitives;

namespace StardewAI.Core.Tests;

public sealed class NativeWeedClearanceCompletionTests
{
    [Fact]
    public void RetainedNativeWeedToUnplantedHoeDirtStopsWithoutAnotherSwing()
    {
        Assert.True(NativeWeedClearanceCompletion.CanRetainHoeDirt(true, true, false, true, false));
    }

    [Theory]
    [InlineData(false, true, false, true, false)]
    [InlineData(true, false, false, true, false)]
    [InlineData(true, true, true, true, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, true, false, true, true)]
    public void DoesNotHideReplacementObjectsCropsOtherTerrainOrBlockers(bool weeds, bool hoe,
        bool objectPresent, bool unplantedDirt, bool otherBlocker)
    {
        Assert.False(NativeWeedClearanceCompletion.CanRetainHoeDirt(weeds, hoe, objectPresent, unplantedDirt, otherBlocker));
    }
}
