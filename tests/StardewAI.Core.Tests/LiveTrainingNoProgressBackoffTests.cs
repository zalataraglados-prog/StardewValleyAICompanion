using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class LiveTrainingNoProgressBackoffTests
{
    [Fact]
    public void RepeatedSemanticBlockUsesExponentialCappedDelay()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);

        Assert.Equal(5000, policy.Observe(BlockedQueue()).DelayMs);
        Assert.Equal(10000, policy.Observe(BlockedQueue()).DelayMs);
        Assert.Equal(20000, policy.Observe(BlockedQueue()).DelayMs);
        Assert.Equal(40000, policy.Observe(BlockedQueue()).DelayMs);
        Assert.Equal(60000, policy.Observe(BlockedQueue()).DelayMs);
        Assert.Equal(60000, policy.Observe(BlockedQueue()).DelayMs);
    }

    [Fact]
    public void ChangedSemanticBlockRestartsDelay()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        policy.Observe(BlockedQueue());
        policy.Observe(BlockedQueue());

        var changed = BlockedQueue();
        changed["compiler_diagnostics"] = new JsonArray(
            "different_block");
        var decision = policy.Observe(changed);

        Assert.Equal(1, decision.Streak);
        Assert.Equal(5000, decision.DelayMs);
    }

    [Fact]
    public void BlockedHeadWithPendingTailReachesLimitDespiteFreshQueueIds()
    {
        var policy = new NoProgressBackoffPolicy(0, 0);
        var queue = BlockedInteraction();
        queue["items"]!.AsArray().Add(ExecutableSleepQueue()["items"]![0]!.DeepClone());
        for (var i = 1; i <= 8; i++)
        {
            queue["queue_id"] = "new." + i;
            var decision = policy.Observe(queue, continueAfterBlockedQueueItems: true);
            Assert.Equal(i, decision.Streak);
            Assert.Equal(i == 8, NoProgressBackoffPolicy.ReachedLimit(decision, 8));
        }
    }

    [Fact]
    public void PendingPrefixOnlyResetsBackoffWhenPartialDispatchIsAllowed()
    {
        var policy = new NoProgressBackoffPolicy(0, 0);
        var queue = BlockedInteraction();
        queue["items"]!.AsArray().Insert(0, ExecutableSleepQueue()["items"]![0]!.DeepClone());
        Assert.True(policy.Observe(queue).NoProgress);
        Assert.False(policy.Observe(queue, continueAfterBlockedQueueItems: true).NoProgress);
        Assert.Equal(1, policy.Observe(queue).Streak);
    }

    [Fact]
    public void ExecutableQueueResetsStreak()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        policy.Observe(BlockedQueue());
        policy.Observe(BlockedQueue());

        var executable = new JsonObject
        {
            ["status"] = "pending",
            ["items"] = new JsonArray(new JsonObject
            {
                ["option_id"] = "executor.wait_ticks",
                ["status"] = "pending"
            })
        };
        var progress = policy.Observe(executable);
        var nextBlock = policy.Observe(BlockedQueue());

        Assert.False(progress.NoProgress);
        Assert.Equal(0, progress.DelayMs);
        Assert.Equal(1, nextBlock.Streak);
        Assert.Equal(5000, nextBlock.DelayMs);
    }

    [Fact]
    public void RepeatedVerifiedRecoveryWaitBacksOffWithoutCountingProgress()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        var queue = RecoveryRefreshWaitQueue();
        var execution = VerifiedWaitExecution();

        Assert.False(policy.Observe(queue).NoProgress);
        Assert.Equal(
            5000,
            policy.ObserveExecution(queue, execution).DelayMs);
        Assert.False(policy.Observe(queue).NoProgress);
        Assert.Equal(
            10000,
            policy.ObserveExecution(queue, execution).DelayMs);
    }

    [Fact]
    public void ProfessionInputSettleWaitDoesNotCountAsVerifiedProgress()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        var queue = RecoveryRefreshWaitQueue();
        queue["items"]![0]!["source_action_id"] =
            "recovery_wait_for_level_up_profession_input_0_5_0_1." +
            "profession_input_settle_wait.0";

        Assert.False(policy.Observe(queue).NoProgress);

        var decision = policy.ObserveExecution(
            queue,
            VerifiedWaitExecution());

        Assert.True(decision.NoProgress);
        Assert.Equal(1, decision.Streak);
        Assert.Equal(5000, decision.DelayMs);
    }

    [Fact]
    public void ProfessionInputSettleRemainsControlOnlyAcrossClockBoundary()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        var queue = RecoveryRefreshWaitQueue();
        queue["items"]![0]!["source_action_id"] =
            "recovery_wait_for_level_up_profession_input_0_5_0_1." +
            "profession_input_settle_wait.0";
        var execution = VerifiedWaitExecution();
        execution["changed_facts"]!.AsArray().Add(new JsonObject
        {
            ["path"] = "time.time",
            ["before"] = "600",
            ["after"] = "610"
        });

        var decision = policy.ObserveExecution(queue, execution);

        Assert.True(decision.NoProgress);
        Assert.Equal(1, decision.Streak);
    }

    [Fact]
    public void RecoveryWaitWithUnchangedClockStillCountsAsNoProgress()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        var execution = VerifiedWaitExecution();
        execution["changed_facts"]!.AsArray().Add(new JsonObject
        {
            ["path"] = "time.time",
            ["before"] = "600",
            ["after"] = "600"
        });

        var decision = policy.ObserveExecution(
            RecoveryRefreshWaitQueue(),
            execution);

        Assert.True(decision.NoProgress);
        Assert.Equal(1, decision.Streak);
    }

    [Fact]
    public void OrdinaryWaitIsNotTreatedAsRecoveryNoProgress()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        var queue = RecoveryRefreshWaitQueue();
        queue["items"]![0]!["source_action_id"] =
            "shop_wait_until_open.wait.0";

        var decision = policy.ObserveExecution(
            queue,
            VerifiedWaitExecution());

        Assert.False(decision.NoProgress);
        Assert.Equal(0, decision.DelayMs);
    }

    [Fact]
    public void RecoveryWaitWithRealChangedFactResetsBackoff()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        var queue = RecoveryRefreshWaitQueue();
        policy.Observe(queue);
        policy.ObserveExecution(queue, VerifiedWaitExecution());

        var execution = VerifiedWaitExecution();
        execution["changed_facts"]!.AsArray().Add(
            new JsonObject
            {
                ["path"] = "time.time",
                ["before"] = "810",
                ["after"] = "820"
            });
        var progress = policy.ObserveExecution(queue, execution);
        var nextBlock = policy.Observe(BlockedQueue());

        Assert.False(progress.NoProgress);
        Assert.Equal(1, nextBlock.Streak);
    }

    [Fact]
    public void DisabledPolicyStillTracksWithoutAddingDelay()
    {
        var policy = new NoProgressBackoffPolicy(0, 0);

        var decision = policy.Observe(BlockedQueue());

        Assert.True(decision.NoProgress);
        Assert.Equal(1, decision.Streak);
        Assert.Equal(0, decision.DelayMs);
    }

    [Fact]
    public void PositiveLimitStopsOnlyAtTheConfiguredNoProgressStreak()
    {
        var below = new NoProgressBackoffDecision(true, 7, 60000, "wait");
        var reached = new NoProgressBackoffDecision(true, 8, 60000, "wait");

        Assert.False(NoProgressBackoffPolicy.ReachedLimit(below, 8));
        Assert.True(NoProgressBackoffPolicy.ReachedLimit(reached, 8));
        Assert.False(NoProgressBackoffPolicy.ReachedLimit(reached, 0));
        Assert.False(NoProgressBackoffPolicy.ReachedLimit(
            reached with { NoProgress = false },
            8));
    }

    [Fact]
    public void RepeatedUnverifiedExecutionUsesIndependentSemanticBackoff()
    {
        var policy = new NoProgressBackoffPolicy(5000, 60000);
        var queue = ExecutableSleepQueue();
        var execution = BlockedSleepExecution();

        Assert.Equal(
            5000,
            policy.ObserveUnverifiedExecution(queue, execution).DelayMs);
        Assert.Equal(
            10000,
            policy.ObserveUnverifiedExecution(queue, execution).DelayMs);
        Assert.Equal(
            20000,
            policy.ObserveUnverifiedExecution(queue, execution).DelayMs);

        execution["block_reasons"] = new JsonArray(
            "sleep_prompt_not_open");
        var changed = policy.ObserveUnverifiedExecution(queue, execution);
        Assert.Equal(1, changed.Streak);
        Assert.Equal(5000, changed.DelayMs);
    }

    private static JsonObject BlockedInteraction() => new()
    {
        ["status"] = "blocked",
        ["items"] = new JsonArray(new JsonObject
        {
            ["option_id"] = "executor.interact",
            ["status"] = "blocked",
            ["blocking_reasons"] = new JsonArray("interact_unsupported_action_branch_at_target")
        })
    };

    private static JsonObject BlockedQueue()
    {
        return new JsonObject
        {
            ["status"] = "blocked",
            ["compiler_diagnostics"] = new JsonArray(
                "empty_action_list"),
            ["items"] = new JsonArray()
        };
    }

    private static JsonObject RecoveryRefreshWaitQueue()
    {
        return new JsonObject
        {
            ["status"] = "pending",
            ["items"] = new JsonArray(new JsonObject
            {
                ["option_id"] = "executor.wait_ticks",
                ["status"] = "pending",
                ["source_action_id"] =
                    "recovery_refresh_plan_after_stabilization.refresh_wait.0"
            })
        };
    }

    private static JsonObject VerifiedWaitExecution()
    {
        return new JsonObject
        {
            ["status"] = "applied",
            ["primitive_kind"] = "wait_ticks",
            ["primitive_verification_status"] = "verified",
            ["changed_facts"] = new JsonArray(new JsonObject
            {
                ["path"] = "executor.wait_ticks",
                ["before"] = "0",
                ["after"] = "30"
            })
        };
    }

    private static JsonObject ExecutableSleepQueue()
    {
        return new JsonObject
        {
            ["status"] = "pending",
            ["items"] = new JsonArray(new JsonObject
            {
                ["option_id"] = "executor.sleep",
                ["status"] = "pending"
            })
        };
    }

    private static JsonObject BlockedSleepExecution()
    {
        return new JsonObject
        {
            ["option_id"] = "executor.sleep",
            ["status"] = "blocked",
            ["primitive_kind"] = "sleep",
            ["primitive_verification_status"] = "blocked",
            ["block_reasons"] = new JsonArray(
                "movement_no_collision_safe_path")
        };
    }
}
