using System.Text.Json.Serialization;

namespace StardewAI.Contracts.Training;

public sealed partial class TrainingExecutionRequest
{
    [JsonPropertyName("action_origin_connector_pickups")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ActionOriginConnectorPickups { get; set; }
}

public sealed partial class ActionOriginObservationReceipt
{
    [JsonPropertyName("connector_arrival_state_hash")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConnectorArrivalStateHash { get; set; }

    // Distinguish an observed, exhausted origin from an omitted tail after warping.
    [JsonPropertyName("connector_origin_remaining_groups")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ConnectorOriginRemainingGroups { get; set; }
}

public static class NativeConnectorPickupContract
{
    public static bool IsNeutral(string kind) => kind is "warp" or "door" or "building_door" or
        "action_warp" or "touch_action_warp" or "locked_door_warp" or "magic_warp";

    public static bool IsCompleteRequest(TrainingExecutionRequest request) => request.ActionOriginConnectorPickups &&
        request.ExecutionMode == "training_singleplayer" && request.OptionId == "executor.traverse_connector" &&
        request.SourcePlanningOptionId == request.OptionId && IsNeutral(request.ConnectorKind) &&
        !string.IsNullOrWhiteSpace(request.LocationId) && !string.IsNullOrWhiteSpace(request.ExpectedTargetLocation) &&
        request.ExpectedTargetLocation != request.LocationId && !string.IsNullOrWhiteSpace(request.ActionOriginObservationScopeId) &&
        request.ActionOriginSnapshotAnchor && request.ActionOriginToolInputs && request.ActionOriginInventoryPayload &&
        !request.ActionOriginWateringResources && !request.ActionOriginTillingResources;
}
