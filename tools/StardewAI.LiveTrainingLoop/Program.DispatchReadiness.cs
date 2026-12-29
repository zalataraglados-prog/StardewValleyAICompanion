using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<(string Json, JsonObject Snapshot)?> ReadDispatchRecoveryOverrideAsync(
        HttpClient http, LiveTrainingOptions options, JsonObject queue, JsonObject item,
        string? snapshotUrlOverride, string? snapshotProfileOverride)
    {
        var planned = QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
            item["normalized_command"]?["parameters"] is JsonArray parameters &&
            parameters.OfType<JsonObject>().Any(p => ReadString(p, "name") == StardewAI.Core.Training.PlannedDayClose.DispatchParameter);
        var recovery = QueueContainsRecoveryWork(queue);
        if (recovery && !planned) return null;
        var clock = await ReadCurrentSnapshotAsync(http, options);
        var now = ReadInGameTime(clock.Snapshot);
        if (planned ? PlannedDispatchFits(item, now, recovery) : !GameClockBudgetPolicy.RecoveryWindowStarted(now))
            return null;

        var fresh = await ReadExecutionSnapshotAsync(http, options, forceRefresh: true,
            snapshotUrlOverride: snapshotUrlOverride, snapshotProfileOverride: snapshotProfileOverride);
        if (options.TargetExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer &&
            string.IsNullOrWhiteSpace(options.ExecutorOptionId) &&
            ReadStringOrEmpty(item, "option_id") == "executor.advance_story_event" &&
            item["normalized_command"]?.Deserialize<NormalizedCommand>(JsonOptions) is { } command &&
            fresh.Snapshot.Deserialize<SnapshotEnvelope>(JsonOptions) is { } snapshot &&
            ActionQueueCompiler.IsBoundSingleplayerStoryInterrupt(command, snapshot))
            return null;

        return fresh;
    }

    private static async Task<JsonObject?> ReadDispatchReadinessAsync(
        HttpClient http,
        LiveTrainingOptions options,
        JsonObject item,
        string stateHash,
        string queueId)
    {
        var optionId = ReadStringOrEmpty(item, "option_id");
        var command = item["normalized_command"] as JsonObject;
        var parameters = command?["parameters"] as JsonArray;
        var bundleTrade = optionId is "executor.sell_shop_item" or "executor.ship_inventory_item_to_bin"
            or "executor.social_interact" or "executor.quest_npc_interact" &&
            parameters?.OfType<JsonObject>().Any(p =>
                ReadStringOrEmpty(p, "name") == StardewAI.Core.Training.TeacherBundleTrade.Marker) == true;
        var localPlant = optionId == "executor.plant_seed" && parameters?.OfType<JsonObject>().Any(p =>
            ReadStringOrEmpty(p, "name") == StardewAI.Core.Strategy.LocalPlantingSupply.Marker) == true;
        // All cooking commands require revalidation. Also reject misplaced preparation controls.
        var preparedCooking = parameters?.OfType<JsonObject>().Any(parameter =>
            StardewAI.Core.Execution.PreparedCookingConsumptionBinding.IsControlParameter(ReadStringOrEmpty(parameter, "name"))) == true;
        // Pre-ledger queues can still name a real input stack. Only the backend knows
        // whether another decision reserved it after this item was compiled.
        var concreteMachineLoad = optionId == "executor.load_machine_input" &&
            !string.IsNullOrWhiteSpace(ReadQueueParameterString(item, "input_slot_index"));
        if (!concreteMachineLoad &&
            optionId is not ("rewards.claim_starter_gift" or "executor.transfer_material" or "inventory.transfer_item" or
                "executor.remove_machine" or "executor.water_crop") &&
            !ActionQueueDispatchReadinessService.RequiresMaterialGuard(optionId,
                ReadQueueParameterString(item, "machine_support_intent_id"),
                ReadQueueParameterString(item, "material_reservation_guard_status"),
                name => ReadQueueParameterString(item, name)) &&
            !ActionQueueDispatchReadinessService.RequiresPaymentCheck(optionId, name => ReadQueueParameterString(item, name)) &&
            !ActionQueueDispatchReadinessService.RequiresObjectInteractionCheck(optionId) &&
            !(optionId == "executor.traverse_connector" &&
                ActionQueueDispatchReadinessService.RequiresEntryGiftCheck(optionId,
                    ReadQueueParameterString(item, "expected_target_location"))) &&
            !ActionQueueDispatchReadinessService.RequiresHarvestCheck(optionId, name => ReadQueueParameterString(item, name)) &&
            !ActionQueueDispatchReadinessService.RequiresFishingCheck(optionId, name => ReadQueueParameterString(item, name)) &&
            !ActionQueueDispatchReadinessService.RequiresMineElevatorCheck(optionId, name => ReadQueueParameterString(item, name)) &&
            !preparedCooking && !localPlant && !bundleTrade)
        {
            return null;
        }

        var queueItemId = ReadStringOrEmpty(item, "queue_item_id");
        if (string.IsNullOrWhiteSpace(queueItemId))
        {
            throw new InvalidOperationException(
                "guarded queue item did not include queue_item_id");
        }
        var url = options.BackendUrl +
            "/api/v1/action-queues/" + Uri.EscapeDataString(queueId) +
            "/items/" + Uri.EscapeDataString(queueItemId) +
            "/dispatch-readiness?stateHash=" + Uri.EscapeDataString(stateHash);
        return await PostJsonStringAsync(http, url, item.ToJsonString(JsonOptions));
    }

    private static JsonObject DispatchRejectedExecution(
        JsonObject item,
        JsonObject readiness,
        string queueId,
        string stateHash,
        string reason)
    {
        var blockingReasons = readiness["blocking_reasons"] is JsonArray reasons
            ? JsonNode.Parse(reasons.ToJsonString())?.AsArray() ?? new JsonArray()
            : new JsonArray();
        blockingReasons.Add(reason);
        return new JsonObject
        {
            ["schema_version"] = "training_execution_result.v1",
            ["feedback_available"] = true,
            ["status"] = "blocked",
            ["failure_category"] = "controller_dispatch_guard",
            ["primitive_verification_status"] = "dispatch_rejected",
            ["primitive_verification_reasons"] = blockingReasons,
            ["effective_queue_id"] = queueId,
            ["queue_id"] = queueId,
            ["queue_item_id"] = ReadStringOrEmpty(item, "queue_item_id"),
            ["option_id"] = ReadStringOrEmpty(item, "option_id"),
            ["effective_before_state_hash"] = stateHash,
            ["effective_queue_item"] = JsonNode.Parse(item.ToJsonString()),
            ["dispatch_readiness"] = JsonNode.Parse(readiness.ToJsonString()),
            ["source"] = "controller_dispatch_guard"
        };
    }
}
