using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;
using StardewAI.SharedNative;

static partial class Program
{
    private static async Task TryBatchMaterialTransfersAsync(HttpClient http, LiveTrainingOptions options,
        JsonObject[] queue, int start, int attempted, TrainingExecutionRequest first, JsonObject? readiness,
        SelectedQueueDecisionLease? lease, int selectedIndex, JsonObject snapshot, string goal)
    {
        var limit = Math.Min(36, Math.Min(queue.Length - start, options.MaxQueueItemAttempts - attempted));
        if (limit < 2 || first.OptionId != "executor.transfer_material" || first.ExecutionMode != "training_singleplayer" ||
            readiness?.Deserialize<ActionQueueDispatchReadiness>(JsonOptions) is not { Ready: true, Status: "not_applicable" } initial ||
            HasPriorityStoryEventInterrupt(snapshot)) return;

        // Only consecutive, already selected lines can share the current view.
        // A different chest, a lease boundary or an intervening action ends this group.
        var checks = new List<ActionQueueDispatchReadiness> { initial };
        var following = new List<TrainingExecutionRequest>();
        MaterialTransferBatch? accepted = null;
        for (var offset = 0; offset < limit; offset++)
        {
            var item = queue[start + offset];
            if (ReadString(item, "option_id") != first.OptionId ||
                ReadString(item, "runtime_queue_id") != first.QueueId ||
                ReadString(item["normalized_command"] as JsonObject, "state_hash") != first.BeforeStateHash) break;
            SelectedQueueCandidateLock? selected = null;
            if (lease is not null)
            {
                var index = QueueReplanFilter.ReadAcceptedCandidateIndex(item);
                if (index != selectedIndex + offset) break;
                selected = lease.CandidateAt(index);
                if (selected.OptionId != "inventory.transfer_item" || selected.ObjectiveContinuation is not null ||
                    EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(item) != selected.CandidateId) break;
                // Check the full remaining cost once, including the head, before any clicks.
                if (offset == 1 && !ValidateSelectedQueueBoundary(options, snapshot, queue[start..],
                    selectedIndex, index).Allowed) return;
            }
            if (offset == 0) continue;
            var planned = BuildExecutionRequest(options, item, first.BeforeStateHash, first.QueueId, first.SourcePlanningOptionId);
            if (planned.MaterialTransferIntent?.SourceNodeId != first.MaterialTransferIntent?.SourceNodeId ||
                planned.MaterialTransferIntent?.DestinationNodeId != first.MaterialTransferIntent?.DestinationNodeId ||
                planned.StandTileX != first.StandTileX || planned.StandTileY != first.StandTileY) break;

            if (selected is not null)
            {
                var fresh = await BuildQueueFromSelectedCandidateAsync(http, options, first.BeforeStateHash, goal, selected);
                if (ExecutableQueueItems(fresh.Queue) is not [var refreshed] ||
                    ReadString(refreshed, "option_id") != first.OptionId) break;
                var current = BuildExecutionRequest(options, refreshed, first.BeforeStateHash, first.QueueId, selected.OptionId);
                if (current.LocationId != planned.LocationId || current.TargetTileX != planned.TargetTileX ||
                    current.TargetTileY != planned.TargetTileY || current.StandTileX != planned.StandTileX ||
                    current.StandTileY != planned.StandTileY ||
                    JsonSerializer.Serialize(current.MaterialTransferIntent) != JsonSerializer.Serialize(planned.MaterialTransferIntent) ||
                    JsonSerializer.Serialize(current.MaterialTransferProjection) != JsonSerializer.Serialize(planned.MaterialTransferProjection))
                    break;
            }
            var check = await ReadDispatchReadinessAsync(http, options, item, first.BeforeStateHash, first.QueueId);
            var ready = check?.Deserialize<ActionQueueDispatchReadiness>(JsonOptions);
            if (ready is null || ready.CurrentLedgerId != initial.CurrentLedgerId ||
                ready.CurrentLedgerRevision != initial.CurrentLedgerRevision) return;
            if (!ready.Ready || ready.Status != "not_applicable") break;
            checks.Add(ready);
            following.Add(planned);
            var batch = new MaterialTransferBatch { Following = following.ToArray(), DispatchChecks = checks.ToArray() };
            if (!NativeMaterialTransferBatch.Compatible(first, batch)) break;
            accepted = batch;
        }
        first.MaterialTransferBatch = accepted;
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
