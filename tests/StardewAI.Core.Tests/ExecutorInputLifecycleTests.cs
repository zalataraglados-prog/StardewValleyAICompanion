using StardewAI.RuntimePrimitives;
using System.Collections.Concurrent;

namespace StardewAI.Core.Tests;

public sealed class ExecutorInputLifecycleTests
{
    [Fact]
    public void LateRequestSurvivesIdleUpdateUntilReleaseInOrderAndExactlyOnce()
    {
        var queue = new ConcurrentQueue<object>();
        // UpdateTicking observed an empty queue and froze this game tick.
        bool idlePauseApplied = queue.IsEmpty;
        var open = new object();
        var buy = new object();
        queue.Enqueue(open);
        Assert.False(ExecutorDispatch.TryTake(queue, idlePauseApplied, false, out var deferred));
        Assert.Null(deferred);
        queue.Enqueue(buy);

        // The next UpdateTicking sees work, releases the owned pause, and the game updates.
        idlePauseApplied = queue.IsEmpty;
        Assert.False(idlePauseApplied);
        Assert.True(ExecutorDispatch.TryTake(queue, idlePauseApplied, false, out var first));
        Assert.Same(open, first);
        Assert.True(ExecutorDispatch.TryTake(queue, false, false, out var second));
        Assert.Same(buy, second);
        Assert.False(ExecutorDispatch.TryTake(queue, false, false, out _));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void HeldStoryAndRunningWorldStillDispatch(bool idlePauseApplied, bool holdingStoryEvent)
    {
        var queue = new ConcurrentQueue<object>();
        var request = new object();
        queue.Enqueue(request);
        Assert.True(ExecutorDispatch.TryTake(queue, idlePauseApplied, holdingStoryEvent, out var result));
        Assert.Same(request, result);
        Assert.True(queue.IsEmpty);
    }

    [Fact]
    public void MovementLeaseSwitchesDirectionWithoutIntermediateRelease()
    {
        var lease = new MovementLease();

        Assert.True(lease.Acquire("runtime", 0, 1, out _));
        Assert.True(lease.Acquire("runtime", 1, 2, out _));

        Assert.Equal("runtime", lease.Owner);
        Assert.Equal(1, lease.Direction);
        Assert.Equal("direction_acquired_or_switched", lease.LastTransitionReason);
    }

    [Fact]
    public void MovementLeaseRejectsCompetingOwner()
    {
        var lease = new MovementLease();
        Assert.True(lease.Acquire("movement", 2, 1, out _));

        Assert.False(lease.Acquire("menu", 3, 2, out var reason));

        Assert.Equal("movement_lease_owned_by:movement", reason);
        Assert.Equal(2, lease.Direction);
    }

    [Fact]
    public void HeadlessMovementRepressesDirectionAfterUnobservedLeaseCycle()
    {
        var tracker = new MovementInputEdgeTracker();

        var initial = tracker.Observe(direction: 2, transitionTick: 1);
        var held = tracker.Observe(direction: 2, transitionTick: 1);
        var reacquired = tracker.Observe(direction: 2, transitionTick: 3);
        var released = tracker.Observe(direction: null, transitionTick: 4);

        Assert.Equal(2, initial.PressedDirection);
        Assert.Null(held.PressedDirection);
        Assert.Equal(2, reacquired.PressedDirection);
        Assert.Equal(2, reacquired.HeldDirection);
        Assert.Equal(2, released.ReleasedDirection);
        Assert.Null(released.HeldDirection);
    }

    [Fact]
    public void NativeToolCycleRequiresPressReleaseAndNativeSettlement()
    {
        var lifecycle = new NativeToolActionLifecycle();

        Assert.Equal(
            NativeToolActionCommand.Press,
            lifecycle.Advance(Idle()).Command);
        Assert.Equal(
            NativeToolActionCommand.Release,
            lifecycle.Advance(Using(canRelease: true)).Command);
        Assert.Equal(
            NativeToolActionCommand.None,
            lifecycle.Advance(Using(canRelease: false)).Command);
        Assert.Equal(
            NativeToolActionCommand.CycleCompleted,
            lifecycle.Advance(Idle()).Command);

        lifecycle.Reset();
        Assert.Equal(NativeToolActionPhase.Ready, lifecycle.Phase);
    }

    [Fact]
    public void NativeToolCycleBlocksWhenPressNeverStartsNativeAction()
    {
        var lifecycle = new NativeToolActionLifecycle(
            nativeStartTimeoutTicks: 1);
        lifecycle.Advance(Idle());

        Assert.Equal(
            NativeToolActionCommand.None,
            lifecycle.Advance(Idle()).Command);
        var blocked = lifecycle.Advance(Idle());

        Assert.Equal(NativeToolActionCommand.Block, blocked.Command);
        Assert.Equal("native_tool_action_did_not_start", blocked.Reason);
    }

    [Fact]
    public void NonChargeToolMayCompleteNativelyWithoutReleasePhase()
    {
        var lifecycle = new NativeToolActionLifecycle();
        lifecycle.Advance(Idle());
        Assert.Equal(
            NativeToolActionCommand.None,
            lifecycle.Advance(Using(canRelease: false)).Command);

        var completed = lifecycle.Advance(Idle());

        Assert.Equal(
            NativeToolActionCommand.CycleCompleted,
            completed.Command);
        Assert.Equal(
            "native_non_charge_tool_completed_without_explicit_release",
            completed.Reason);
    }

    [Fact]
    public void DiagnosticRingBufferKeepsOnlyNewestFramesInOrder()
    {
        var buffer = new ExecutorDiagnosticRingBuffer(2);
        buffer.Add(new ExecutorDiagnosticFrame { Tick = 1 });
        buffer.Add(new ExecutorDiagnosticFrame { Tick = 2 });
        buffer.Add(new ExecutorDiagnosticFrame { Tick = 3 });

        Assert.Equal(new long[] { 2, 3 }, buffer.Snapshot().Select(row => row.Tick));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmergencyReleaseCanSettleAfterTheNativeSwingWasUnobserved(bool startObserved)
    {
        var lifecycle = new NativeToolActionLifecycle(nativeStartTimeoutTicks: 1);
        Assert.Equal(NativeToolActionCommand.Press, lifecycle.Advance(Idle()).Command);
        if (startObserved) lifecycle.Advance(Using(canRelease: false));

        // Native updates and eating run while the combat observer is skipped.
        lifecycle.NotifyInputReleased();

        Assert.Equal(NativeToolActionCommand.CycleCompleted, lifecycle.Advance(Idle()).Command);
        Assert.Equal(NativeToolActionCommand.None, lifecycle.Advance(Idle()).Command);
    }

    [Fact]
    public void EmergencyReleaseStillWaitsForToolAndAnimationToFinish()
    {
        var lifecycle = new NativeToolActionLifecycle();
        lifecycle.Advance(Idle());
        lifecycle.NotifyInputReleased();

        Assert.Equal(NativeToolActionCommand.None, lifecycle.Advance(Using(canRelease: false)).Command);
        Assert.Equal(NativeToolActionCommand.None,
            lifecycle.Advance(new NativeToolActionObservation(false, false, false, true)).Command);
        Assert.Equal(NativeToolActionCommand.None,
            lifecycle.Advance(new NativeToolActionObservation(false, true, false, true)).Command);
        Assert.Equal(NativeToolActionCommand.CycleCompleted, lifecycle.Advance(Idle()).Command);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RepeatedEmergencyReleaseDoesNotExtendNativeCompletionDeadline(bool startObserved, bool releaseRequested)
    {
        var lifecycle = new NativeToolActionLifecycle(nativeCompletionTimeoutTicks: 1);
        lifecycle.Advance(Idle());
        if (startObserved) lifecycle.Advance(Using(canRelease: releaseRequested));
        lifecycle.NotifyInputReleased();
        Assert.Equal(NativeToolActionCommand.None, lifecycle.Advance(Using(canRelease: false)).Command);

        lifecycle.NotifyInputReleased();
        var blocked = lifecycle.Advance(Using(canRelease: false));

        Assert.Equal(NativeToolActionCommand.Block, blocked.Command);
        Assert.Equal("native_tool_action_completion_timeout", blocked.Reason);
    }

    [Fact]
    public void ExternalReleaseWithoutAnAttemptDoesNotInventACompletedCycle()
    {
        var lifecycle = new NativeToolActionLifecycle();
        lifecycle.NotifyInputReleased();
        Assert.Equal(NativeToolActionPhase.Ready, lifecycle.Phase);
        Assert.Equal(NativeToolActionCommand.Press, lifecycle.Advance(Idle()).Command);
    }

    [Fact]
    public void ExternalReleaseDoesNotReviveAnAlreadyBlockedAttempt()
    {
        var lifecycle = new NativeToolActionLifecycle(nativeStartTimeoutTicks: 0);
        lifecycle.Advance(Idle());
        Assert.Equal(NativeToolActionCommand.Block, lifecycle.Advance(Idle()).Command);
        lifecycle.NotifyInputReleased();
        Assert.Equal(NativeToolActionPhase.Blocked, lifecycle.Phase);
        Assert.Equal(NativeToolActionCommand.Block, lifecycle.Advance(Idle()).Command);
    }

    private static NativeToolActionObservation Idle() =>
        new(
            usingTool: false,
            canMove: true,
            canReleaseTool: false,
            pauseForSingleAnimation: false);

    private static NativeToolActionObservation Using(bool canRelease) =>
        new(
            usingTool: true,
            canMove: false,
            canReleaseTool: canRelease,
            pauseForSingleAnimation: true);
}
