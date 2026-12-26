using StardewAI.RuntimePrimitives;

namespace StardewAI.Core.Tests;

public sealed class NativeHeavyHitterProgressTests
{
    private static readonly NativeToolActionObservation Idle = new(false, true, false, false);

    [Fact]
    public void MapEntryMissesDoNotSpendTheThreeHitsOrAllowEarlySlotRestore()
    {
        var progress = new NativeHeavyHitterProgress(3, 5);
        for (int i = 0; i < 12; i++)
        {
            progress.MarkActionIssued();
            progress.ObservePulse(Idle, true, false, 3);
            Assert.Equal(NativeToolActionCommand.None, progress.ObservePulse(Idle, false, false, 3).Command);
        }
        Assert.Equal(0, progress.SwingCount);

        for (int hp = 2; hp >= 0; hp--)
        {
            var gone = hp == 0;
            int? remaining = gone ? null : hp;
            progress.MarkActionIssued();
            progress.ObservePulse(new(true, false, false, true), true, false, hp + 1);
            foreach (var busy in new NativeToolActionObservation[]
                { new(true, false, false, true), new(false, false, false, false), new(false, true, false, true) })
            {
                Assert.Equal(NativeToolActionCommand.None, progress.ObservePulse(busy, false, gone, remaining).Command);
                Assert.False(progress.CanIssueAction());
                Assert.Equal(2 - hp, progress.SwingCount);
            }
            Assert.Equal(NativeToolActionCommand.CycleCompleted, progress.ObservePulse(Idle, false, gone, remaining).Command);
        }
        Assert.Equal(new[] { 3, 2, 1, 0 }, progress.ObservedHealth);
        Assert.Equal(3, progress.SwingCount);
        Assert.Equal(NativeToolActionCommand.Block, progress.ObservePulse(Idle, false, true, null).Command);
        Assert.Equal(3, progress.SwingCount);
    }

    [Fact]
    public void UnacknowledgedInputStopsWithItsOwnReasonAndNoClaimedHits()
    {
        var progress = new NativeHeavyHitterProgress(3, 5);
        NativeToolActionDecision result = default;
        for (int i = 0; i < 30; i++)
        {
            progress.MarkActionIssued();
            progress.ObservePulse(Idle, true, false, 3);
            result = progress.ObservePulse(Idle, false, false, 3);
            if (result.Command == NativeToolActionCommand.Block)
                break;
        }
        Assert.Equal(NativeToolActionCommand.Block, result.Command);
        Assert.Equal("native_tool_action_did_not_start", result.Reason);
        Assert.Equal(0, progress.SwingCount);
        Assert.Equal(new[] { 3 }, progress.ObservedHealth);
    }

    [Fact]
    public void RealSwingWithNoDamageStillConsumesBudgetAndAnUnownedRemovalDoesNotSucceed()
    {
        var progress = new NativeHeavyHitterProgress(3, 1);
        Assert.Equal(NativeToolActionCommand.Block, progress.ObservePulse(Idle, false, true, null).Command);
        progress.MarkActionIssued();
        progress.ObservePulse(new(true, false, true, false), true, false, 3);
        Assert.Equal(NativeToolActionCommand.CycleCompleted, progress.ObservePulse(Idle, false, false, 3).Command);
        Assert.False(progress.CanIssueAction());
        Assert.Equal(1, progress.SwingCount);
        Assert.Equal(new[] { 3 }, progress.ObservedHealth);
    }

    [Fact]
    public void CompletedActionsConsumeBudgetAndRecordObservedHealth()
    {
        var progress = new NativeHeavyHitterProgress(4, 2);

        progress.MarkActionIssued();
        progress.RecordCompletedSwing(2);
        progress.MarkActionIssued();
        progress.RecordRemoval();

        Assert.Equal(2, progress.SwingCount);
        Assert.False(progress.ActionIssued);
        Assert.False(progress.CanIssueAction());
        Assert.Equal(new[] { 4, 2, 0 }, progress.ObservedHealth);
    }

    [Fact]
    public void AnimationPollingCannotDoubleCountOneIssuedAction()
    {
        var progress = new NativeHeavyHitterProgress(3, 3);

        progress.RecordCompletedSwing(2);
        progress.MarkActionIssued();
        progress.MarkActionIssued();
        progress.RecordCompletedSwing(2);
        progress.RecordCompletedSwing(1);

        Assert.Equal(1, progress.SwingCount);
        Assert.Equal(new[] { 3, 2 }, progress.ObservedHealth);
    }
}
