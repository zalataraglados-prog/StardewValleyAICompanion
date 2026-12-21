using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;
using StardewAI.SharedNative;

static partial class Program
{
    // Only an explicit mechanical queue may share a snapshot boundary. Selected
    // objectives, prepared leases and owned prefixes have per-step obligations.
    private static async Task TryBatchMaterialTransfersAsync(HttpClient http, LiveTrainingOptions options,
        JsonObject[] items, TrainingExecutionRequest first, JsonObject? readiness)
    {
        if (items.Length is < 2 or > 36 || items.Length > options.MaxQueueItemAttempts ||
            first.OptionId != "executor.transfer_material" || first.ExecutionMode != "training_singleplayer" ||
            readiness?.Deserialize<ActionQueueDispatchReadiness>(JsonOptions) is not { Ready: true, Status: "not_applicable" } initial ||
            items.Any(i => ReadString(i, "option_id") != first.OptionId ||
                ReadString(i, "runtime_queue_id") != first.QueueId ||
                ReadString(i["normalized_command"] as JsonObject, "state_hash") != first.BeforeStateHash))
            return;

        var checks = new List<ActionQueueDispatchReadiness> { initial };
        var following = new List<TrainingExecutionRequest>();
        foreach (var item in items.Skip(1))
        {
            var check = await ReadDispatchReadinessAsync(http, options, item, first.BeforeStateHash, first.QueueId);
            if (check?.Deserialize<ActionQueueDispatchReadiness>(JsonOptions) is not { Ready: true, Status: "not_applicable" } ready)
                return;
            checks.Add(ready);
            following.Add(BuildExecutionRequest(options, item, first.BeforeStateHash, first.QueueId, first.SourcePlanningOptionId));
        }
        var batch = new MaterialTransferBatch { Following = following.ToArray(), DispatchChecks = checks.ToArray() };
        if (NativeMaterialTransferBatch.Compatible(first, batch)) first.MaterialTransferBatch = batch;
    }

    private static int RecordMaterialBatch(JsonObject execution, TrainingExecutionRequest first, JsonObject[] items, bool fresh)
    {
        var rows = execution["material_transfer_receipts"] as JsonArray;
        var expected = first.MaterialTransferBatch!.Following.Prepend(first).ToArray();
        var verified = fresh && ReadString(execution, "status") == "applied" &&
            ReadString(execution, "queue_item_id") == first.QueueItemId &&
            ReadString(execution, "queue_id") == first.QueueId &&
            ReadString(execution, "run_id") == first.RunId &&
            ReadString(execution, "before_state_hash") == first.BeforeStateHash &&
            ReadString(execution, "option_id") == first.OptionId &&
            execution["material_transfer_native_menu_opened"]?.GetValue<bool>() == true &&
            ReadString(execution, "primitive_verification_status") == "verified" &&
            execution["material_transfer_native_lock_released"]?.GetValue<bool>() == true &&
            rows?.Count == expected.Length;
        if (verified)
        {
            for (var i = 0; i < expected.Length; i++)
            {
                if (rows![i]?.Deserialize<TrainingExecutionResult>(JsonOptions) is not { Status: "applied",
                    PrimitiveVerificationStatus: "verified", MaterialTransferNativeLockReleased: true,
                    MaterialTransferNativeMenuOpened: true, MaterialTransferClickCount: > 0,
                    BlockReasons.Length: 0, MaterialTransferReceipts: null } receipt ||
                    receipt.QueueId != first.QueueId || receipt.QueueItemId != expected[i].QueueItemId ||
                    receipt.RunId != first.RunId || receipt.BeforeStateHash != first.BeforeStateHash ||
                    receipt.OptionId != first.OptionId ||
                    JsonSerializer.Serialize(receipt.MaterialTransferIntent) != JsonSerializer.Serialize(expected[i].MaterialTransferIntent) ||
                    JsonSerializer.Serialize(receipt.MaterialTransferProjection) != JsonSerializer.Serialize(expected[i].MaterialTransferProjection) ||
                    receipt.MaterialTransferSourceStackBefore != expected[i].MaterialTransferIntent!.ExpectedSourceStack ||
                    receipt.MaterialTransferSourceStackAfter != expected[i].MaterialTransferProjection!.SourceStackAfter ||
                    receipt.MaterialTransferDestinationQuantityBefore != expected[i].MaterialTransferProjection!.DestinationQuantityBefore ||
                    receipt.MaterialTransferDestinationQuantityAfter != expected[i].MaterialTransferProjection!.DestinationQuantityAfter)
                {
                    verified = false;
                    break;
                }
            }
        }
        execution["queue_execution_mode"] = "material_transfer_batch";
        execution["effective_queue_items"] = new JsonArray(items.Select(i => i.DeepClone()).ToArray());
        execution["selected_queue_candidate_completed"] = verified;
        if (!verified)
        {
            execution["selected_queue_redecision_required"] = true;
            execution["status"] = "blocked";
            execution["primitive_verification_status"] = "blocked";
            var reasons = execution["block_reasons"] as JsonArray;
            if (reasons is null) execution["block_reasons"] = reasons = new JsonArray();
            reasons.Add("material_transfer_batch_reconcile_required");
        }
        return Math.Clamp(rows?.Count ?? 1, 1, items.Length);
    }
}
