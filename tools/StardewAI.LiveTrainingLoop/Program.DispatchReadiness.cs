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
        // Prepared cooking retains GoalId as well as its hash, so losing only the hash must still reach the guard.
        var preparedCooking = parameters?.OfType<JsonObject>().Any(parameter =>
            StardewAI.Core.Execution.PreparedCookingConsumptionBinding.IsControlParameter(ReadStringOrEmpty(parameter, "name"))) == true ||
            optionId == StardewAI.Core.Strategy.PreparedInventoryConsumptionContract.Consumer &&
            !string.IsNullOrWhiteSpace(ReadStringOrEmpty(command, "goal_id"));
        if (!string.Equals(
                optionId,
                "executor.transfer_material",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "inventory.transfer_item",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.donate_museum_item",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.craft_machine_item",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.craft_storage_item",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.craft_quest_item",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.craft_crab_pot",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.craft_rain_totem",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.place_machine",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.place_storage",
                StringComparison.Ordinal) &&
            !string.Equals(
                optionId,
                "executor.remove_machine",
                StringComparison.Ordinal) && !preparedCooking && !localPlant && !bundleTrade)
        {
            return null;
        }

        var queueItemId = ReadStringOrEmpty(item, "queue_item_id");
        if (string.IsNullOrWhiteSpace(queueItemId))
        {
            throw new InvalidOperationException(
                "material-ledger guarded queue item did not include queue_item_id");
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
