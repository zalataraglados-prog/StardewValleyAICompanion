using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;

namespace StardewAI.LiveTrainingLoop;

internal static class NativeConnectorExecutionObservation
{
    private static bool IsIsolatedProduct(LiveTrainingOptions options) =>
        options.UseProductExecutor && options.UseRuntimeTestHarnessExecutor && options.RequireExecutorFeedback &&
        options.SkipTraining && options.TargetExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer;

    internal static bool CanObserve(LiveTrainingOptions options, JsonObject before, JsonObject queue) =>
        IsIsolatedProduct(options) && queue["items"] is JsonArray { Count: 1 } items &&
        items[0]?["option_id"]?.ToString() == "executor.traverse_connector" &&
        before["state"]?["current_location"]?["debris"] is JsonObject debris &&
        debris["status"]?.ToString() == "available" && debris["value"] is JsonArray drops &&
        drops.Any(row => row?["pickup_executor_status"]?.ToString() == "covered_by_current_location_debris_pickup");

    internal static void Apply(LiveTrainingOptions options, TrainingExecutionRequest request)
    {
        if (!options.ObserveOwnedConnectorPickups || !options.UseOwnedSupportingQueueBoundary ||
            options.ObserveSelectedWateringResources || options.ObserveSelectedTillingResources ||
            !IsIsolatedProduct(options) || options.ExecutionSnapshotProfile != "full")
            throw new InvalidDataException("Connector pickups require an isolated owned product hop.");
        request.ActionOriginObservationScopeId = NativeOutputObservationMode.CreateIdentityScope(options, request);
        request.ActionOriginConnectorPickups = request.ActionOriginSnapshotAnchor = true;
        request.ActionOriginToolInputs = request.ActionOriginInventoryPayload = true;
        if (!NativeConnectorPickupContract.IsCompleteRequest(request))
            throw new InvalidDataException("Connector pickup observation lost its original neutral hop.");
    }
}
