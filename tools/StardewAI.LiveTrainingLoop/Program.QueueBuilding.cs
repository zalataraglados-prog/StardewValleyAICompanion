using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task<JsonObject> BuildQueueFromMockActionAsync(HttpClient http, LiveTrainingOptions options, string stateHash)
    {
        var mockRequest = JsonSerializer.Serialize(new
        {
            goal = options.Goal,
            state_hash = stateHash,
            execution_mode = options.TargetExecutionMode
        }, JsonOptions);
        var modelOutput = await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/mock-model/small-model-action", mockRequest);
        return await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/small-model/action-queue/compile", modelOutput.ToJsonString(JsonOptions));
    }

    private static string BuildParameterizedActionRequest(LiveTrainingOptions options, string stateHash)
    {
        if (string.IsNullOrWhiteSpace(options.ActionOptionId))
        {
            throw new InvalidOperationException("parameterized action requires --action-option-id.");
        }

        return JsonSerializer.Serialize(new
        {
            schema_version = "small_model_action.v1",
            model_output_id = "model-output.live." + Guid.NewGuid().ToString("N"),
            source_model = "local-parameterized-action.v1",
            state_hash = stateHash,
            goal_id = options.Goal,
            execution_mode = options.TargetExecutionMode,
            actor = options.TargetActor,
            actions = new[]
            {
                new
                {
                    action_id = "action.live." + Guid.NewGuid().ToString("N"),
                    option_id = options.ActionOptionId,
                    rationale = "runtime parameterized action acceptance",
                    parameters = options.ActionParameters
                }
            }
        }, JsonOptions);
    }

    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)> BuildQueueFromDailyPlanAsync(
        HttpClient http,
        LiveTrainingOptions options,
        string stateHash,
        IReadOnlyCollection<JsonObject> suppressedObjectiveContinuations,
        IReadOnlyList<string>? candidateOptionIdsOverride = null,
        IReadOnlyList<SmallModelActionParameter>? candidateParametersOverride = null,
        string? candidateKindOverride = null,
        string? candidateIdOverride = null,
        int? maxCandidatesOverride = null,
        string? goalIdOverride = null,
        bool priorityStoryEventInterrupt = false,
        JsonObject? activeObjectiveContinuation = null,
        Func<DailyPlanCompileRequest, DailyPlanCompileRequest>? prepareCompositionRequest = null)
        => await BuildQueueFromDailyPlanExcludingDirectionsAsync(
            http, options, stateHash, suppressedObjectiveContinuations,
            candidateOptionIdsOverride, candidateParametersOverride, candidateKindOverride,
            candidateIdOverride, maxCandidatesOverride, goalIdOverride, priorityStoryEventInterrupt,
            activeObjectiveContinuation, prepareCompositionRequest);

    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)> BuildQueueFromDailyPlanExcludingDirectionsAsync(
        HttpClient http, LiveTrainingOptions options, string stateHash,
        IReadOnlyCollection<JsonObject> suppressedObjectiveContinuations,
        IReadOnlyList<string>? candidateOptionIdsOverride = null,
        IReadOnlyList<SmallModelActionParameter>? candidateParametersOverride = null,
        string? candidateKindOverride = null, string? candidateIdOverride = null,
        int? maxCandidatesOverride = null, string? goalIdOverride = null,
        bool priorityStoryEventInterrupt = false, JsonObject? activeObjectiveContinuation = null,
        Func<DailyPlanCompileRequest, DailyPlanCompileRequest>? prepareCompositionRequest = null,
        string[]? excludedDirectionIds = null, bool homeWorkReview = false, bool introductionReview = false,
        bool managedCloseReview = false, string? homeboundMap = null, bool doorWaitReview = false,
        bool allowHomeboundStorageCraft = false, bool harvestDepositOnly = false,
        bool reviewSuppressedIncome = false, bool allowSocialGateWork = false, bool allowManagedGateWork = false)
    {
        var requestedGoalId = string.IsNullOrWhiteSpace(goalIdOverride)
            ? options.Goal
            : goalIdOverride;
        var maxCandidates = maxCandidatesOverride ?? options.DailyPlanMaxCandidates;
        if (maxCandidates is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxCandidatesOverride),
                "daily plan max candidates must be between 1 and 64");
        }
        var candidateOptionIds = candidateOptionIdsOverride ??
            options.DailyPlanCandidateOptionIds;
        var candidateParameters = candidateParametersOverride ??
            options.DailyPlanCandidateParameters;
        var nativeStoryInterrupt = priorityStoryEventInterrupt &&
            options.TargetExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer;
        var explicitCandidates =
            candidateParameters.Count > 0
                ? new object[]
                {
                    new
                    {
                        option_id = candidateOptionIds[0],
                        explicit_confirmation_granted = options.DailyPlanExplicitConfirmationGranted,
                        invocation_source = options.DailyPlanInvocationSource,
                        parameters = candidateParameters
                    }
                }
                : Array.Empty<object>();
        var scopedRequest = candidateOptionIdsOverride is not null || candidateParametersOverride is not null ||
            candidateKindOverride is not null || candidateIdOverride is not null || maxCandidatesOverride.HasValue || goalIdOverride is not null;
        var autonomousTeacher = !scopedRequest && prepareCompositionRequest is null && !priorityStoryEventInterrupt &&
            QueueReplanFilter.IsGlobalBaselineTeacher(options);
        var globalTeacher = autonomousTeacher && activeObjectiveContinuation is null;
        // Clearing candidate filters to append owned maintenance is not a new
        // strategy. Keep global priorities and budgets without opening prerequisites.
        var managedGlobal = prepareCompositionRequest is not null && options.UseManagedCropTeacher &&
            options.UseDailyPlan && QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
            !priorityStoryEventInterrupt && activeObjectiveContinuation is null &&
            candidateOptionIdsOverride is null && candidateParametersOverride is null &&
            string.IsNullOrEmpty(candidateKindOverride) && string.IsNullOrEmpty(candidateIdOverride) &&
            !maxCandidatesOverride.HasValue && goalIdOverride is null;
        var maintenance = QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
            candidateOptionIdsOverride is [StageOneDailyMaintenancePreemptionPolicy.CandidateOptionId] &&
            candidateKindOverride == StageOneDailyMaintenancePreemptionPolicy.CandidateKind &&
            candidateParameters.Count == 0 && !priorityStoryEventInterrupt && prepareCompositionRequest is null;
        // A connector owns no stock. Reapply the autonomous budget at the
        // destination without widening the locked objective to the whole pool.
        var resumeStock = autonomousTeacher &&
            (ReadString(activeObjectiveContinuation, "kind") is "economy_shipping" or "economy_sale" ||
             ReadString(activeObjectiveContinuation, "option_id") is "social.gift_npc" or "quest.advance");
        var rankRequest = JsonSerializer.Serialize(new
        {
            goal_id = requestedGoalId,
            execution_mode = options.TargetExecutionMode,
            policy_checkpoint_path = string.IsNullOrWhiteSpace(options.EffectivePolicyCheckpointPath)
                ? null
                : Path.GetFullPath(options.EffectivePolicyCheckpointPath),
            require_structured_policy = options.RequireStructuredPolicy,
            route_timing_calibration_json = string.IsNullOrWhiteSpace(options.RouteTimingCalibrationPath)
                ? null : File.ReadAllText(options.RouteTimingCalibrationPath),
            dataset_path = Path.GetFullPath(options.DatasetPath),
            state_hash = stateHash,
            candidate_option_ids = explicitCandidates.Length == 0
                ? candidateOptionIds
                : Array.Empty<string>(),
            candidates = explicitCandidates,
            prepare_grandpa_prerequisites = globalTeacher || resumeStock,
            priority_story_event_interrupt = nativeStoryInterrupt,
            include_blocked_options = false
        }, JsonOptions);
        var closing = QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
            candidateOptionIdsOverride is ["recovery.stabilize_day"] &&
            candidateParameters.Any(p => p.Name == "control_plane.native_save_boundary" && p.Value == "true");
        if (autonomousTeacher || maintenance || closing || homeWorkReview || managedGlobal || excludedDirectionIds is { Length: > 0 })
        {
            var rerank = JsonNode.Parse(rankRequest)!.AsObject();
            if (managedGlobal) rerank["protect_production_stock"] = true;
            if (reviewSuppressedIncome && globalTeacher && !managedCloseReview)
                rerank["review_suppressed_income"] = true;
            if ((globalTeacher || managedGlobal) && suppressedObjectiveContinuations.Count > 0)
                rerank["local_work_suppressions"] = JsonSerializer.SerializeToNode(suppressedObjectiveContinuations, JsonOptions);
            if (autonomousTeacher || maintenance || closing || homeWorkReview) rerank["plan_day_close"] = true;
            if (excludedDirectionIds is { Length: > 0 })
                rerank["excluded_direction_ids"] = JsonSerializer.SerializeToNode(excludedDirectionIds, JsonOptions);
            rankRequest = rerank.ToJsonString(JsonOptions);
        }
        var ranking = await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/planner/baseline/rank-options", rankRequest);
        var resolvedGoalId = ranking["goal_resolution"]?[
            "effective_goal_id"]?.GetValue<string>();
        var effectiveGoalId = string.IsNullOrWhiteSpace(resolvedGoalId)
            ? requestedGoalId
            : resolvedGoalId;
        var rankedCandidates = ranking["ranked_event_candidates"]?.AsArray() ?? new JsonArray();
        var goalResolution = ranking["goal_resolution"]?.AsObject();
        var exclusiveRecovery = rankedCandidates.Any(node =>
        {
            var candidate = node?.AsObject();
            return string.Equals(
                    ReadString(candidate, "option_id"),
                    "recovery.stabilize_day",
                    StringComparison.Ordinal) ||
                ReadString(candidate, "kind").StartsWith(
                    "recovery_",
                    StringComparison.Ordinal);
        });
        if (managedGlobal && !exclusiveRecovery && ReadString(goalResolution, "status") == "resolved" &&
            ReadString(goalResolution, "source_state_hash") != stateHash)
            throw new InvalidDataException("Managed global priority belongs to a different source.");
        var primaryCandidateIds = GlobalDailyPrimaryCandidates(options, goalResolution,
            exclusiveRecovery, priorityStoryEventInterrupt, activeObjectiveContinuation is not null,
            (scopedRequest || prepareCompositionRequest is not null) && !managedGlobal);
        var goalBoundCandidates = (prepareCompositionRequest is not null || primaryCandidateIds is not null) && !exclusiveRecovery && !priorityStoryEventInterrupt
            ? JsonNode.Parse(rankedCandidates.ToJsonString())!.AsArray()
            : priorityStoryEventInterrupt &&
            !exclusiveRecovery
                ? QueueReplanFilter.FilterPriorityStoryEventInterruptCandidates(
                    rankedCandidates)
                : QueueReplanFilter.FilterGoalResolutionBoundCandidates(
                    rankedCandidates,
                    goalResolution,
                    exclusiveRecovery);
        // An interrupted contact has a typed objective but no selected-queue lease. A new
        // strategic direction can exclude its local terminal before the identity filter runs.
        var resumeSocial = autonomousTeacher && !exclusiveRecovery &&
            ReadString(goalResolution, "status") is "resolved" or "no_actionable_direction" &&
            ReadString(goalResolution, "source_state_hash") == stateHash &&
            ReadString(activeObjectiveContinuation, "kind") == "social" &&
            ReadString(activeObjectiveContinuation, "option_id") is "social.talk_npc" or "social.gift_npc";
        var (resumedContact, questionBlocked) = resumeSocial
            ? await RefreshLocalContactAsync(http, options, stateHash, activeObjectiveContinuation!, suppressedObjectiveContinuations)
            : (null, false);
        if (resumedContact is not null)
        {
            // Retain the strategic proposal for audit. Only the refreshed row owns this decision.
            effectiveGoalId = requestedGoalId;
            primaryCandidateIds = [ReadString(resumedContact, "candidate_id")];
            goalBoundCandidates = new JsonArray(resumedContact.DeepClone());
            ranking["ranked_event_candidates"] = goalBoundCandidates.DeepClone();
        }
        else if (resumeSocial)
        {
            // A stale broad contact must not override a failed rebind. Travel still needs
            // its original direction binding, route gates and typed identity.
            goalBoundCandidates = new JsonArray(goalBoundCandidates.OfType<JsonObject>()
                .Where(row => ReadString(row, "kind") == "route_connector_tile")
                .Select(row => row.DeepClone()).ToArray());
        }
        var unsuppressedCandidates = QueueReplanFilter.FilterSuppressedContinuations(
            goalBoundCandidates,
            suppressedObjectiveContinuations);
        var globalWork = (globalTeacher || managedGlobal) && !exclusiveRecovery;
        if (globalWork)
            unsuppressedCandidates = QueueReplanFilter.FilterTeacherTrades(unsuppressedCandidates,
                primaryCandidateIds, suppressedObjectiveContinuations, ranking);
        var allBoundPrimarySuppressed = false;
        if (primaryCandidateIds is { Length: > 0 } && suppressedObjectiveContinuations.Count > 0 &&
            ReadString(goalResolution, "source_state_hash") == stateHash)
        {
            var originalIds = goalBoundCandidates.OfType<JsonObject>().Select(row => ReadString(row, "candidate_id"));
            var retainedIds = unsuppressedCandidates.OfType<JsonObject>().Select(row => ReadString(row, "candidate_id"));
            var suppressedIds = originalIds.Except(retainedIds, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            allBoundPrimarySuppressed = primaryCandidateIds.All(suppressedIds.Contains);
        }
        var continuationFilterActive =
            activeObjectiveContinuation is not null &&
            !exclusiveRecovery &&
            !priorityStoryEventInterrupt;
        var continuationCandidates = continuationFilterActive
            ? QueueReplanFilter.FilterRankedCandidates(
                unsuppressedCandidates,
                activeObjectiveContinuation)
            : JsonNode.Parse(unsuppressedCandidates.ToJsonString())?
                .AsArray() ?? new JsonArray();
        var introductionRoute = autonomousTeacher && continuationFilterActive && continuationCandidates.Count == 0
            ? QueueReplanFilter.BoundIntroductionRoute(rankedCandidates, unsuppressedCandidates,
                goalResolution, stateHash, activeObjectiveContinuation!, suppressedObjectiveContinuations)
            : null;
        if (introductionRoute is not null)
            continuationCandidates.Add(introductionRoute.DeepClone());
        var effectiveCandidateKind = exclusiveRecovery
            ? string.Empty
            : candidateKindOverride ?? options.DailyPlanCandidateKind;
        var selectedCandidates =
            QueueReplanFilter.FilterCandidateKind(
                continuationCandidates,
                effectiveCandidateKind);
        var effectiveCandidateId = exclusiveRecovery
            ? string.Empty
            : candidateIdOverride ?? options.DailyPlanCandidateId;
        selectedCandidates =
            QueueReplanFilter.FilterCandidateId(
                selectedCandidates,
                effectiveCandidateId);
        if (globalWork)
            selectedCandidates = new JsonArray(selectedCandidates.OfType<JsonObject>()
                .Where(row => HasWorkPurpose(row, primaryCandidateIds))
                .Select(row => row.DeepClone()).ToArray());
        if (primaryCandidateIds is not null)
        {
            var present = selectedCandidates.Select(node => ReadString(node?.AsObject(), "candidate_id")).ToHashSet(StringComparer.Ordinal);
            primaryCandidateIds = primaryCandidateIds.Where(present.Contains).ToArray();
        }
        // Wait reviews may quote only the first independently bound greeting, local or en route.
        // Never compile unrelated work (which can itself bind a spending or machine intent).
        if (introductionReview || doorWaitReview)
        {
            var first = selectedCandidates.OfType<JsonObject>().FirstOrDefault(row =>
                primaryCandidateIds?.Contains(ReadString(row, "candidate_id"), StringComparer.Ordinal) == true);
            if (!globalTeacher || exclusiveRecovery || first is null ||
                ReadString(goalResolution, "source_state_hash") != stateHash ||
                ReadString(first, "option_id") != "social.talk_npc" ||
                ReadString(first, "kind") != (doorWaitReview ? "route_connector_tile" : "social_talk_current") ||
                doorWaitReview && (ReadString(goalResolution, "direction_id") != "raise_friendships" ||
                    effectiveGoalId != "goal.social.raise_friendships" ||
                    first["block_reasons"] is not JsonArray { Count: 0 } ||
                    first["gate_reasons"] is not JsonArray { Count: 0 }) ||
                ReadString(first, "timeline_status") != "ready_now" || (bool?)first["available"] != true ||
                (bool?)first["allowed_now"] != true || (bool?)first["allowed_today"] != true)
                return (new(), new(), new(), ranking);
            selectedCandidates = new JsonArray(first.DeepClone());
            primaryCandidateIds = [ReadString(first, "candidate_id")];
            maxCandidates = 1;
        }
        // Keep the accepted trip home. Rank against current commitments and suppressions,
        // but never compile a new goal or spend resources on an unrelated queue here.
        if (homeboundMap is not null)
        {
            if (!globalWork || !globalTeacher || ReadString(goalResolution, "source_state_hash") != stateHash ||
                ReadString(goalResolution, "status") is not ("resolved" or "no_actionable_direction"))
                return (new(), new(), new(), ranking);
            selectedCandidates = LocalWorkQuotes(selectedCandidates, ranking, homeboundMap,
                harvestDepositOnly, allowHomeboundStorageCraft);
            if (selectedCandidates.Count == 0)
            {
                // Distinguish a completed, empty comparison from an ineligible
                // review (including exclusive recovery) above.
                ranking["empty_homebound_work_review"] = true;
                return (new(), new(), new(), ranking);
            }
            primaryCandidateIds = null;
            effectiveGoalId = requestedGoalId;
            maxCandidates = 1;
        }
        var objectiveContinuationFilter = new JsonObject
        {
            ["active"] = continuationFilterActive,
            ["exclusive_recovery_override"] = exclusiveRecovery,
            ["objective"] = continuationFilterActive
                ? JsonNode.Parse(
                    activeObjectiveContinuation!.ToJsonString())
                : null,
            ["input_candidate_count"] = rankedCandidates.Count,
            ["selected_candidate_count"] = continuationCandidates.Count,
            ["policy"] = exclusiveRecovery
                ? "exclusive_recovery_preempts_objective_continuation"
                : "typed_objective_identity_match;fail_closed_no_objective_switch"
        };
        if (resumedContact is not null)
            objectiveContinuationFilter["local_candidate_id"] = ReadString(resumedContact, "candidate_id");
        if (introductionRoute is not null)
            objectiveContinuationFilter["bound_introduction_route_id"] = ReadString(introductionRoute, "candidate_id");
        if (questionBlocked && continuationCandidates.Count == 0)
            objectiveContinuationFilter["npc_question_state_hash"] = stateHash;
        ranking["objective_continuation_filter"] = objectiveContinuationFilter;
        ranking["goal_resolution_binding_filter"] = new JsonObject
        {
            ["active"] = resumedContact is null && !exclusiveRecovery &&
                !priorityStoryEventInterrupt &&
                (string.Equals(
                        ReadString(goalResolution, "status"),
                        "resolved",
                        StringComparison.Ordinal) ||
                    string.Equals(
                        ReadString(goalResolution, "status"),
                        "planning_handoff_required",
                        StringComparison.Ordinal)),
            ["resolution_status"] =
                ReadString(goalResolution, "status"),
            ["input_candidate_count"] = rankedCandidates.Count,
            ["selected_candidate_count"] = goalBoundCandidates.Count,
            ["policy"] = priorityStoryEventInterrupt
                ? "active_native_story_event_interrupt_preempts_strategic_goal_binding;" +
                    "exact_story_advance_event_only"
                : exclusiveRecovery
                    ? "exclusive_recovery_preempts_strategic_goal_binding"
                : "resolved_goal_compiles_only_exact_bound_candidate_ids;" +
                    "planning_handoff_compiles_no_broad_candidates;" +
                    "unresolved_or_not_applicable_goal_preserves_ranked_candidates;" +
                    "fail_closed_when_resolved_binding_is_empty"
        };
        ranking["social_continuation_filter"] = JsonNode.Parse(
            objectiveContinuationFilter.ToJsonString(JsonOptions));
        if (primaryCandidateIds is not null)
        {
            ranking["goal_resolution_binding_filter"]!["policy"] = resumedContact is not null
                ? "fresh_local_contact_for_existing_social_objective"
                : "global_joint_primary_goal_before_optional_work;shared_calendar_energy_and_resources";
            ranking["goal_resolution_binding_filter"]!["primary_candidate_ids"] = JsonSerializer.SerializeToNode(primaryCandidateIds, JsonOptions);
        }
        if (homeboundMap is not null)
        {
            ranking["goal_resolution_binding_filter"]!["policy"] = harvestDepositOnly
                ? "harvest_capacity_only_quote_whole_stack_deposit" : "retained_return_only_quote_independent_local_work";
            ranking["goal_resolution_binding_filter"]!["selected_candidate_count"] = selectedCandidates.Count;
        }
        ranking["released_objective_suppression"] = new JsonObject
        {
            ["active"] = suppressedObjectiveContinuations.Count > 0,
            ["suppressed_objective_count"] = suppressedObjectiveContinuations.Count,
            ["input_candidate_count"] = rankedCandidates.Count,
            ["selected_candidate_count"] = unsuppressedCandidates.Count,
            ["policy"] = "same_typed_objective_suppressed_until_game_day_changes;unreachable_farm_target_until_retry_at_or_day_change;" +
                "collection_deferred_bait_until_verified_pot_collection_or_day_change"
        };
        ranking["candidate_kind_filter"] = new JsonObject
        {
            ["active"] = !string.IsNullOrWhiteSpace(
                effectiveCandidateKind),
            ["requested_kind"] = options.DailyPlanCandidateKind,
            ["required_kind"] = effectiveCandidateKind,
            ["input_candidate_count"] = continuationCandidates.Count,
            ["selected_candidate_count"] = selectedCandidates.Count,
            ["policy"] =
                "explicit_runtime_calibration_initial_slice_only;" +
                "typed_objective_continuation_overrides_kind_filter"
        };
        ranking["candidate_id_filter"] = new JsonObject
        {
            ["active"] = !string.IsNullOrWhiteSpace(
                effectiveCandidateId),
            ["requested_candidate_id"] =
                options.DailyPlanCandidateId,
            ["required_candidate_id"] = effectiveCandidateId,
            ["selected_candidate_count"] = selectedCandidates.Count,
            ["policy"] =
                "explicit_runtime_calibration_initial_slice_only;" +
                "exact_candidate_id;" +
                "typed_objective_continuation_overrides_id_filter"
        };
        var compileRequest = JsonSerializer.Serialize(new
        {
            state_hash = stateHash,
            goal_id = effectiveGoalId,
            execution_mode = options.TargetExecutionMode,
            max_candidates = maxCandidates,
            compile_action_queue = !managedCloseReview,
            compare_work_before_social_gate = (managedCloseReview ? allowManagedGateWork : allowSocialGateWork) &&
                globalTeacher && !exclusiveRecovery && !introductionReview && !homeWorkReview && homeboundMap is null && !doorWaitReview &&
                primaryCandidateIds is { Length: > 0 } && effectiveGoalId == "goal.social.raise_friendships",
            priority_story_event_interrupt = nativeStoryInterrupt,
            ranked_event_candidates = JsonNode.Parse(selectedCandidates.ToJsonString(JsonOptions))
        }, JsonOptions);
        var compileActionQueue = !managedCloseReview;
        var plannedWork = (autonomousTeacher || maintenance || homeWorkReview) && !exclusiveRecovery;
        var homeOnly = QueueReplanFilter.IsGlobalBaselineTeacher(options) && exclusiveRecovery &&
            selectedCandidates.Count > 0 && selectedCandidates.OfType<JsonObject>().All(IsAutonomousHomeAction);
        if (plannedWork || homeOnly)
            compileRequest = WithPlannedDayClose(compileRequest, globalTeacher && !exclusiveRecovery &&
                string.IsNullOrEmpty(effectiveCandidateKind) && string.IsNullOrEmpty(effectiveCandidateId) &&
                (homeboundMap is not null || primaryCandidateIds is { Length: > 0 } ||
                 primaryCandidateIds is null && ReadString(goalResolution, "status") == "no_actionable_direction"));
        if (prepareCompositionRequest is not null && !exclusiveRecovery && !priorityStoryEventInterrupt)
        {
            var prepared = prepareCompositionRequest(JsonSerializer.Deserialize<DailyPlanCompileRequest>(compileRequest, JsonOptions)!);
            compileActionQueue = prepared.CompileActionQueue;
            compileRequest = JsonSerializer.Serialize(prepared, JsonOptions);
            ranking["goal_resolution_binding_filter"]!["active"] = primaryCandidateIds is not null;
            ranking["goal_resolution_binding_filter"]!["policy"] = primaryCandidateIds is null
                ? "joint_daily_composition_preserves_other_goal_candidates"
                : "joint_daily_required_before_bound_primary_before_optional_work";
        }
        var response = await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/planner/daily-plan/compile",
            primaryCandidateIds is null ? WithJointDailyCalendar(compileRequest, options)
                : WithGlobalDailyPrimaryCandidates(compileRequest, primaryCandidateIds,
                    globalTeacher && ReadString(goalResolution, "direction_id") == "earn_money"));
        var plan = response["plan"]?.AsObject() ?? throw new InvalidOperationException("daily plan response did not include plan");
        VerifyGlobalDailyPrimaryResponse(plan, primaryCandidateIds);
        if (homeOnly && (autonomousTeacher || maintenance) && options.RequireNativeSaveBoundary)
            ranking["global_primary_budget_recovery"] = new JsonObject { ["reason"] = "native_home_action_selected" };
        var queue = compileActionQueue
            ? response["action_queue"]?.AsObject() ?? throw new InvalidOperationException("daily plan response did not include action_queue")
            : new JsonObject();
        if (introductionReview || doorWaitReview || homeboundMap is not null) return (response, plan, queue, ranking);
        var nextExcluded = resumedContact is not null ? null : NextGlobalDailyExcludedDirections(
            options, stateHash, goalResolution, primaryCandidateIds, plan, managedCloseReview ? null : queue,
            allBoundPrimarySuppressed, excludedDirectionIds ?? Array.Empty<string>());
        if (nextExcluded is not null)
        {
            var alternative = await BuildQueueFromDailyPlanExcludingDirectionsAsync(
                http, options, stateHash, suppressedObjectiveContinuations,
                excludedDirectionIds: nextExcluded, managedCloseReview: managedCloseReview,
                // Keep an exhausted sale pending across unsuccessful directions on this same snapshot.
                reviewSuppressedIncome: globalTeacher && !managedCloseReview && !homeWorkReview &&
                    (reviewSuppressedIncome ||
                     allBoundPrimarySuppressed && ReadString(goalResolution, "direction_id") == "earn_money"),
                allowSocialGateWork: allowSocialGateWork, allowManagedGateWork: allowManagedGateWork);
            var audit = alternative.Ranking["direction_reselection_audit"] as JsonArray;
            if (audit is null)
            {
                audit = new JsonArray();
                alternative.Ranking["direction_reselection_audit"] = audit;
            }
            audit.Insert(0, new JsonObject
            {
                ["source_state_hash"] = stateHash,
                ["excluded_direction_id"] = ReadString(goalResolution, "direction_id"),
                ["reason"] = allBoundPrimarySuppressed ? "primary_suppressed_on_current_day" : "primary_does_not_fit_current_budget",
                ["blocked_compile_response"] = response.DeepClone()
            });
            return alternative;
        }
        // A managed review selects work only. Its owner must retain the
        // original route and overnight transaction if no work fits.
        if (!managedCloseReview && options.RequireNativeSaveBoundary)
        {
            var recoveryReason = plannedWork && (maintenance && selectedCandidates.Count > 0 ||
                globalTeacher && ReadString(goalResolution, "status") == "no_actionable_direction") &&
                IsPinnedEmptyDailyCompile(stateHash, plan, queue) && ExhaustedDay(plan)
                    ? NativeSaveIngressRecovery.NoWorkReason
                    : globalTeacher && !exclusiveRecovery && ranking["teacher_trade_exclusions"] is JsonArray { Count: > 0 } &&
                ReadString(goalResolution, "status") == "no_actionable_direction" && selectedCandidates.Count == 0 &&
                IsPinnedEmptyDailyCompile(stateHash, plan, queue)
                    ? "no_goal_backed_trade_or_other_work_available"
                    : excludedDirectionIds is { Length: > 0 } &&
                ReadString(goalResolution, "status") == "no_actionable_direction" &&
                IsPinnedEmptyDailyCompile(stateHash, plan, queue)
                    ? "all_reselected_directions_and_optional_work_exhausted"
                    : allBoundPrimarySuppressed && primaryCandidateIds is { Length: 0 } &&
                IsPinnedEmptyDailyCompile(stateHash, plan, queue)
                    ? "all_bound_primary_work_suppressed_until_game_day_changes"
                    : GlobalDailyPrimaryTimeExhausted(stateHash, primaryCandidateIds, plan, queue)
                        ? "all_bound_primary_work_exceeds_daily_time_budget"
                        : null;
            if (recoveryReason is not null)
            {
                var recovery = await BuildNativeSaveBoundaryQueueAsync(http, options, stateHash);
                recovery.Ranking["global_primary_budget_recovery"] = new JsonObject
                {
                    ["reason"] = recoveryReason,
                    ["blocked_resolution"] = goalResolution?.DeepClone(),
                    ["blocked_compile_response"] = response.DeepClone()
                };
                return recovery;
            }
        }
        return (response, plan, queue, ranking);
    }

    private static Task<(
        JsonObject Response,
        JsonObject Plan,
        JsonObject Queue,
        JsonObject Ranking)> BuildPriorityStoryEventQueueAsync(
            HttpClient http,
            LiveTrainingOptions options,
            string stateHash) =>
        BuildQueueFromDailyPlanAsync(
            http,
            options,
            stateHash,
            Array.Empty<JsonObject>(),
            new[] { "story.advance_event" },
            candidateParametersOverride: Array.Empty<SmallModelActionParameter>(),
            candidateKindOverride: string.Empty,
            candidateIdOverride: string.Empty,
            maxCandidatesOverride: 1,
            priorityStoryEventInterrupt: true);

    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)> BuildNativeSaveBoundaryQueueAsync(
        HttpClient http,
        LiveTrainingOptions options,
        string stateHash,
        NativeSaveIngressRecovery? ingress = null, JsonObject? current = null,
        IReadOnlyCollection<JsonObject>? suppressed = null, FieldWorkDrop? previousDrop = null)
    {
        var detour = ingress?.Detour;
        var parameters = new List<SmallModelActionParameter>
        {
            new() { Name = "control_plane.native_save_boundary", Value = "true" }
        };
        if (detour is not null)
        {
            parameters.Add(new() { Name = NativeSaveIngressDetour.OriginParameter, Value = detour.Origin });
            parameters.Add(new() { Name = NativeSaveIngressDetour.WaypointParameter, Value = detour.Waypoint });
        }
        var boundary = await BuildQueueFromDailyPlanAsync(
            http,
            options,
            stateHash,
            Array.Empty<JsonObject>(),
            new[] { "recovery.stabilize_day" },
            parameters.ToArray());
        var inside = ingress?.TakeHomeArrival(current) == true;
        if (ingress is null || current is null || !options.RequireNativeSaveBoundary ||
            !QueueReplanFilter.IsGlobalBaselineTeacher(options)) return boundary;
        if (inside && SingleArrivalAction(boundary.Queue, stateHash, "executor.sleep", out _))
            return await ReviewHomeArrivalAsync(http, options, stateHash, current) ?? boundary;
        if (!inside && SingleArrivalAction(boundary.Queue, stateHash, "executor.traverse_connector", out var connector) &&
            ingress.TakeLastLegReview(stateHash, ReadQueueParameterString(connector, "expected_target_location"), current))
            return await ReviewLastLegAsync(http, options, stateHash, current, ingress, suppressed ?? [], previousDrop, boundary.Ranking) ?? boundary;
        return boundary;
    }

    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Evidence)> BuildQueueFromSelectedCandidateAsync(
        HttpClient http,
        LiveTrainingOptions options,
        string stateHash,
        string effectiveGoalId,
        SelectedQueueCandidateLock selectedCandidate,
        JsonObject? objectiveContinuation = null,
        bool sharedCropSelection = false)
    {
        var effectiveContinuation = objectiveContinuation ??
            selectedCandidate.ObjectiveContinuation;
        var requestParameters = effectiveContinuation is null || selectedCandidate.ExactLocalContact ||
            sharedCropSelection && ReadString(effectiveContinuation, "kind") == QueueReplanFilter.ManagedTransfer
            ? JsonNode.Parse(
                selectedCandidate.RankedCandidate["parameters"]?.ToJsonString() ?? "[]")?.AsArray() ??
                new JsonArray()
            : ContinuationRequestParameters(effectiveContinuation);
        if (sharedCropSelection && selectedCandidate.HeldScheduleLeg is { } leg)
            requestParameters.Add(new JsonObject
            {
                ["name"] = StardewAI.Core.OptionRegistry.SocialCandidateBuilder.HoldLegParameter, ["value"] = leg
            });
        var (availabilityNode, materializedNodes) = await MaterializeBoundOptionAsync(
            http, options, stateHash, effectiveGoalId, selectedCandidate.OptionId, requestParameters,
            sharedCropSelection && options.UseManagedCropTeacher && options.UseDailyPlan);
        var effectiveLock = selectedCandidate with
        {
            ObjectiveContinuation = effectiveContinuation
        };
        var selectedCandidates = sharedCropSelection
            ? CropTeacherSharedCandidateSelection.FilterMaterializedCandidates(materializedNodes, effectiveLock)
            : SelectedQueueCandidateMatcher.FilterMaterializedCandidates(materializedNodes, effectiveLock);
        // Older mixed plans could lease a quote or arcade trip as an unbound
        // extra. Rebinding the physical route cannot create the missing purpose.
        var missingPurpose = sharedCropSelection && options.UseManagedCropTeacher && options.UseDailyPlan &&
            QueueReplanFilter.IsGlobalBaselineTeacher(options) && !selectedCandidate.BoundToSourceGoal &&
            (selectedCandidate.OptionId == "economy.buy_supplies" ||
             selectedCandidate.OptionId.StartsWith("minigame.", StringComparison.Ordinal));
        if (missingPurpose) selectedCandidates = new JsonArray();
        var evidence = new JsonObject
        {
            ["schema_version"] = "selected_queue_candidate_refresh.v1",
            ["state_hash"] = stateHash,
            ["goal_id"] = effectiveGoalId,
            ["policy_model_invoked"] = false,
            ["selection_locked"] = true,
            ["selected_queue_index"] = selectedCandidate.QueueIndex,
            ["selected_candidate_id"] = selectedCandidate.CandidateId,
            ["selected_option_id"] = selectedCandidate.OptionId,
            ["objective"] = effectiveContinuation is null
                ? null
                : JsonNode.Parse(effectiveContinuation.ToJsonString(JsonOptions)),
            ["availability"] = JsonNode.Parse(availabilityNode.ToJsonString(JsonOptions)),
            ["materialized_candidate_count"] = materializedNodes.Count,
            ["selected_candidate_count"] = selectedCandidates.Count,
            ["selected_candidate_filter"] = new JsonObject
            {
                ["active"] = true,
                ["selected_candidate_count"] = selectedCandidates.Count,
                ["policy"] = effectiveContinuation is null
                    ? "locked_exact_candidate_identity;fresh_state_rebind;fail_closed;no_policy_rerank"
                    : "locked_typed_objective_identity;fresh_state_rebind;fail_closed;no_policy_rerank"
            }
        };
        if (missingPurpose) evidence["excluded_reason"] = "unbound_managed_extra_without_planned_use";
        var compileRequest = JsonSerializer.Serialize(new
        {
            state_hash = stateHash,
            goal_id = effectiveGoalId,
            execution_mode = options.TargetExecutionMode,
            max_candidates = 1,
            compile_action_queue = true,
            ranked_event_candidates = JsonNode.Parse(selectedCandidates.ToJsonString(JsonOptions))
        }, JsonOptions);
        var response = await PostJsonStringAsync(
            http,
            options.BackendUrl + "/api/v1/planner/daily-plan/compile",
            WithJointDailyCalendar(QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
                (selectedCandidate.OptionId != "recovery.stabilize_day" ||
                 selectedCandidates.OfType<JsonObject>().All(IsAutonomousHomeAction))
                    ? WithPlannedDayClose(compileRequest) : compileRequest, options));
        var plan = response["plan"]?.AsObject() ?? throw new InvalidOperationException(
            "selected queue candidate response did not include plan");
        var queue = response["action_queue"]?.AsObject() ?? throw new InvalidOperationException(
            "selected queue candidate response did not include action_queue");
        if (sharedCropSelection && selectedCandidate.GateWork is { } gate && ReadString(queue, "status") == "pending")
        {
            BindManagedGateBudget(gate, plan);
            var original = ExecutableQueueItems(queue);
            queue = await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/small-model/plan/action-queue/compile",
                plan.ToJsonString(JsonOptions)).ConfigureAwait(false);
            var bounded = ExecutableQueueItems(queue);
            if (ReadString(queue, "state_hash") != stateHash || ReadString(queue, "status") != "pending" ||
                bounded.Length == 0 || bounded.Length != original.Length ||
                bounded.Zip(original).Any(pair =>
                    ReadString(pair.First, "source_action_id") != ReadString(pair.Second, "source_action_id") ||
                    ReadString(pair.First, "option_id") != ReadString(pair.Second, "option_id") ||
                    ReadQueueParameterString(pair.First, PlannedDayClose.DispatchParameter) !=
                        gate.Steps.Single(step => step.StepId == ReadString(pair.First, "source_action_id"))
                            .Parameters.Single(p => p.Name == PlannedDayClose.DispatchParameter).Value))
                throw new InvalidDataException("Managed pre-departure work lost its dispatch bounds.");
            response["action_queue"] = queue;
        }
        // Keep the actual compile input for a rejected shared trip. The original
        // selection may refer to a connector on an entirely different map.
        if (sharedCropSelection && selectedCandidates is [JsonObject route] &&
            ReadString(route, "kind") == "route_connector_tile" && IsPinnedEmptyDailyCompile(stateHash, plan, queue))
            evidence["blocked_route_candidates"] = selectedCandidates;
        return (response, plan, queue, evidence);
    }

    private static async Task<(JsonObject? Contact, bool QuestionBlocked)> RefreshLocalContactAsync(
        HttpClient http, LiveTrainingOptions options, string stateHash, JsonObject objective,
        IReadOnlyCollection<JsonObject> suppressed)
    {
        var optionId = ReadString(objective, "option_id");
        if (string.IsNullOrWhiteSpace(ReadString(objective, "npc_name")) ||
            optionId == "social.gift_npc" && (string.IsNullOrWhiteSpace(ReadString(objective, "qualified_item_id")) ||
                !int.TryParse(ReadString(objective, "slot_index"), out var slot) || slot < 0))
            return (null, false);

        var (availability, materialized) = await MaterializeBoundOptionAsync(http, options, stateHash, options.Goal,
            optionId, ContinuationRequestParameters(objective));
        if (ReadString(availability, "state_hash") != stateHash) return (null, false);
        var matches = QueueReplanFilter.FilterRankedCandidates(materialized, objective);
        // Blocked rows never enter the ranking. Only an exact, unsuppressed match
        // in the same availability response can explain the missing terminal.
        if (matches.Count == 0 && availability["options"] is JsonArray optionsRead &&
            optionsRead is [JsonObject option] && ReadString(option, "option_id") == optionId &&
            option["social_candidates"] is JsonArray rows)
        {
            var blocked = new JsonArray();
            foreach (var row in rows.OfType<JsonObject>())
            {
                if (ReadString(row, "availability_class") != "social_continuation_npc_question" ||
                    row["available"]?.GetValue<bool>() != false) continue;
                var copy = row.DeepClone().AsObject();
                copy["option_id"] = optionId;
                blocked.Add(copy);
            }
            var held = QueueReplanFilter.FilterRankedCandidates(
                QueueReplanFilter.FilterSuppressedContinuations(blocked, suppressed), objective);
            return (null, held.Count == 1);
        }
        if (matches is not [JsonObject candidate] || candidate["available"]?.GetValue<bool>() != true ||
            ReadString(candidate, "timeline_status") != "ready_now" || candidate["allowed_now"]?.GetValue<bool>() == false ||
            candidate["allowed_today"]?.GetValue<bool>() == false ||
            ReadString(candidate, "kind") is not ("social_talk_current" or "social_gift_current" or "social_continuation_retry_wait"))
            return (null, false);

        // Last-observed-only routing is not evidence of an NPC or an actionable item here.
        return (candidate["parameters"]!.AsArray().OfType<JsonObject>().Any(p =>
            ReadString(p, "name") == "social_legality_evidence") ? candidate : null, false);
    }

    private static async Task<(JsonObject Availability, JsonArray Materialized)> MaterializeBoundOptionAsync(
        HttpClient http, LiveTrainingOptions options, string stateHash, string effectiveGoalId,
        string optionId, JsonArray requestParameters, bool sharedCropSelection = false)
    {
        var availabilityRequest = JsonSerializer.Serialize(new
        {
            state_hash = stateHash,
            refresh_teacher_trade = sharedCropSelection && QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
                optionId is "economy.ship_items" or "economy.sell_items",
            refresh_teacher_gift = QueueReplanFilter.IsGlobalBaselineTeacher(options) &&
                optionId is "social.gift_npc" or "quest.advance",
            candidates = new[]
            {
                new
                {
                    option_id = optionId,
                    explicit_confirmation_granted = options.DailyPlanExplicitConfirmationGranted,
                    invocation_source = options.DailyPlanInvocationSource,
                    parameters = requestParameters
                }
            }
        }, JsonOptions);
        var availabilityNode = await PostJsonStringAsync(
            http,
            options.BackendUrl + "/api/v1/planner/options/availability",
            availabilityRequest);
        var availability = JsonSerializer.Deserialize<OptionAvailabilityEnvelope>(
            availabilityNode.ToJsonString(JsonOptions),
            JsonOptions) ?? throw new InvalidOperationException(
                "selected queue candidate availability response is empty");

        // This is deterministic candidate materialization. It must never invoke
        // the structured policy that selected the high-level queue.
        var materialized = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            availability,
            effectiveGoalId);
        var materializedNodes = JsonNode.Parse(
            JsonSerializer.Serialize(materialized, JsonOptions))?.AsArray() ?? new JsonArray();
        return (availabilityNode, materializedNodes);
    }

    private static string WithJointDailyCalendar(string request, LiveTrainingOptions options)
    {
        if (!options.UseJointDailyCalendar) return request;
        var node = JsonNode.Parse(request)!.AsObject();
        node["use_joint_calendar"] = true;
        return node.ToJsonString(JsonOptions);
    }

    private static JsonArray ContinuationRequestParameters(
        JsonObject continuation)
    {
        var parameters = new JsonArray();
        foreach (var property in continuation)
        {
            if (string.Equals(property.Key, "kind", StringComparison.Ordinal) ||
                property.Value is not JsonValue value)
            {
                continue;
            }

            var text = value.TryGetValue<string>(out var stringValue)
                ? stringValue
                : value.ToString();
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            parameters.Add(new JsonObject
            {
                ["name"] = "continuation." + property.Key,
                ["value"] = text
            });
        }
        return parameters;
    }

    private static string BuildMovePlanRequest(LiveTrainingOptions options, string stateHash)
    {
        if (options.PlanStepKind == "move_to_tile" && (!options.TargetTileX.HasValue || !options.TargetTileY.HasValue))
        {
            throw new InvalidOperationException("move_to_tile plan output requires --target-tile-x and --target-tile-y.");
        }
        if (options.PlanStepKind == "face_direction" && !options.Direction.HasValue)
        {
            throw new InvalidOperationException("face_direction plan output requires --direction.");
        }
        if (options.PlanStepKind == "wait_ticks" && !options.WaitTicks.HasValue)
        {
            throw new InvalidOperationException("wait_ticks plan output requires --wait-ticks.");
        }

        return JsonSerializer.Serialize(new
        {
            schema_version = "small_model_plan.v1",
            plan_id = "plan.live." + Guid.NewGuid().ToString("N"),
            source_model = "local-plan-smoke.v1",
            state_hash = stateHash,
            goal_id = "goal.autonomous.singleplayer",
            execution_mode = options.TargetExecutionMode,
            actor = options.TargetActor,
            plan_type = "mechanical_plan",
            steps = new[]
            {
                new
                {
                    step_id = "plan.step." + options.PlanStepKind + ".1",
                    kind = options.PlanStepKind,
                    target_location = "current_location",
                    target_tile_x = options.TargetTileX,
                    target_tile_y = options.TargetTileY,
                    direction = options.Direction,
                    wait_ticks = options.WaitTicks,
                    estimated_minutes = 1,
                    preconditions = new[] { "world_ready", options.PlanStepKind + "_parameters_specified" },
                    expected_effects = new[] { options.PlanStepKind + "_applied_or_blocked" },
                    safety_constraints = new[] { "validated_executor_primitive", "no_direct_state_cheat" },
                    failure_policy = new[] { "stop_execution", "record_executor_calibration", "request_replan" }
                }
            }
        }, JsonOptions);
    }
}
