using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;

namespace StardewAI.GoalConditionedBootstrap;

public static partial class MoneyRevenueCropNativeLifecycleProofBuilder
{
    // Only Preparation supplies a guard for the extra immutable product artifacts.
    // A standalone aggregate or an ordinary historical route stays inventory-neutral.
    private static bool VerifyConnectorCollection(LoadedTransition transition, string target,
        Action<VerifiedNativeActionFrame> retain)
    {
        if (transition.Request.ExecutorVersion != PolicyTrajectoryVersionPins.ProductExecutor ||
            transition.Receipt.StepResults is not [var step]) return false;
        var aggregate = CurrentTeacherFrontierSupport.Read<JsonElement>(transition.ReceiptPath, "connector receipt")
            .GetProperty("step_results")[0];
        if (!aggregate.TryGetProperty("action_origin_observation", out var wire) || wire.ValueKind != JsonValueKind.Object)
            return false;
        var path = CurrentTeacherFrontierSupport.RequiredString(aggregate, "execution_path");
        var frame = NativeExecutionFrameReader.ReadVerifiedProduct(transition.QueuePath, path, step.AfterSnapshotPath);
        var request = frame.Request;
        var result = frame.Result;
        Require(NativeConnectorPickupContract.IsCompleteRequest(request) && request.ExpectedTargetLocation == target &&
                request.RunId == transition.Request.RunId && request.QueueItemId == step.QueueItemId &&
                request.QueueId == step.QueueId && request.RequestNonce == CurrentTeacherFrontierSupport.RequiredString(aggregate, "execution_request_nonce") &&
                SamePath(frame.BeforeSnapshotPath, transition.BeforePath) &&
                EqualJson(frame.Before, transition.Before) && EqualJson(frame.After, transition.After) &&
                result.Status == step.Status && result.PrimitiveKind == step.PrimitiveKind &&
                result.PrimitiveVerificationStatus == step.PrimitiveVerificationStatus &&
                result.BlockReasons.SequenceEqual(step.BlockReasons, StringComparer.Ordinal),
            "Connector collection does not match its bound queue, step or snapshots.");
        var native = CurrentTeacherFrontierSupport.Read<JsonElement>(path, "connector native result");
        foreach (var field in new[] { "action_origin_observation", "changed_facts", "product_receipt_id",
                     "product_request_sha256", "execution_request_sha256", "product_before_game_tick", "product_after_game_tick" })
            Require(aggregate.TryGetProperty(field, out var value) && native.TryGetProperty(field, out var raw) &&
                EqualJson(value, raw), "Connector aggregate differs from native receipt: " + field);
        Require(wire.TryGetProperty("after_debris", out var tail) && tail.ValueKind == JsonValueKind.Array &&
                result.ActionOriginObservation is { } observation &&
                native.GetProperty("product_before_game_tick").GetInt64() <= observation.BeforeGameTick &&
                SamePath(frame.SourcePaths["journal"], CurrentTeacherFrontierSupport.RequiredString(aggregate, "execution_request_journal_path")),
            "Connector collection lacks its original request, timing or tail.");
        foreach (var snapshot in new[] { frame.Before, frame.After })
            Require(NativeExecutionSourceSupport.Value(snapshot, "environment", "training_run_id").GetString() == request.RunId &&
                NativeExecutionSourceSupport.Value(snapshot, "environment", "save_isolation_path").GetString() == request.SaveIsolationPath &&
                NativeExecutionSourceSupport.Value(snapshot, "environment", "training_mode").GetString() == "1",
                "Connector collection changed its isolated environment.");
        _ = NativeOutputObservationBoundary.ReadConnectorPickups(request, result, frame.Before, frame.After);
        retain(frame);
        return true;
    }
}
