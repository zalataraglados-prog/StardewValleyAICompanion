using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<JsonObject> ExecuteRuntimeTestHarnessCoreAsync(
        HttpClient http,
        HttpClient executorHttp,
        LiveTrainingOptions options,
        int iteration,
        string beforeSnapshotPath,
        JsonObject beforeSnapshot,
        JsonObject queue,
        string stateHash,
        string queueId,
        string decisionModelPlanPath,
        string decisionRankingPath,
        string decisionCompiledQueuePath,
        string decisionSnapshotPath,
        string decisionSourceStateHash,
        string initialSelectedCandidateId,
        int initialSelectedQueueIndex,
        string initialMechanicalCompiledQueuePath,
        JsonObject? objectiveContinuation,
        List<JsonObject> suppressedObjectiveContinuations,
        bool useDailyPlanDecisionLease = true,
        string? executionSnapshotUrlOverride = null,
        string? executionSnapshotProfileOverride = null,
        ICropTeacherSeedPrefixRuntime? seedPrefix = null)
    {
        var useDailyPlan = options.UseDailyPlan && useDailyPlanDecisionLease;
        var queueItems = ExecutableQueueItems(queue);
        if (!string.IsNullOrWhiteSpace(options.ExecutorOptionId))
        {
            queueItems = queueItems.Take(1).ToArray();
        }
        if (queueItems.Length == 0)
        {
            throw new InvalidOperationException("compiled queue did not include executable queue items");
        }

        SelectedQueueDecisionLease? selectedQueueDecision = null;
        if (useDailyPlan)
        {
            selectedQueueDecision = SelectedQueueDecisionLease.Load(
                decisionCompiledQueuePath,
                decisionRankingPath);
            var initialIndex = initialSelectedQueueIndex >= 0
                ? initialSelectedQueueIndex
                : QueueReplanFilter.ReadAcceptedCandidateIndex(queueItems[0]);
            var currentCandidate = selectedQueueDecision.CandidateAt(initialIndex);
            var isFreshSingleCandidateQueue = !string.Equals(
                Path.GetFullPath(decisionCompiledQueuePath),
                Path.GetFullPath(initialMechanicalCompiledQueuePath),
                StringComparison.OrdinalIgnoreCase);
            if (isFreshSingleCandidateQueue)
            {
                foreach (var item in queueItems)
                {
                    QueueReplanFilter.StampSelectedQueueIdentity(
                        item,
                        currentCandidate.CandidateId,
                        currentCandidate.QueueIndex);
                }

                var originalQueue = JsonNode.Parse(
                    await File.ReadAllTextAsync(decisionCompiledQueuePath))?.AsObject()
                    ?? throw new InvalidOperationException(
                        "selected queue decision compiled queue is invalid");
                var lockedSuffix = ExecutableQueueItems(originalQueue)
                    .Where(item =>
                        QueueReplanFilter.ReadAcceptedCandidateIndex(item) > initialIndex)
                    .ToArray();
                queueItems = queueItems.Concat(lockedSuffix).ToArray();
            }

            foreach (var item in queueItems)
            {
                var itemIndex = QueueReplanFilter.ReadAcceptedCandidateIndex(item);
                var selected = selectedQueueDecision.CandidateAt(itemIndex);
                QueueReplanFilter.StampSelectedQueueIdentity(
                    item,
                    selected.CandidateId,
                    selected.QueueIndex);
            }
        }

        var aggregateExecutionPath = Path.Combine(options.SnapshotDir, "execution-" + iteration.ToString("D4") + ".json");
        var aggregateAfterPath = Path.Combine(options.SnapshotDir, "after-snapshot-" + iteration.ToString("D4") + ".json");
        var stepResults = new JsonArray();
        var currentBeforeSnapshot = beforeSnapshot;
        var currentBeforeSnapshotPath = beforeSnapshotPath;
        var currentStateHash = stateHash;
        JsonObject? ownedSeedControllerStop = null;
        var originalPlannedItemCount = queueItems.Length;
        var finalAfterJson = beforeSnapshot.ToJsonString(JsonOptions);
        JsonObject? finalExecution = null;
        JsonObject finalAfterSnapshot = beforeSnapshot;
        var originalQueueId = queueId;
        var attemptedCount = 0;
        var deferredShopTransaction = false;
        var deferredBoardOffer = false;
        var dispatchGateReplanCount = 0;
        var attemptedSemanticKeys = new HashSet<string>(StringComparer.Ordinal);
        var lastCorrectedNpcIndex = -1;
        var failedSemanticKeys = new HashSet<string>(StringComparer.Ordinal);
        var activeObjectiveContinuation = objectiveContinuation is null
            ? null
            : JsonNode.Parse(objectiveContinuation.ToJsonString(JsonOptions))?.AsObject();
        var objectiveContinuationKind = ReadString(activeObjectiveContinuation, "kind");
        var objectiveContinuationCompleted = false;
        var completedObjectiveContinuations = new JsonArray();
        var effectiveDecisionArtifacts = new EffectiveDecisionArtifactTracker(
            decisionModelPlanPath,
            decisionRankingPath,
            decisionCompiledQueuePath,
            string.IsNullOrWhiteSpace(decisionSourceStateHash)
                ? stateHash
                : decisionSourceStateHash,
            string.IsNullOrWhiteSpace(decisionSnapshotPath)
                ? beforeSnapshotPath
                : decisionSnapshotPath);
        var selectedQueueGoalId = ReadString(queue, "goal_id");
        if (string.IsNullOrWhiteSpace(selectedQueueGoalId))
        {
            selectedQueueGoalId = options.Goal;
        }
        foreach (var initialItem in queueItems)
        {
            initialItem["runtime_queue_id"] = queueId;
            initialItem["mechanical_compiled_queue_path"] = initialMechanicalCompiledQueuePath;
            var initialIndex = QueueReplanFilter.ReadAcceptedCandidateIndex(initialItem);
            if (initialIndex >= 0 && !useDailyPlan)
            {
                QueueReplanFilter.StampSelectedQueueIndex(initialItem, initialIndex);
            }
        }
        var selectedQueueIndex = initialSelectedQueueIndex >= 0
            ? initialSelectedQueueIndex
            : QueueReplanFilter.ReadAcceptedCandidateIndex(queueItems[0]);
        var selectedCandidateId = selectedQueueDecision is null
            ? string.IsNullOrWhiteSpace(initialSelectedCandidateId)
                ? EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(queueItems[0])
                : initialSelectedCandidateId
            : selectedQueueDecision.CandidateAt(selectedQueueIndex).CandidateId;
        if (useDailyPlan &&
            (string.IsNullOrWhiteSpace(selectedCandidateId) || selectedQueueIndex < 0))
        {
            throw new InvalidOperationException(
                "daily plan queue item is missing selected candidate identity or order");
        }
        effectiveDecisionArtifacts.SelectCandidate(
            selectedCandidateId,
            selectedQueueIndex);

        var scheduledWalk = useDailyPlan && seedPrefix is null && activeObjectiveContinuation is null &&
            selectedQueueIndex == 0 && stateHash == decisionSourceStateHash &&
            string.Equals(Path.GetFullPath(decisionCompiledQueuePath), Path.GetFullPath(initialMechanicalCompiledQueuePath),
                StringComparison.OrdinalIgnoreCase)
            ? await ReviewDailyContactWalkAsync(http, options, iteration, beforeSnapshot, stateHash,
                decisionModelPlanPath, selectedQueueDecision!.CandidateAt(0), queueItems)
            : null;
        if (scheduledWalk is not null) queueItems = [scheduledWalk.Move];

        WaitIntroduction? introduction = null;
        for (var itemIndex = 0; itemIndex < queueItems.Length && attemptedCount < options.MaxQueueItemAttempts; itemIndex++)
        {
            var item = queueItems[itemIndex];
            var itemSelectedQueueIndex = QueueReplanFilter.ReadAcceptedCandidateIndex(item);
            if (useDailyPlan &&
                activeObjectiveContinuation is not null &&
                itemSelectedQueueIndex != (introduction?.Contact.QueueIndex ?? selectedQueueIndex))
            {
                finalExecution = SelectedQueueContinuationBoundaryRejectedExecution(
                    item,
                    ReadString(item, "runtime_queue_id"),
                    currentStateHash,
                    selectedCandidateId,
                    selectedQueueIndex,
                    itemSelectedQueueIndex);
                effectiveDecisionArtifacts.Stamp(finalExecution);
                stepResults.Add(JsonNode.Parse(finalExecution.ToJsonString(JsonOptions)));
                break;
            }
            if (useDailyPlan &&
                activeObjectiveContinuation is null &&
                itemSelectedQueueIndex != selectedQueueIndex)
            {
                var nextSelectedCandidate = selectedQueueDecision!.CandidateAt(
                    itemSelectedQueueIndex);
                var boundary = ValidateSelectedQueueBoundary(
                    options,
                    currentBeforeSnapshot,
                    queueItems.Skip(itemIndex).ToArray(),
                    selectedQueueIndex,
                    itemSelectedQueueIndex);
                if (!boundary.Allowed)
                {
                    effectiveDecisionArtifacts.SelectCandidate(
                        nextSelectedCandidate.CandidateId,
                        itemSelectedQueueIndex);
                    finalExecution = SelectedQueueBoundaryRejectedExecution(
                        item,
                        ReadString(item, "runtime_queue_id"),
                        currentStateHash,
                        boundary);
                    effectiveDecisionArtifacts.Stamp(finalExecution);
                    stepResults.Add(JsonNode.Parse(finalExecution.ToJsonString(JsonOptions)));
                    break;
                }

                var refresh = await BuildQueueFromSelectedCandidateAsync(
                    http,
                    options,
                    currentStateHash,
                    selectedQueueGoalId,
                    nextSelectedCandidate);
                var refreshSuffix = "-boundary-" +
                    nextSelectedCandidate.QueueIndex.ToString("D4") +
                    "-item-" + (attemptedCount + 1).ToString("D4");
                var refreshPlanPath = Path.Combine(
                    options.SnapshotDir,
                    "candidate-compiled-plan-" + iteration.ToString("D4") + refreshSuffix + ".json");
                var refreshResponsePath = Path.Combine(
                    options.SnapshotDir,
                    "candidate-compile-response-" + iteration.ToString("D4") + refreshSuffix + ".json");
                var refreshQueuePath = Path.Combine(
                    options.SnapshotDir,
                    "candidate-compiled-queue-" + iteration.ToString("D4") + refreshSuffix + ".json");
                var refreshEvidencePath = Path.Combine(
                    options.SnapshotDir,
                    "candidate-refresh-evidence-" + iteration.ToString("D4") + refreshSuffix + ".json");
                await File.WriteAllTextAsync(
                    refreshPlanPath,
                    refresh.Plan.ToJsonString(JsonOptions),
                    Encoding.UTF8);
                await File.WriteAllTextAsync(
                    refreshResponsePath,
                    refresh.Response.ToJsonString(JsonOptions),
                    Encoding.UTF8);
                await File.WriteAllTextAsync(
                    refreshQueuePath,
                    refresh.Queue.ToJsonString(JsonOptions),
                    Encoding.UTF8);
                await File.WriteAllTextAsync(
                    refreshEvidencePath,
                    refresh.Evidence.ToJsonString(JsonOptions),
                    Encoding.UTF8);

                var refreshQueueId = ReadString(refresh.Queue, "queue_id");
                var refreshedItems = ExecutableQueueItems(refresh.Queue);
                foreach (var refreshedItem in refreshedItems)
                {
                    refreshedItem["runtime_queue_id"] = refreshQueueId;
                    refreshedItem["mechanical_compiled_queue_path"] = refreshQueuePath;
                    QueueReplanFilter.StampSelectedQueueIdentity(
                        refreshedItem,
                        nextSelectedCandidate.CandidateId,
                        nextSelectedCandidate.QueueIndex);
                }

                if (refreshedItems.Length == 0)
                {
                    effectiveDecisionArtifacts.SelectCandidate(
                        nextSelectedCandidate.CandidateId,
                        nextSelectedCandidate.QueueIndex);
                    finalExecution = SelectedQueueCandidateUnavailableExecution(
                        item,
                        ReadString(item, "runtime_queue_id"),
                        currentStateHash,
                        nextSelectedCandidate,
                        refreshEvidencePath);
                    effectiveDecisionArtifacts.Stamp(finalExecution);
                    stepResults.Add(JsonNode.Parse(finalExecution.ToJsonString(JsonOptions)));
                    break;
                }

                var retainedSuffix = queueItems
                    .Skip(itemIndex)
                    .Where(candidateItem =>
                        QueueReplanFilter.ReadAcceptedCandidateIndex(candidateItem) !=
                        nextSelectedCandidate.QueueIndex)
                    .ToArray();
                queueItems = queueItems
                    .Take(itemIndex)
                    .Concat(refreshedItems)
                    .Concat(retainedSuffix)
                    .ToArray();
                item = queueItems[itemIndex];
                itemSelectedQueueIndex = nextSelectedCandidate.QueueIndex;
                var refreshedBoundary = ValidateSelectedQueueBoundary(
                    options,
                    currentBeforeSnapshot,
                    queueItems.Skip(itemIndex).ToArray(),
                    selectedQueueIndex,
                    itemSelectedQueueIndex);
                if (!refreshedBoundary.Allowed)
                {
                    effectiveDecisionArtifacts.SelectCandidate(
                        nextSelectedCandidate.CandidateId,
                        nextSelectedCandidate.QueueIndex);
                    finalExecution = SelectedQueueBoundaryRejectedExecution(
                        item,
                        refreshQueueId,
                        currentStateHash,
                        refreshedBoundary);
                    finalExecution["selected_queue_candidate_refresh_evidence_path"] =
                        refreshEvidencePath;
                    effectiveDecisionArtifacts.Stamp(finalExecution);
                    stepResults.Add(JsonNode.Parse(finalExecution.ToJsonString(JsonOptions)));
                    break;
                }
                queueId = refreshQueueId;
                selectedCandidateId = nextSelectedCandidate.CandidateId;
                selectedQueueIndex = itemSelectedQueueIndex;
                effectiveDecisionArtifacts.SelectCandidate(
                    selectedCandidateId,
                    selectedQueueIndex);
            }
            if (useDailyPlan && seedPrefix is null && introduction is null && activeObjectiveContinuation is not null &&
                ReadString(item, "option_id") == "executor.wait_ticks" &&
                selectedQueueDecision!.CandidateAt(selectedQueueIndex).OptionId == "social.talk_npc")
            {
                introduction = await ReviewSocialWaitAsync(http, options, item, activeObjectiveContinuation,
                    currentBeforeSnapshot, currentBeforeSnapshotPath, currentStateHash, suppressedObjectiveContinuations,
                    options.MaxQueueItemAttempts - attemptedCount, iteration);
                if (introduction is not null)
                {
                    // Keep the original lease for the next iteration. Never dispatch the
                    // displaced wait or its old suffix against the post-contact snapshot.
                    activeObjectiveContinuation["wait_introduction"] = new JsonObject
                    {
                        ["candidate_id"] = introduction.Contact.CandidateId, ["start"] = introduction.Start
                    };
                    queueItems = [.. queueItems.Take(itemIndex), .. introduction.Items];
                    item = queueItems[itemIndex];
                }
            }
            var itemQueueId = ReadString(item, "runtime_queue_id");
            if (string.IsNullOrWhiteSpace(itemQueueId))
            {
                itemQueueId = queueId;
            }
            // Resume before opening the board or paying at the counter. Neither a
            // pending click nor a receipt can be reconstructed by reopening the menu.
            var following = itemIndex + 1 < queueItems.Length ? queueItems[itemIndex + 1] : null;
            var remainingAttempts = options.MaxQueueItemAttempts - attemptedCount;
            var splitBoard = useDailyPlan && QueueReplanFilter.WouldSplitBoardAcceptance(item, following, remainingAttempts);
            if (splitBoard || useDailyPlan && QueueReplanFilter.WouldSplitShopTransaction(item, following, remainingAttempts))
            {
                if (attemptedCount > 0)
                {
                    deferredBoardOffer = splitBoard;
                    deferredShopTransaction = !splitBoard;
                }
                else
                {
                    finalExecution = DispatchRejectedExecution(
                        item, new JsonObject { ["ready"] = false }, itemQueueId, currentStateHash,
                        splitBoard ? "daily_board_acceptance_requires_two_attempts" :
                        QueueReplanFilter.IsFirstUseSupply(queueItems[itemIndex + 1])
                            ? "selected_shop_transaction_requires_three_attempts"
                            : "selected_shop_transaction_requires_two_attempts");
                    finalExecution[splitBoard ? "daily_board_budget_insufficient" :
                        "selected_shop_transaction_budget_insufficient"] = true;
                    effectiveDecisionArtifacts.Stamp(finalExecution);
                    stepResults.Add(finalExecution.DeepClone());
                }
                break;
            }
            JsonObject? dispatchReadiness = null;
            if (await ReadDispatchRecoveryOverrideAsync(http, options, queue, item,
                    executionSnapshotUrlOverride, executionSnapshotProfileOverride) is { } latest)
            {
                var recoverySuffix = "-dispatch-recovery-" +
                    (dispatchGateReplanCount + 1).ToString("D4");
                var recoverySnapshotPath = Path.Combine(
                    options.SnapshotDir,
                    "before-snapshot-" + iteration.ToString("D4") + recoverySuffix + ".json");
                await ContentAddressedJsonArtifactStore.WriteAsync(
                    recoverySnapshotPath,
                    latest.Json,
                    options.SnapshotArtifactMode);
                var ingest = await PostJsonStringAsync(http, SnapshotIngestUrl(options), latest.Json);
                currentBeforeSnapshot = latest.Snapshot;
                currentBeforeSnapshotPath = recoverySnapshotPath;
                currentStateHash = ReadString(ingest, "state_hash");
                dispatchReadiness = new JsonObject
                {
                    ["ready"] = false,
                    ["status"] = "blocked",
                    ["state_hash"] = currentStateHash,
                    ["current_time"] = ReadInGameTime(latest.Snapshot),
                    ["blocking_reasons"] = new JsonArray("dispatch_recovery_window_started"),
                    ["policy"] = "fresh_snapshot_before_dispatch;exclusive_recovery_replan"
                };
            }

            var compiledCommandStateHash = ReadString(
                item["normalized_command"] as JsonObject,
                "state_hash");
            var precompiledTransfer = options.UsePrecompiledQueue &&
                (ReadString(item, "option_id") is "executor.transfer_material" or "inventory.transfer_item");
            if (options.UseTeacherPreferenceQueue || precompiledTransfer)
            {
                item = TeacherPreferenceQueueLoader.RebindQueueItemToState(
                    item,
                    currentStateHash);
                queueItems[itemIndex] = item;
            }

            if (seedPrefix is not null || CropSeedPlantingBinding.IsPresent(
                    item.Deserialize<ActionQueueItem>(JsonOptions)?.NormalizedCommand.Parameters))
            {
                try
                {
                    if (seedPrefix is null) throw new InvalidDataException("Owned planting requires its verified runtime prefix owner.");
                    await seedPrefix.ValidateBeforeDispatchAsync(itemIndex, item, currentBeforeSnapshot, currentBeforeSnapshotPath);
                }
                catch (Exception error) when (error is InvalidDataException or IOException or JsonException or HttpRequestException)
                {
                    ownedSeedControllerStop = new JsonObject { ["index"] = itemIndex, ["reason"] = error.Message,
                        ["current_snapshot_path"] = currentBeforeSnapshotPath, ["native_request_performed"] = false };
                    if (seedPrefix is not null) await seedPrefix.RecordControllerStopAsync(itemIndex, currentBeforeSnapshotPath, error.Message);
                    break;
                }
            }
            else
            {
                // The owned prefix above checks the locked source ledger and the current
                // inventory offset. Later tiles no longer have the original snapshot hash.
                dispatchReadiness ??= await ReadDispatchReadinessAsync(
                    http,
                    options,
                    item,
                    currentStateHash,
                    itemQueueId);
            }
            if (dispatchReadiness is not null &&
                dispatchReadiness["ready"]?.GetValue<bool>() != true)
            {
                dispatchGateReplanCount++;
                var dispatchSuffix = "-dispatch-" + dispatchGateReplanCount.ToString("D4");
                var dispatchPath = Path.Combine(
                    options.SnapshotDir,
                    "dispatch-readiness-" + iteration.ToString("D4") +
                    dispatchSuffix + ".json");
                await File.WriteAllTextAsync(
                    dispatchPath,
                    dispatchReadiness.ToJsonString(JsonOptions),
                    Encoding.UTF8);
                finalExecution = DispatchRejectedExecution(
                    item,
                    dispatchReadiness,
                    itemQueueId,
                    currentStateHash,
                    "selected_queue_invalidated_at_dispatch_boundary");
                finalExecution["policy_model_invoked"] = false;
                finalExecution["selected_queue_redecision_required"] = true;
                (introduction?.Artifacts ?? effectiveDecisionArtifacts).Stamp(finalExecution);
                stepResults.Add(JsonNode.Parse(finalExecution.ToJsonString(JsonOptions)));
                break;
            }

            var itemSemanticKey = QueueReplanFilter.SemanticQueueItemKey(item);
            var effectiveStateHash = currentStateHash;
            var sourcePlanningOptionId = string.Equals(
                    ReadString(item, "runtime_priority_interrupt"),
                    "story_event",
                    StringComparison.Ordinal)
                ? "story.advance_event"
                : selectedQueueDecision is null
                    ? string.IsNullOrWhiteSpace(options.ExecutorOptionId)
                        ? ReadString(item, "option_id")
                        : options.ExecutorOptionId
                    : selectedQueueDecision.CandidateAt(selectedQueueIndex).OptionId;
            var executionRequest = BuildExecutionRequest(
                options,
                item,
                currentStateHash,
                itemQueueId,
                sourcePlanningOptionId);
            if (executionRequest.OptionId == "executor.transfer_material" && seedPrefix is null &&
                (!options.UseDailyPlan || useDailyPlan) && string.IsNullOrWhiteSpace(options.ExecutorOptionId) &&
                !options.UseTeacherPreferenceQueue && !options.UseOwnedSupportingQueueBoundary &&
                activeObjectiveContinuation is null && compiledCommandStateHash == currentStateHash)
                await TryBatchMaterialTransfersAsync(http, options, queueItems, itemIndex, attemptedCount,
                    executionRequest, dispatchReadiness, selectedQueueDecision, selectedQueueIndex,
                    currentBeforeSnapshot, selectedQueueGoalId);
            var (execution, _) = await PostJournaledExecutionRequestAsync(
                executorHttp, options, iteration, attemptedCount + 1, executionRequest, currentBeforeSnapshotPath);
            attemptedCount++;

            var afterSnapshot = executionRequest.ActionOriginSnapshotAnchor
                ? await ReadAfterExecutionSnapshotCoreAsync(http, options, currentBeforeSnapshot, execution,
                    executionRequest.ActionOriginSnapshotAnchor, executionSnapshotUrlOverride, executionSnapshotProfileOverride)
                : await ReadAfterExecutionSnapshotAsync(http, options, currentBeforeSnapshot, execution,
                    executionSnapshotUrlOverride, executionSnapshotProfileOverride);
            finalAfterJson = afterSnapshot.Json;
            finalAfterSnapshot = afterSnapshot.Snapshot;
            var itemSuffix = "-item-" + attemptedCount.ToString("D4");
            var executionPath = Path.Combine(options.SnapshotDir, "execution-" + iteration.ToString("D4") + itemSuffix + ".json");
            var afterPath = Path.Combine(options.SnapshotDir, "after-snapshot-" + iteration.ToString("D4") + itemSuffix + ".json");
            await ContentAddressedJsonArtifactStore.WriteAsync(
                afterPath,
                finalAfterJson,
                options.SnapshotArtifactMode);
            await PostJsonStringAsync(
                http,
                SnapshotIngestUrl(
                    options,
                    executionSnapshotProfileOverride),
                finalAfterJson);

            execution["queue_execution_mode"] = "sequential_queue_items";
            execution["queue_item_index"] = itemIndex;
            execution["queue_item_count"] = queueItems.Length;
            execution["queue_original_planned_item_count"] = originalPlannedItemCount;
            execution["queue_item_semantic_key"] = itemSemanticKey;
            execution["effective_queue_id"] = executionRequest.QueueId;
            execution["effective_queue_item"] = JsonNode.Parse(item.ToJsonString(JsonOptions));
            execution["effective_before_state_hash"] = effectiveStateHash;
            execution["compiled_command_state_hash"] = compiledCommandStateHash;
            execution["teacher_preference_state_rebound"] =
                options.UseTeacherPreferenceQueue;
            if (precompiledTransfer) execution["precompiled_transfer_state_rebound"] = true;
            execution["effective_before_snapshot_path"] = currentBeforeSnapshotPath;
            (introduction?.Artifacts ?? effectiveDecisionArtifacts).Stamp(execution);
            execution["mechanical_compiled_queue_path"] = ReadString(
                item,
                "mechanical_compiled_queue_path");
            execution["policy_model_invoked_for_step"] = false;
            execution["queue_continue_after_blocked"] = options.ContinueAfterBlockedQueueItems;
            execution["execution_snapshot_profile"] =
                executionSnapshotProfileOverride ?? options.ExecutionSnapshotProfile;
            execution["after_snapshot_path"] = afterPath;
            execution["execution_path"] = executionPath;
            execution["after_state_hash"] = ReadString(afterSnapshot.Snapshot, "state_hash");
            execution["before_game_tick"] = ReadLong(currentBeforeSnapshot, "game_tick");
            execution["after_game_tick"] = ReadLong(afterSnapshot.Snapshot, "game_tick");
            execution["state_hash_changed"] = !string.Equals(currentStateHash, ReadString(afterSnapshot.Snapshot, "state_hash"), StringComparison.Ordinal);
            execution["after_snapshot_fresh"] = afterSnapshot.Fresh;
            execution["after_snapshot_note"] = afterSnapshot.Note;
            if (string.Equals(ReadString(execution, "status"), "applied", StringComparison.Ordinal) && !afterSnapshot.Fresh)
            {
                execution["primitive_verification_status"] = "stale_after_snapshot";
                execution["primitive_verification_reasons"] = new JsonArray("after_snapshot_not_fresh");
            }
            if (executionRequest.MaterialTransferBatch is { } batch)
            {
                var group = queueItems[itemIndex..(itemIndex + batch.Following.Length + 1)];
                attemptedCount += RecordMaterialBatch(execution, executionRequest, group, afterSnapshot.Fresh) - 1;
                var complete = execution["selected_queue_candidate_completed"]!.GetValue<bool>();
                if (complete)
                {
                    itemIndex += batch.Following.Length;
                    currentBeforeSnapshot = afterSnapshot.Snapshot;
                    currentBeforeSnapshotPath = afterPath;
                    currentStateHash = ReadString(currentBeforeSnapshot, "state_hash");
                    if (selectedQueueDecision is not null)
                    {
                        selectedQueueIndex = QueueReplanFilter.ReadAcceptedCandidateIndex(group[^1]);
                        selectedCandidateId = selectedQueueDecision.CandidateAt(selectedQueueIndex).CandidateId;
                        effectiveDecisionArtifacts.SelectCandidate(selectedCandidateId, selectedQueueIndex);
                        effectiveDecisionArtifacts.Stamp(execution);
                    }
                    else if (itemIndex + 1 < queueItems.Length)
                        execution["selected_queue_candidate_completed"] = false;
                }
                execution["source"] = options.ExecutorFeedbackSource;
                await File.WriteAllTextAsync(executionPath, execution.ToJsonString(JsonOptions), Encoding.UTF8);
                stepResults.Add(execution.DeepClone());
                finalExecution = execution;
                if (!complete || useDailyPlan) break;
                continue;
            }
            await SettleMuseumOutputCustodyAsync(http, options, item, execution, currentBeforeSnapshot, afterSnapshot.Snapshot);
            await SettleRainTotemMaterialReservationsAsync(
                http,
                options,
                item,
                execution,
                afterSnapshot.Snapshot);
            execution["source"] = options.ExecutorFeedbackSource;
            var beforeStepSnapshot = currentBeforeSnapshot;
            currentBeforeSnapshot = afterSnapshot.Snapshot;
            currentBeforeSnapshotPath = afterPath;
            currentStateHash = ReadString(afterSnapshot.Snapshot, "state_hash");
            attemptedSemanticKeys.Add(itemSemanticKey);
            if (!QueueReplanFilter.IsTrainingVerifiedExecution(execution))
                failedSemanticKeys.Add(itemSemanticKey);

            var executionStatus = ReadString(execution, "status");
            if (executionStatus == "blocked" && executionRequest.OptionId == "executor.harvest_crop" &&
                selectedQueueDecision is not null && activeObjectiveContinuation is null &&
                QueueReplanFilter.IsGlobalBaselineTeacher(options) && !options.UseOwnedSupportingQueueBoundary &&
                !options.UseTeacherPreferenceQueue && !options.UsePrecompiledQueue &&
                string.IsNullOrWhiteSpace(options.ExecutorOptionId) &&
                QueueReplanFilter.DeferRejectedGrab(suppressedObjectiveContinuations,
                    selectedQueueDecision.CandidateAt(selectedQueueIndex), executionRequest, execution,
                    beforeStepSnapshot, currentBeforeSnapshot))
                execution["selected_queue_redecision_required"] = true;
            if (scheduledWalk is not null)
            {
                // The quoted contact and suffix still describe the old stand.
                // Reconsider everyone from the arrival frame. Never count the walk as a talk.
                execution["scheduled_contact_leg"] = scheduledWalk.Leg;
                execution["selected_queue_candidate_completed"] = false;
                execution["selected_queue_redecision_required"] = true;
                execution["queue_replan_stop_reason"] = "review_contacts_after_scheduled_walk";
                await File.WriteAllTextAsync(executionPath, execution.ToJsonString(JsonOptions), Encoding.UTF8);
                stepResults.Add(execution.DeepClone());
                finalExecution = execution;
                break;
            }
            if (introduction is not null)
            {
                execution["wait_introduction_for_candidate_id"] = selectedCandidateId;
                execution["selected_queue_lock_preserved"] = true;
                execution["selected_queue_candidate_completed"] = false;
                var verified = afterSnapshot.Fresh && QueueReplanFilter.IsTrainingVerifiedExecution(execution);
                var arrived = verified && executionRequest.OptionId == "executor.move_to_tile"
                    ? await ConfirmWaitIntroductionAsync(http, options, introduction, activeObjectiveContinuation!,
                        beforeStepSnapshot, currentBeforeSnapshot, currentStateHash, suppressedObjectiveContinuations, iteration)
                    : null;
                execution["wait_introduction_contact_verified"] = verified && executionRequest.OptionId == "executor.social_interact";
                await File.WriteAllTextAsync(executionPath, execution.ToJsonString(JsonOptions), Encoding.UTF8);
                stepResults.Add(execution.DeepClone());
                finalExecution = execution;
                if (arrived is null)
                {
                    queueItems = queueItems.Take(itemIndex + 1).ToArray();
                    break;
                }
                queueItems[itemIndex + 1] = arrived;
                continue;
            }
            if (seedPrefix is not null)
            {
                execution["selected_queue_candidate_completed"] = executionStatus == "applied" &&
                    itemIndex == originalPlannedItemCount - 1 && attemptedCount == originalPlannedItemCount;
                try { await seedPrefix.ObserveNativeStepAsync(execution, afterPath); execution["owned_seed_prefix_verified"] = true; }
                catch (Exception error) when (error is InvalidDataException or IOException or JsonException)
                {
                    execution["owned_seed_native_verification_status"] = execution["primitive_verification_status"]?.DeepClone();
                    execution["primitive_verification_status"] = "owned_seed_prefix_unverified";
                    execution["owned_seed_prefix_error"] = error.Message;
                    execution["owned_seed_prefix_verified"] = false;
                    execution["selected_queue_candidate_completed"] = false;
                    execution["selected_queue_redecision_required"] = true;
                    await File.WriteAllTextAsync(executionPath, execution.ToJsonString(JsonOptions), Encoding.UTF8);
                    stepResults.Add(JsonNode.Parse(execution.ToJsonString(JsonOptions)));
                    finalExecution = execution;
                    break;
                }
            }
            if (useDailyPlan && executionStatus == "applied" &&
                QueueReplanFilter.MoviePurchaseNeedsReconciliation(item, execution, currentBeforeSnapshot, afterSnapshot.Fresh))
            {
                execution["selected_queue_candidate_completed"] = false;
                execution["selected_queue_redecision_required"] = true;
                execution["queue_replan_stop_reason"] = "movie_ticket_receipt_not_reconciled";
                await File.WriteAllTextAsync(executionPath, execution.ToJsonString(JsonOptions), Encoding.UTF8);
                stepResults.Add(execution.DeepClone());
                finalExecution = execution;
                break;
            }
            var completedContinuationThisStep = false;
            var continuationForCompletion = activeObjectiveContinuation;
            if (continuationForCompletion is null &&
                string.Equals(executionStatus, "applied", StringComparison.Ordinal))
            {
                continuationForCompletion =
                    QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(item);
                if (continuationForCompletion is null && useDailyPlan && seedPrefix is null &&
                    !options.UseTeacherPreferenceQueue && !options.UsePrecompiledQueue && !options.UseOwnedSupportingQueueBoundary &&
                    string.IsNullOrWhiteSpace(options.ExecutorOptionId) && QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
                    afterSnapshot.Fresh && QueueReplanFilter.IsTrainingVerifiedExecution(execution) &&
                    item["runtime_priority_interrupt"] is null && !HasPriorityStoryEventInterrupt(currentBeforeSnapshot))
                    continuationForCompletion = QueueReplanFilter.DailyBoardTrip(item, currentBeforeSnapshot);
            }

            if (QueueReplanFilter.CompletesObjectiveContinuation(
                    item,
                    continuationForCompletion,
                    executionStatus,
                    afterSnapshot.Snapshot,
                    afterSnapshot.Fresh))
            {
                if (string.IsNullOrWhiteSpace(objectiveContinuationKind) &&
                    string.Equals(ReadString(item, "option_id"), "executor.social_interact", StringComparison.Ordinal))
                {
                    objectiveContinuationKind = "social";
                }
                else if (string.IsNullOrWhiteSpace(objectiveContinuationKind))
                {
                    objectiveContinuationKind = ReadString(
                        continuationForCompletion,
                        "kind");
                }
                objectiveContinuationCompleted = true;
                completedContinuationThisStep = true;
                if (continuationForCompletion is not null)
                {
                    var completedContinuation = JsonNode.Parse(
                        continuationForCompletion.ToJsonString(JsonOptions))!.AsObject();
                    completedObjectiveContinuations.Add(
                        JsonNode.Parse(completedContinuation.ToJsonString(JsonOptions)));
                    if (QueueReplanFilter.IsGlobalBaselineTeacher(options))
                        QueueReplanFilter.RecordVerifiedPurchase(completedContinuation, execution);
                    QueueReplanFilter.AddSuppressedContinuation(
                        suppressedObjectiveContinuations,
                        completedContinuation);
                }
                activeObjectiveContinuation = null;
            }
            else if (continuationForCompletion is not null &&
                string.Equals(executionStatus, "applied", StringComparison.Ordinal))
            {
                activeObjectiveContinuation =
                    QueueReplanFilter.RefreshAppliedObjectiveContinuation(
                        item,
                        continuationForCompletion);
                objectiveContinuationKind = ReadString(
                    activeObjectiveContinuation,
                    "kind");
            }

            if (itemIndex + 1 < queueItems.Length && QueueReplanFilter.IsFirstUseSupply(queueItems[itemIndex + 1]) &&
                (!afterSnapshot.Fresh || !completedContinuationThisStep ||
                 !QueueReplanFilter.CanContinueFirstUse(item, queueItems[itemIndex + 1], execution, currentBeforeSnapshot)))
            {
                // Only drop the dependent line. Keep the native close and any
                // subsequent candidate boundaries; never retry an already paid order.
                execution["shop_visit_supply_skipped"] = "first_use_not_confirmed_after_purchase";
                queueItems = queueItems.Where((_, index) => index != itemIndex + 1).ToArray();
            }
            else if (useDailyPlan && completedContinuationThisStep && afterSnapshot.Fresh &&
                seedPrefix is null && !options.UseTeacherPreferenceQueue && !options.UsePrecompiledQueue &&
                !options.UseOwnedSupportingQueueBoundary && options.MaxQueueItemAttempts - attemptedCount >= 2 &&
                itemIndex + 3 < queueItems.Length && QueueReplanFilter.CanShareCounter(
                    item, queueItems[itemIndex + 1], queueItems[itemIndex + 2], queueItems[itemIndex + 3],
                    execution, currentBeforeSnapshot))
            {
                execution["shop_visit_retained_for_next_order"] = true;
                queueItems = queueItems.Where((_, index) => index != itemIndex + 1).ToArray();
            }

            var contactReview = useDailyPlan && options.ContinueGlobalDailyPlanAfterCropTeacherRun &&
                seedPrefix is null && string.IsNullOrWhiteSpace(options.ExecutorOptionId) &&
                afterSnapshot.Fresh && QueueReplanFilter.IsTrainingVerifiedExecution(execution) &&
                itemIndex + 1 < queueItems.Length && ReadString(item, "option_id") == "executor.move_to_tile"
                ? QueueReplanFilter.ReviewNpcApproach(item, queueItems[itemIndex + 1], beforeStepSnapshot,
                    currentBeforeSnapshot, activeObjectiveContinuation ?? selectedQueueDecision!.CandidateAt(selectedQueueIndex).ObjectiveContinuation,
                    lastCorrectedNpcIndex == selectedQueueIndex, options.DailyPlanExplicitConfirmationGranted)
                : default;
            var refreshContact = contactReview.Reason is not null;
            if (refreshContact)
                execution["social_approach_rebind_reason"] = contactReview.Reason;

            var arrivalOption = useDailyPlan && seedPrefix is null && activeObjectiveContinuation is null &&
                !options.UseTeacherPreferenceQueue && !options.UsePrecompiledQueue && !options.UseOwnedSupportingQueueBoundary &&
                string.IsNullOrWhiteSpace(options.ExecutorOptionId) && item["runtime_priority_interrupt"] is null &&
                executionStatus == "applied" && afterSnapshot.Fresh && QueueReplanFilter.IsTrainingVerifiedExecution(execution) &&
                itemIndex + 1 < queueItems.Length && ReadString(item, "option_id") == "executor.move_to_tile"
                ? selectedQueueDecision!.CandidateAt(selectedQueueIndex).OptionId : null;
            var refreshBound = arrivalOption is "inventory.transfer_item" or "fishing.catch_fish" &&
                QueueReplanFilter.IsBoundApproach(item, queueItems[itemIndex + 1], selectedCandidateId, arrivalOption);
            var refreshApproach = refreshContact || refreshBound;
            var hasVerifiedMenuStep = useDailyPlan && afterSnapshot.Fresh &&
                attemptedCount < options.MaxQueueItemAttempts &&
                QueueReplanFilter.IsTrainingVerifiedExecution(execution) &&
                activeObjectiveContinuation is not null && itemIndex + 1 < queueItems.Length;
            var continueShopResponse = hasVerifiedMenuStep &&
                QueueReplanFilter.CanContinuePlannedShopResponse(item, queueItems[itemIndex + 1], currentBeforeSnapshot);
            var continueOffer = hasVerifiedMenuStep && !HasPriorityStoryEventInterrupt(currentBeforeSnapshot) &&
                QueueReplanFilter.CanContinueBoardAcceptance(activeObjectiveContinuation, item,
                    queueItems[itemIndex + 1], currentBeforeSnapshot);

            // An additional sale is optional. Keep the original close until
            // the same counter can produce an exact, executable replacement.
            var counterSale = useDailyPlan && completedContinuationThisStep && afterSnapshot.Fresh &&
                seedPrefix is null && !options.UseTeacherPreferenceQueue && !options.UsePrecompiledQueue &&
                !options.UseOwnedSupportingQueueBoundary && QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
                options.MaxQueueItemAttempts - attemptedCount >= 2 && itemIndex + 2 == queueItems.Length &&
                selectedQueueDecision!.CounterSales.Count > 1 && !HasPriorityStoryEventInterrupt(currentBeforeSnapshot)
                ? QueueReplanFilter.NextCounterSale(selectedQueueDecision.CounterSales, item, queueItems[itemIndex + 1],
                    execution, currentBeforeSnapshot, ReadInGameTime(currentBeforeSnapshot))
                : null;
            var replanDecision = QueueReplanFilter.DecideAfterExecution(
                executionStatus,
                options.ContinueAfterBlockedQueueItems,
                useDailyPlan,
                !string.IsNullOrWhiteSpace(options.ExecutorOptionId),
                afterSnapshot.Fresh,
                attemptedCount < options.MaxQueueItemAttempts,
                !continueShopResponse && !continueOffer && (refreshApproach || activeObjectiveContinuation is not null ||
                    QueueReplanFilter.RequiresFreshSnapshotReplan(item)),
                objectiveContinuationCompleted: completedContinuationThisStep,
                hasPendingCounterSale: counterSale is not null);

            var wholeQueueBoundary = options.UseTeacherPreferenceQueue || options.UsePrecompiledQueue ||
                options.UseOwnedSupportingQueueBoundary;
            bool CompletesDailyCandidate() =>
                !refreshApproach && QueueReplanFilter.CompletesSelectedQueueCandidate(
                    executionStatus,
                    activeObjectiveContinuation,
                    selectedCandidateId,
                    EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(
                        itemIndex + 1 < queueItems.Length ? queueItems[itemIndex + 1] : null));

            // A single refresh can traverse the entire farm between two outer-loop
            // maintenance checks. Keep the objective, but release its walking queue
            // so the next fresh frame gets the same maintenance pass as a normal turn.
            var dueOnArrival = useDailyPlan && seedPrefix is null && !wholeQueueBoundary &&
                executionRequest.OptionId == "executor.traverse_connector" && activeObjectiveContinuation is not null &&
                string.IsNullOrWhiteSpace(options.ExecutorOptionId) && QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
                afterSnapshot.Fresh && executionStatus == "applied" && QueueReplanFilter.IsTrainingVerifiedExecution(execution) &&
                execution["product_replan_required"]?.GetValue<bool>() != true && !IsRecoveryItem(item) &&
                item["runtime_priority_interrupt"] is null && !HasPriorityStoryEventInterrupt(currentBeforeSnapshot) &&
                StageOneDailyMaintenancePreemptionPolicy.Evaluate(currentBeforeSnapshot).ShouldPreempt;
            if (replanDecision.ShouldStop || dueOnArrival)
            {
                if (contactReview.Stop || dueOnArrival) execution["selected_queue_redecision_required"] = true;
                if (dueOnArrival) execution["selected_queue_candidate_completed"] = false;
                // The attempt limit prevents another dispatch, not settlement of the
                // verified terminal step. Interrupts and owned queues settle separately.
                if (!dueOnArrival && useDailyPlan && seedPrefix is null && !wholeQueueBoundary &&
                    attemptedCount == options.MaxQueueItemAttempts && afterSnapshot.Fresh &&
                    QueueReplanFilter.IsTrainingVerifiedExecution(execution) &&
                    execution["product_replan_required"]?.GetValue<bool>() != true &&
                    item["runtime_priority_interrupt"] is null && !HasPriorityStoryEventInterrupt(currentBeforeSnapshot) &&
                    CompletesDailyCandidate())
                    execution["selected_queue_candidate_completed"] = true;
                execution["queue_replan_applied"] = false;
                execution["queue_replan_stop_reason"] = dueOnArrival
                    ? StageOneDailyMaintenancePreemptionPolicy.PreemptionReason : replanDecision.Reason;
                await File.WriteAllTextAsync(executionPath, execution.ToJsonString(JsonOptions), Encoding.UTF8);
                stepResults.Add(JsonNode.Parse(execution.ToJsonString(JsonOptions)));
                finalExecution = execution;
                break;
            }

            if (replanDecision.ShouldReplan)
            {
                if (HasPriorityStoryEventInterrupt(currentBeforeSnapshot))
                {
                    var interruptedBaseAction =
                        !string.Equals(
                            ReadString(item, "runtime_priority_interrupt"),
                            "story_event",
                            StringComparison.Ordinal) &&
                        ReadArrayStrings(execution, "block_reasons").Any(reason =>
                            reason.StartsWith(
                                "movement_interrupted_by_story_event:",
                                StringComparison.Ordinal));
                    if (interruptedBaseAction)
                    {
                        // The story event, not the action semantics, blocked this
                        // attempt. Allow the selected objective to compile the same
                        // native action again after the interrupt completes.
                        attemptedSemanticKeys.Remove(itemSemanticKey);
                        failedSemanticKeys.Remove(itemSemanticKey);
                        execution[
                            "priority_interrupt_released_interrupted_semantic_key"] =
                            true;
                    }
                    var interrupt = await BuildPriorityStoryEventQueueAsync(
                        http,
                        options,
                        currentStateHash);
                    var interruptSuffix = "-item-" +
                        (attemptedCount + 1).ToString("D4");
                    var interruptPlanPath = Path.Combine(
                        options.SnapshotDir,
                        "interrupt-compiled-plan-" + iteration.ToString("D4") +
                        interruptSuffix + ".json");
                    var interruptResponsePath = Path.Combine(
                        options.SnapshotDir,
                        "interrupt-compile-response-" + iteration.ToString("D4") +
                        interruptSuffix + ".json");
                    var interruptQueuePath = Path.Combine(
                        options.SnapshotDir,
                        "interrupt-compiled-queue-" + iteration.ToString("D4") +
                        interruptSuffix + ".json");
                    var interruptRankingPath = Path.Combine(
                        options.SnapshotDir,
                        "interrupt-ranking-" + iteration.ToString("D4") +
                        interruptSuffix + ".json");
                    await File.WriteAllTextAsync(
                        interruptPlanPath,
                        interrupt.Plan.ToJsonString(JsonOptions),
                        Encoding.UTF8);
                    await File.WriteAllTextAsync(
                        interruptResponsePath,
                        interrupt.Response.ToJsonString(JsonOptions),
                        Encoding.UTF8);
                    await File.WriteAllTextAsync(
                        interruptQueuePath,
                        interrupt.Queue.ToJsonString(JsonOptions),
                        Encoding.UTF8);
                    await File.WriteAllTextAsync(
                        interruptRankingPath,
                        interrupt.Ranking.ToJsonString(JsonOptions),
                        Encoding.UTF8);

                    var interruptQueueId = ReadString(
                        interrupt.Queue,
                        "queue_id");
                    var interruptItems = QueueReplanFilter.FilterUnattempted(
                        ExecutableQueueItems(interrupt.Queue),
                        attemptedSemanticKeys);
                    foreach (var interruptItem in interruptItems)
                    {
                        interruptItem["runtime_queue_id"] = interruptQueueId;
                        interruptItem["mechanical_compiled_queue_path"] =
                            interruptQueuePath;
                        interruptItem["runtime_priority_interrupt"] =
                            "story_event";
                        interruptItem[
                            "runtime_priority_interrupt_source_state_hash"] =
                            currentStateHash;
                        QueueReplanFilter.StampSelectedQueueIdentity(
                            interruptItem,
                            selectedCandidateId,
                            selectedQueueIndex);
                    }

                    var retainedSuffix = queueItems.Skip(itemIndex + 1);
                    queueItems = queueItems
                        .Take(itemIndex + 1)
                        .Concat(interruptItems)
                        .Concat(retainedSuffix)
                        .ToArray();
                    queueId = interruptQueueId;
                    execution["queue_replan_applied"] =
                        interruptItems.Length > 0;
                    execution["queue_replan_kind"] =
                        "priority_story_event_interrupt";
                    execution["selected_queue_lock_preserved"] = true;
                    execution["queue_replan_trigger_status"] = executionStatus;
                    execution["queue_replan_trigger_reason"] =
                        replanDecision.Reason;
                    execution["queue_replan_source_state_hash"] =
                        currentStateHash;
                    execution["queue_replan_previous_queue_id"] =
                        executionRequest.QueueId;
                    execution["queue_replan_queue_id"] = interruptQueueId;
                    execution["queue_replan_trigger_queue_item_id"] =
                        executionRequest.QueueItemId;
                    execution["queue_replan_trigger_semantic_key"] =
                        itemSemanticKey;
                    execution["queue_replan_remaining_after_filter"] =
                        interruptItems.Length;
                    execution["queue_replan_attempted_semantic_key_count"] =
                        attemptedSemanticKeys.Count;
                    execution["queue_replan_item_count"] =
                        queueItems.Length - itemIndex - 1;
                    execution["queue_replan_plan_path"] = interruptPlanPath;
                    execution["queue_replan_response_path"] =
                        interruptResponsePath;
                    execution["queue_replan_queue_path"] = interruptQueuePath;
                    execution["queue_replan_ranking_path"] =
                        interruptRankingPath;
                    execution["priority_interrupt_selection_policy"] =
                        "active_native_story_event_preempts_mechanical_continuation;" +
                        "preserve_selected_queue_lock;resume_after_event";
                    if (interruptItems.Length == 0)
                    {
                        queueItems = queueItems.Take(itemIndex + 1).ToArray();
                        execution["selected_queue_redecision_required"] = true;
                        execution["queue_replan_stop_reason"] =
                            "priority_story_event_interrupt_unavailable";
                    }
                }
                else if (contactReview.Stop)
                {
                    execution["queue_replan_applied"] = false;
                    execution["selected_queue_redecision_required"] = true;
                    execution["queue_replan_stop_reason"] = contactReview.Reason;
                }
                else if (activeObjectiveContinuation is null && !refreshApproach && counterSale is null)
                {
                    execution["queue_replan_applied"] = false;
                    if (!QueueReplanFilter.IsContinuableExecutionStatus(
                            executionStatus))
                    {
                        execution["selected_queue_redecision_required"] = true;
                        execution["queue_replan_stop_reason"] =
                            "selected_queue_candidate_blocked_without_continuation";
                    }
                    else
                    {
                        execution["queue_replan_skip_reason"] =
                            "selected_candidate_has_no_active_mechanical_continuation";
                    }
                }
                else
                {
                    var selectedCandidate = selectedQueueDecision!.CandidateAt(
                        selectedQueueIndex);
                    var refresh = await BuildQueueFromSelectedCandidateAsync(
                        http,
                        options,
                        currentStateHash,
                        selectedQueueGoalId,
                        selectedCandidate,
                        counterSale?["objective"]?.AsObject() ?? activeObjectiveContinuation);
                    if (counterSale is not null)
                        refresh.Evidence["counter_sale_candidate_id"] = ReadString(counterSale, "id");
                    var refreshSuffix = "-item-" + (attemptedCount + 1).ToString("D4");
                    var refreshPlanPath = Path.Combine(options.SnapshotDir, "continuation-compiled-plan-" + iteration.ToString("D4") + refreshSuffix + ".json");
                    var refreshResponsePath = Path.Combine(options.SnapshotDir, "continuation-compile-response-" + iteration.ToString("D4") + refreshSuffix + ".json");
                    var refreshQueuePath = Path.Combine(options.SnapshotDir, "continuation-compiled-queue-" + iteration.ToString("D4") + refreshSuffix + ".json");
                    var refreshEvidencePath = Path.Combine(options.SnapshotDir, "continuation-refresh-evidence-" + iteration.ToString("D4") + refreshSuffix + ".json");
                    await File.WriteAllTextAsync(refreshPlanPath, refresh.Plan.ToJsonString(JsonOptions), Encoding.UTF8);
                    await File.WriteAllTextAsync(refreshResponsePath, refresh.Response.ToJsonString(JsonOptions), Encoding.UTF8);
                    await File.WriteAllTextAsync(refreshQueuePath, refresh.Queue.ToJsonString(JsonOptions), Encoding.UTF8);
                    await File.WriteAllTextAsync(refreshEvidencePath, refresh.Evidence.ToJsonString(JsonOptions), Encoding.UTF8);

                    var refreshQueueId = ReadString(refresh.Queue, "queue_id");
                    var compiledItems = ExecutableQueueItems(refresh.Queue);
                    var refreshedItems = QueueReplanFilter.FilterContinuation(compiledItems, attemptedSemanticKeys, failedSemanticKeys);
                    if (refreshBound && (ReadString(refresh.Queue, "status") != "pending" ||
                        refreshedItems.Length != compiledItems.Length ||
                        !QueueReplanFilter.MatchesBoundArrival(queueItems[itemIndex + 1], compiledItems,
                            selectedCandidateId, currentStateHash, arrivalOption!)))
                        refreshedItems = [];
                    if (refreshContact)
                    {
                        if (contactReview.AllowCorrection)
                            lastCorrectedNpcIndex = selectedQueueIndex;
                        // Never drop a repeated approach and execute its dependent interaction alone.
                        var existingRecovery = activeObjectiveContinuation is not null && refreshedItems is [var only] &&
                            ReadString(only, "option_id") is "executor.wait_ticks" or "executor.close_menu";
                        if (ReadString(refresh.Queue, "status") != "pending" || refreshedItems.Length != compiledItems.Length ||
                            !existingRecovery && !QueueReplanFilter.MatchesApproachedContact(
                                queueItems[itemIndex + 1], refreshedItems, currentBeforeSnapshot, contactReview.AllowCorrection))
                            refreshedItems = [];
                    }
                    if (counterSale is not null)
                    {
                        var useCounter = ReadString(refresh.Queue, "status") == "pending" &&
                            QueueReplanFilter.IsExactCounterSale(refreshedItems, counterSale);
                        execution["counter_sale_candidate_id"] = ReadString(counterSale, "id");
                        execution["shop_visit_retained_for_next_order"] = useCounter;
                        if (!useCounter) refreshedItems = [];
                    }
                    foreach (var refreshedItem in refreshedItems)
                    {
                        refreshedItem["runtime_queue_id"] = refreshQueueId;
                        refreshedItem["mechanical_compiled_queue_path"] = refreshQueuePath;
                        QueueReplanFilter.StampSelectedQueueIdentity(
                            refreshedItem,
                            selectedCandidateId,
                            selectedQueueIndex);
                    }

                    var keepCleanup = counterSale is not null && refreshedItems.Length == 0;
                    var retainedSuffix = queueItems
                        .Skip(itemIndex + 1)
                        .Where(candidateItem =>
                            keepCleanup || QueueReplanFilter.ReadAcceptedCandidateIndex(candidateItem) !=
                            selectedQueueIndex)
                        .ToArray();
                    queueItems = queueItems
                        .Take(itemIndex + 1)
                        .Concat(refreshedItems)
                        .Concat(retainedSuffix)
                        .ToArray();
                    if (!keepCleanup) queueId = refreshQueueId;
                    execution["queue_replan_applied"] = refreshedItems.Length > 0;
                    execution["queue_replan_kind"] = "selected_queue_mechanical_continuation";
                    execution["policy_model_invoked"] = false;
                    execution["selected_queue_lock_preserved"] = true;
                    execution["queue_replan_trigger_status"] = executionStatus;
                    execution["queue_replan_trigger_reason"] = replanDecision.Reason;
                    execution["queue_replan_source_state_hash"] = currentStateHash;
                    execution["queue_replan_previous_queue_id"] = executionRequest.QueueId;
                    execution["queue_replan_queue_id"] = refreshQueueId;
                    execution["queue_replan_trigger_queue_item_id"] = executionRequest.QueueItemId;
                    execution["queue_replan_trigger_semantic_key"] = itemSemanticKey;
                    execution["queue_replan_remaining_after_filter"] = refreshedItems.Length;
                    execution["queue_replan_attempted_semantic_key_count"] = attemptedSemanticKeys.Count;
                    execution["queue_replan_item_count"] = queueItems.Length - itemIndex - 1;
                    execution["queue_replan_plan_path"] = refreshPlanPath;
                    execution["queue_replan_response_path"] = refreshResponsePath;
                    execution["queue_replan_queue_path"] = refreshQueuePath;
                    execution["queue_replan_evidence_path"] = refreshEvidencePath;
                    if (refreshBound && refreshedItems.Length == 0)
                    {
                        execution["selected_queue_redecision_required"] = true;
                        execution["queue_replan_stop_reason"] = arrivalOption == "fishing.catch_fish"
                            ? "selected_cast_could_not_rebind" : "selected_transfer_could_not_rebind";
                    }
                    else if (refreshContact && refreshedItems.Length == 0 &&
                        (activeObjectiveContinuation is null || compiledItems.Length > 0))
                    {
                        execution["selected_queue_redecision_required"] = true;
                        execution["queue_replan_stop_reason"] = "selected_npc_contact_could_not_rebind";
                    }
                    else if (QueueReplanFilter.ShouldResumeContinuationOnNextIteration(
                            activeObjectiveContinuation,
                            refreshedItems.Length))
                    {
                        // A timed wait may remain the same semantic action until
                        // the next clock boundary. Keep the selected task leased.
                        queueItems = queueItems.Take(itemIndex + 1).ToArray();
                        execution["selected_queue_redecision_required"] = false;
                        execution["selected_queue_continuation_retry_next_iteration"] = true;
                        execution["queue_replan_stop_reason"] =
                            "selected_queue_continuation_retry_next_iteration";
                    }
                }
            }
            else
            {
                execution["queue_replan_applied"] = false;
                execution["queue_replan_skip_reason"] = continueOffer ? "continue_same_daily_offer" :
                    continueShopResponse ? "continue_exact_planned_shop_dialogue_response" : replanDecision.Reason;
            }

            var selectedCandidateCompleted =
                seedPrefix is not null
                ? execution["selected_queue_candidate_completed"]?.GetValue<bool>() == true
                : wholeQueueBoundary
                ? string.Equals(
                        executionStatus,
                        "applied",
                        StringComparison.Ordinal) &&
                    itemIndex == originalPlannedItemCount - 1 &&
                    attemptedCount == originalPlannedItemCount
                : CompletesDailyCandidate();
            execution["selected_queue_candidate_completed"] = selectedCandidateCompleted;

            // A move is not a completed greeting. Retire the unopened wait and its lease,
            // leaving both people eligible on the next independently observed frame.
            if (useDailyPlan && seedPrefix is null && !wholeQueueBoundary && !selectedCandidateCompleted &&
                !completedContinuationThisStep && activeObjectiveContinuation is not null &&
                selectedQueueDecision!.Candidates.Count == 1 && executionStatus == "applied" &&
                executionRequest.OptionId == "executor.move_to_tile" && afterSnapshot.Fresh &&
                QueueReplanFilter.IsTrainingVerifiedExecution(execution) && item["runtime_priority_interrupt"] is null &&
                execution["queue_replan_applied"]?.GetValue<bool>() == true &&
                ReadString(execution, "queue_replan_kind") == "selected_queue_mechanical_continuation" &&
                itemIndex + 2 == queueItems.Length && ReadString(queueItems[itemIndex + 1], "option_id") == "executor.wait_ticks" &&
                await ReviewDoorWaitAsync(http, options, currentBeforeSnapshot, activeObjectiveContinuation,
                    queueItems[itemIndex + 1], suppressedObjectiveContinuations) is { } alternative)
            {
                activeObjectiveContinuation = null;
                queueItems = queueItems.Take(itemIndex + 1).ToArray();
                execution["queue_replan_applied"] = false;
                execution["queue_replan_item_count"] = 0;
                execution["selected_queue_redecision_required"] = true;
                execution["queue_replan_stop_reason"] = currentBeforeSnapshot["state"]?["quests"]?["active_quests"]?["value"]
                    is JsonArray log && log.OfType<JsonObject>().Any(q => ActiveIntroductionNames(q) is not null)
                    ? "review_introduction_and_event_before_door_wait" : "review_open_greeting_before_door_wait";
                execution["door_wait_alternative_npc"] = alternative;
            }

            // The contact succeeded. Rebinding the next trip inside its open dialogue
            // would manufacture a rejected movement. Leave the close to normal recovery.
            if (useDailyPlan && selectedCandidateCompleted && completedContinuationThisStep &&
                seedPrefix is null && !wholeQueueBoundary && activeObjectiveContinuation is null &&
                itemIndex + 1 < queueItems.Length && afterSnapshot.Fresh &&
                executionRequest.OptionId == "executor.social_interact" &&
                string.IsNullOrWhiteSpace(options.ExecutorOptionId) && QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
                item["runtime_priority_interrupt"] is null && !HasPriorityStoryEventInterrupt(currentBeforeSnapshot) &&
                QueueReplanFilter.ShouldYieldAfterTalk(
                    item, selectedQueueIndex, queueItems[itemIndex + 1], execution, currentBeforeSnapshot))
            {
                execution["selected_queue_redecision_required"] = true;
                execution["queue_replan_stop_reason"] = "completed_talk_waiting_for_dialogue_close";
            }

            await File.WriteAllTextAsync(executionPath, execution.ToJsonString(JsonOptions), Encoding.UTF8);
            stepResults.Add(JsonNode.Parse(execution.ToJsonString(JsonOptions)));
            finalExecution = execution;
            if (execution["selected_queue_redecision_required"]?.GetValue<bool>() == true)
            {
                break;
            }
        }

        await ContentAddressedJsonArtifactStore.WriteAsync(
            aggregateAfterPath,
            finalAfterJson,
            options.SnapshotArtifactMode);
        var aggregate = JsonNode.Parse((finalExecution ?? new JsonObject()).ToJsonString(JsonOptions))?.AsObject() ?? new JsonObject();
        aggregate["effective_before_state_hash"] = stateHash;
        if (ownedSeedControllerStop is not null) aggregate["owned_seed_controller_stop"] = ownedSeedControllerStop;
        aggregate["effective_before_snapshot_path"] = beforeSnapshotPath;
        aggregate["queue_execution_mode"] = finalExecution?["queue_execution_mode"]?.DeepClone() ?? "sequential_queue_items";
        aggregate["planned_item_count"] = originalPlannedItemCount;
        aggregate["final_pending_item_count"] = QueueReplanFilter.RemainingQueueItemCount(
            queueItems.Length,
            attemptedCount);
        aggregate["executed_item_count"] = attemptedCount;
        aggregate["dispatch_gate_replan_count"] = dispatchGateReplanCount;
        aggregate["max_queue_item_attempts"] = options.MaxQueueItemAttempts;
        if (deferredBoardOffer)
            aggregate["daily_board_deferred_for_acceptance_budget"] = true;
        if (deferredShopTransaction)
            aggregate["selected_shop_transaction_deferred_for_cleanup_budget"] = true;
        aggregate["step_results"] = stepResults;
        aggregate["after_snapshot_path"] = aggregateAfterPath;
        aggregate["execution_path"] = aggregateExecutionPath;
        aggregate["after_state_hash"] = ReadString(finalAfterSnapshot, "state_hash");
        aggregate["before_game_tick"] = ReadLong(beforeSnapshot, "game_tick");
        aggregate["after_game_tick"] = ReadLong(finalAfterSnapshot, "game_tick");
        aggregate["state_hash_changed"] = !string.Equals(stateHash, ReadString(finalAfterSnapshot, "state_hash"), StringComparison.Ordinal);
        if (options.UseTeacherPreferenceQueue ||
            options.UsePrecompiledQueue ||
            options.EmitQueueExecutionReceipt)
        {
            var receiptSteps = stepResults.OfType<JsonObject>().ToArray();
            var receiptClassification =
                QueueExecutionReceiptClassifier.Classify(receiptSteps);
            aggregate["schema_version"] = "queue_execution_receipt.v1";
            aggregate["run_id"] = options.RunId;
            aggregate["queue_id"] = originalQueueId;
            aggregate["source_state_hash"] = stateHash;
            aggregate["after_snapshot_fresh"] =
                receiptClassification.AllSnapshotsFresh;
            aggregate["selected_candidate_id"] = selectedCandidateId;
            aggregate["selected_candidate_completed"] =
                receiptClassification.SelectedCandidateCompleted;
            aggregate["queue_progress_verified"] =
                receiptClassification.ExecutionProgressVerified;
            aggregate["status"] = receiptClassification.Status;
            aggregate["success"] = receiptClassification.Success;
            aggregate["block_reasons"] = new JsonArray(receiptSteps
                .SelectMany(step => ReadArrayStrings(step, "block_reasons"))
                .Distinct(StringComparer.Ordinal)
                .Select(reason => JsonValue.Create(reason))
                .ToArray());
        }
        aggregate["source"] = options.ExecutorFeedbackSource;
        aggregate["objective_continuation_completed"] = objectiveContinuationCompleted;
        if (introduction is not null) aggregate["wait_introduction_attempted"] = true;
        aggregate["completed_objective_continuations"] = completedObjectiveContinuations;
        aggregate["objective_continuation_suppressed_until_day_change"] =
            completedObjectiveContinuations.Count > 0;
        aggregate["objective_continuation"] = activeObjectiveContinuation is null
            ? null
            : JsonNode.Parse(activeObjectiveContinuation.ToJsonString(JsonOptions));
        var continuationIsSocial = string.Equals(objectiveContinuationKind, "social", StringComparison.Ordinal);
        var continuationIsQuest = string.Equals(objectiveContinuationKind, "quest", StringComparison.Ordinal);
        aggregate["social_objective_completed"] = objectiveContinuationCompleted && continuationIsSocial;
        aggregate["social_objective_continuation"] = continuationIsSocial && activeObjectiveContinuation is not null
            ? JsonNode.Parse(activeObjectiveContinuation.ToJsonString(JsonOptions))
            : null;
        aggregate["quest_objective_completed"] = objectiveContinuationCompleted && continuationIsQuest;
        aggregate["quest_objective_continuation"] = continuationIsQuest && activeObjectiveContinuation is not null
            ? JsonNode.Parse(activeObjectiveContinuation.ToJsonString(JsonOptions))
            : null;
        if (selectedQueueDecision is not null)
        {
            var currentCandidateCompleted = stepResults
                .Select(node => node as JsonObject)
                .Any(step =>
                    step is not null &&
                    step["selected_queue_candidate_completed"]?.GetValue<bool>() == true &&
                    step["effective_selected_queue_index"]?.GetValue<int>() ==
                        selectedQueueIndex);
            var redecisionRequired = aggregate[
                "selected_queue_redecision_required"]?.GetValue<bool>() == true;
            var resumeQueueIndex = activeObjectiveContinuation is not null
                ? selectedQueueIndex
                : currentCandidateCompleted
                    ? selectedQueueIndex + 1
                    : selectedQueueIndex;
            var decisionComplete = !redecisionRequired &&
                resumeQueueIndex >= selectedQueueDecision.Candidates.Count;
            aggregate["selected_queue_decision_complete"] = decisionComplete;
            aggregate["selected_queue_candidate_count"] =
                selectedQueueDecision.Candidates.Count;
            aggregate["selected_queue_resume_index"] = decisionComplete
                ? -1
                : resumeQueueIndex;
            aggregate["selected_queue_resume_candidate_id"] =
                !decisionComplete &&
                resumeQueueIndex >= 0 &&
                resumeQueueIndex < selectedQueueDecision.Candidates.Count
                    ? selectedQueueDecision.CandidateAt(resumeQueueIndex).CandidateId
                    : string.Empty;
        }
        await File.WriteAllTextAsync(aggregateExecutionPath, aggregate.ToJsonString(JsonOptions), Encoding.UTF8);
        if (QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
            QueueReplanFilter.DeferUnreachableFarmTarget(
                suppressedObjectiveContinuations, aggregate, ReadInGameTime(finalAfterSnapshot)))
            AppendProgress(options, "farm_target_deferred", iteration, stateHash, queueId,
                "reason=unreachable_target candidate_id=" + ReadString(aggregate, "effective_selected_candidate_id") +
                " retry_after_game_minutes=" + QueueReplanFilter.FarmRetryMinutes);
        return aggregate;
    }

    private static bool HasPriorityStoryEventInterrupt(JsonObject snapshot)
    {
        if (snapshot["state"]?["player"]?["story_event"]?["value"] is not
            JsonObject storyEvent)
        {
            return false;
        }

        return storyEvent["active"]?.GetValue<bool>() == true &&
            storyEvent["event_up"]?.GetValue<bool>() == true &&
            storyEvent["is_festival"]?.GetValue<bool>() != true &&
            storyEvent["skipped"]?.GetValue<bool>() != true &&
            (storyEvent["player_control_sequence"]?.GetValue<bool>() != true ||
                NativeHaleyBraceletControl.Boundary(JsonSerializer.SerializeToElement(storyEvent)) is not null) &&
            string.IsNullOrWhiteSpace(
                storyEvent["active_minigame_type"]?.GetValue<string>()) &&
            !string.IsNullOrWhiteSpace(
                storyEvent["event_id"]?.GetValue<string>());
    }

}
