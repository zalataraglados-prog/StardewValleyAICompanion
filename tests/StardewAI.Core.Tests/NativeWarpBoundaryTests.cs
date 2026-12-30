using StardewAI.RuntimePrimitives;

namespace StardewAI.Core.Tests;

public sealed class NativeWarpBoundaryTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void PendingExitCannotConfirmOrStartEvenOnTheSameMap(bool over, bool requested, bool warping)
    {
        var warp = new NativeWarpBoundary(over, requested, warping);
        Assert.False(warp.CanConfirmExit(eventSeen: true, markEventSeen: true, eventUp: false));
        Assert.False(warp.CanConfirmExit(eventSeen: false, markEventSeen: false, eventUp: false));
        Assert.Equal("movement_location_transition_pending", warp.MovementBlock("Town", "Town"));
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    public void SettledWarpPreservesNativeEventEvidence(bool seen, bool markSeen, bool up, bool complete)
    {
        var warp = new NativeWarpBoundary(false, false, false);
        Assert.Equal(complete, warp.CanConfirmExit(seen, markSeen, up));
    }

    [Theory]
    [InlineData("WizardHouse", "Forest", "movement_source_location_changed")]
    [InlineData("FarmHouse", "Cabin_1", "movement_source_location_changed")]
    [InlineData("MineShaft10", "MineShaft11", "movement_source_location_changed")]
    [InlineData("Forest", null, "movement_current_location_unavailable")]
    [InlineData("Forest", "Forest", null)]
    [InlineData(null, "Forest", null)]
    [InlineData("", "Town", null)]
    public void OnlyCheckTheSourceBeforeMoving(string? source, string? map, string? reason)
    {
        var warp = new NativeWarpBoundary(false, false, false);
        Assert.Equal(reason, warp.MovementBlock(source, map));
    }

    [Fact]
    public void StoryExitCanBeConfirmedAtLandingWithoutAuthorizingOldCoordinates()
    {
        var leaving = new NativeWarpBoundary(false, true, true);
        Assert.False(leaving.CanConfirmExit(true, true, false));
        var landed = new NativeWarpBoundary(false, false, false);
        Assert.True(landed.CanConfirmExit(true, true, false));
        Assert.Equal("movement_source_location_changed", landed.MovementBlock("WizardHouse", "Forest"));
        Assert.Null(landed.MovementBlock("Forest", "Forest"));
    }

    [Fact]
    public void StoryCompletionAndMovementStartBothCheckTheLiveWarp()
    {
        var story = RuntimeHarnessSources.LoadFile("ModEntry.StoryEvent.cs");
        var move = RuntimeHarnessSources.LoadFile("ModEntry.MovementSleep.cs");
        var end = story.IndexOf("CompleteStoryEventApplied(active, \"event_completed\")", StringComparison.Ordinal);
        var start = move.IndexOf("var startTile = Game1.player.TilePoint", StringComparison.Ordinal);
        Assert.True(end > 0 && start > 0);
        Assert.Contains("var warp = CurrentWarp;", story[..end], StringComparison.Ordinal);
        Assert.Contains("warp.CanConfirmExit(", story[..end], StringComparison.Ordinal);
        Assert.Contains("if (!warp.IsPending && ++active.MissingEventTicks", story, StringComparison.Ordinal);
        Assert.Contains("CurrentWarp.MovementBlock(", move[..start], StringComparison.Ordinal);
        Assert.Contains("Game1.currentLocation.NameOrUniqueName", move[..start], StringComparison.Ordinal);
        Assert.Contains("Game1.locationRequest is not null", move, StringComparison.Ordinal);
        Assert.Contains("Game1.isWarping", move, StringComparison.Ordinal);
    }
}
