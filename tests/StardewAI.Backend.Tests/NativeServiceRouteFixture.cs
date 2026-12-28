using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Backend.Tests;

internal static class NativeServiceRouteFixture
{
    private static readonly MethodInfo Verify = typeof(MoneyRevenueCropSeedAcquisitionProofBuilder)
        .GetMethod("IsVerifiedNativeMapInitializationStep", BindingFlags.NonPublic | BindingFlags.Static)!;

    internal static bool Matches(SnapshotEnvelope before, SnapshotEnvelope after, string fault = "")
    {
        var item = new ActionQueueItem { OptionId = fault == "wrong_action" ? "executor.move_to_tile" : "executor.traverse_connector" };
        var step = new QueueExecutionStepReceipt
        {
            OptionId = item.OptionId, Status = "applied", AfterSnapshotFresh = fault != "stale",
            PrimitiveVerificationStatus = fault == "unverified" ? "rejected" : "verified",
            BeforeGameTick = before.GameTick, AfterGameTick = after.GameTick + (fault == "wrong_tick" ? 1 : 0),
            SourceStateHash = fault == "wrong_source" ? after.StateHash : before.StateHash, AfterStateHash = after.StateHash
        };
        return (bool)Verify.Invoke(null, [before, after, step, item])!;
    }
}
