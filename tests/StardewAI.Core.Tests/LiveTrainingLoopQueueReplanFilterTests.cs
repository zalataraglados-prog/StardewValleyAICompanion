using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class LiveTrainingLoopQueueReplanFilterTests
{
    [Fact]
    public void UnreachableQueueTailDefersOnlyThatFarmTargetAcrossOtherSuccesses()
    {
        var suppressed = new List<JsonObject>();
        var failed = JsonNode.Parse("""
            {"status":"blocked","primitive_verification_status":"blocked",
             "source_planning_option_id":"farm.care_for_pets",
             "effective_selected_candidate_id":"fill-pet-bowl:Farm:53,7","block_reasons":["unreachable_target"]}
            """)!.AsObject();
        var other = new JsonObject { ["status"] = "applied", ["primitive_verification_status"] = "verified" };
        var execution = new JsonObject { ["step_results"] = new JsonArray(other, failed) };
        var ranked = JsonNode.Parse("""
            [{"option_id":"farm.care_for_pets","candidate_id":"fill-pet-bowl:Farm:53,7"},
             {"option_id":"farm.care_for_pets","candidate_id":"fill-pet-bowl:Farm:54,7"},
             {"option_id":"farm.care_for_pets","candidate_id":"pet-daily-interaction:test"},
             {"option_id":"other","candidate_id":"fill-pet-bowl:Farm:53,7"}]
            """)!.AsArray();
        Assert.True(QueueReplanFilter.DeferUnreachableFarmTarget(suppressed, execution, 1050));
        Assert.False(QueueReplanFilter.DeferUnreachableFarmTarget(suppressed, other, 1100));
        QueueReplanFilter.ExpireFarmDeferrals(suppressed, 1110);
        var available = QueueReplanFilter.FilterSuppressedContinuations(ranked, suppressed);
        Assert.Equal(3, available.Count);
        Assert.Equal("fill-pet-bowl:Farm:54,7", available[0]!["candidate_id"]!.GetValue<string>());
        QueueReplanFilter.ExpireFarmDeferrals(suppressed, 1120);
        Assert.Equal(4, QueueReplanFilter.FilterSuppressedContinuations(ranked, suppressed).Count);
        failed["source_planning_option_id"] = "recovery.stabilize_day";
        Assert.False(QueueReplanFilter.DeferUnreachableFarmTarget(suppressed, failed, 1120));
        failed["source_planning_option_id"] = "farm.care_for_pets";
        failed["block_reasons"] = new JsonArray("stale_snapshot");
        Assert.False(QueueReplanFilter.DeferUnreachableFarmTarget(suppressed, failed, 1120));
        Assert.Empty(suppressed);
    }

    [Theory]
    [InlineData(18, "social:talk:Caroline", true, true)]
    [InlineData(31, "social:talk:Caroline", true, false)]
    [InlineData(18, "social:talk:Pierre", true, false)]
    [InlineData(18, "social:talk:Caroline", false, false)]
    public void LocalSocialApproachRebindsOnlyTheSameTalkWhenItsNativePositionChanges(
        int liveX, string nextCandidate, bool instanceLoaded, bool rebind)
    {
        JsonObject Parameter(string name, string value) => new() { ["name"] = name, ["value"] = value };
        var approach = new JsonObject { ["option_id"] = "executor.move_to_tile" };
        var talk = new JsonObject
        {
            ["option_id"] = "executor.social_interact",
            ["normalized_command"] = new JsonObject
            {
                ["parameters"] = new JsonArray(
                    Parameter("npc_name", "Caroline"),
                    Parameter("target_location", "SeedShop"),
                    Parameter("social_action_kind", "talk"),
                    Parameter("npc_tile_x", "31"), Parameter("npc_tile_y", "12"))
            }
        };
        QueueReplanFilter.StampSelectedQueueIdentity(approach, "social:talk:Caroline", 0);
        QueueReplanFilter.StampSelectedQueueIdentity(talk, nextCandidate, 0);
        var snapshot = JsonNode.Parse($$"""
            { "state": { "player": { "location_id": { "value": "SeedShop" } },
              "npcs": { "social_interaction": { "value": [
                { "name": "Caroline", "location_id": "SeedShop", "tile_x": {{liveX}}, "tile_y": 12,
                  "current_instance_loaded": {{(instanceLoaded ? "true" : "false")}} }
              ] } } } }
            """)!.AsObject();

        var result = QueueReplanFilter.NeedsMovedNpcApproachRebind(approach, talk, snapshot);

        Assert.Equal(rebind, result);
    }

    [Fact]
    public void ResolvedGoalCompilesOnlyExactBoundCandidates()
    {
        var candidates = new JsonArray
        {
            Candidate("unrelated", "economy.buy_supplies"),
            Candidate("bound-b", "social.talk_npc"),
            Candidate("bound-a", "social.talk_npc")
        };
        var resolution = new JsonObject
        {
            ["status"] = "resolved",
            ["bound_candidate_ids"] = new JsonArray("bound-a", "bound-b")
        };

        var filtered = QueueReplanFilter
            .FilterGoalResolutionBoundCandidates(candidates, resolution);

        Assert.Equal(
            new[] { "bound-b", "bound-a" },
            filtered.Select(node =>
                node!["candidate_id"]!.GetValue<string>()));
        Assert.Equal(3, candidates.Count);
    }

    [Fact]
    public void UnresolvedGoalPreservesEveryRankedCandidate()
    {
        var candidates = new JsonArray
        {
            Candidate("first", "economy.buy_supplies"),
            Candidate("second", "social.talk_npc")
        };
        var resolution = new JsonObject
        {
            ["status"] = "no_actionable_direction",
            ["bound_candidate_ids"] = new JsonArray()
        };

        var filtered = QueueReplanFilter
            .FilterGoalResolutionBoundCandidates(candidates, resolution);

        Assert.Equal(2, filtered.Count);
        Assert.NotSame(candidates[0], filtered[0]);
    }

    [Fact]
    public void ResolvedGoalWithoutBoundIdsFailsClosed()
    {
        var filtered = QueueReplanFilter
            .FilterGoalResolutionBoundCandidates(
                new JsonArray(Candidate("unrelated", "economy.buy_supplies")),
                new JsonObject
                {
                    ["status"] = "resolved",
                    ["bound_candidate_ids"] = new JsonArray()
                });

        Assert.Empty(filtered);
    }

    [Fact]
    public void PlanningHandoffFailsClosedInsteadOfCompilingBroadCandidates()
    {
        var candidates = new JsonArray
        {
            Candidate("unrelated", "social.talk_npc")
        };

        var filtered = QueueReplanFilter
            .FilterGoalResolutionBoundCandidates(
                candidates,
                new JsonObject
                {
                    ["status"] = "planning_handoff_required",
                    ["planning_handoff"] = new JsonObject
                    {
                        ["handoff_kind"] = "crop_production_teacher"
                    }
                });

        Assert.Empty(filtered);
        Assert.Single(candidates);
    }

    [Fact]
    public void ExclusiveRecoveryBypassesPlanningHandoffBinding()
    {
        var candidates = new JsonArray
        {
            Candidate("recovery:native_save_boundary", "recovery.stabilize_day")
        };

        var filtered = QueueReplanFilter
            .FilterGoalResolutionBoundCandidates(
                candidates,
                new JsonObject
                {
                    ["status"] = "planning_handoff_required",
                    ["planning_handoff"] = new JsonObject
                    {
                        ["handoff_kind"] = "crop_production_teacher"
                    }
                },
                exclusiveRecovery: true);

        var selected = Assert.Single(filtered)!.AsObject();
        Assert.Equal(
            "recovery:native_save_boundary",
            selected["candidate_id"]!.GetValue<string>());
        Assert.Single(candidates);
        Assert.NotSame(candidates[0], selected);
    }

    [Fact]
    public void PriorityStoryEventInterruptIgnoresStrategicBindingButAdmitsOnlyStoryAdvance()
    {
        var candidates = new JsonArray
        {
            Candidate(
                "story-event:739330:advance_story_event_automatic:continue",
                "story.advance_event"),
            Candidate("unrelated", "economy.buy_supplies")
        };

        var filtered = QueueReplanFilter
            .FilterPriorityStoryEventInterruptCandidates(candidates);

        var selected = Assert.Single(filtered)!.AsObject();
        Assert.Equal(
            "story-event:739330:advance_story_event_automatic:continue",
            selected["candidate_id"]!.GetValue<string>());
        Assert.Equal("story.advance_event", selected["option_id"]!.GetValue<string>());
        Assert.Equal(2, candidates.Count);
        Assert.NotSame(candidates[0], selected);
    }

    [Theory]
    [InlineData(9, 6, 3)]
    [InlineData(4, 4, 0)]
    [InlineData(2, 5, 0)]
    public void RemainingQueueItemCountReportsOnlyUnattemptedItems(
        int queueItemCount,
        int attemptedCount,
        int expected)
    {
        Assert.Equal(
            expected,
            QueueReplanFilter.RemainingQueueItemCount(queueItemCount, attemptedCount));
    }

    [Fact]
    public void MechanicalContinuationNeverInvokesOrReplacesThePolicyDecision()
    {
        var runtimeSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.RuntimeExecution.cs"));
        var queueBuildingSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.QueueBuilding.cs"));

        Assert.Contains("BuildQueueFromSelectedCandidateAsync(", runtimeSource, StringComparison.Ordinal);
        Assert.Contains("BuildPriorityStoryEventQueueAsync(", runtimeSource, StringComparison.Ordinal);
        Assert.Contains(
            "priorityStoryEventInterrupt: true",
            queueBuildingSource,
            StringComparison.Ordinal);
        Assert.Contains("runtime_priority_interrupt", runtimeSource, StringComparison.Ordinal);
        Assert.Contains(
            "priority_interrupt_released_interrupted_semantic_key",
            runtimeSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "attemptedSemanticKeys.Remove(itemSemanticKey)",
            runtimeSource,
            StringComparison.Ordinal);
        Assert.Contains("selected_queue_lock_preserved", runtimeSource, StringComparison.Ordinal);
        Assert.Contains("SelectedQueueDecisionLease.Load(", runtimeSource, StringComparison.Ordinal);
        Assert.Contains("StampSelectedQueueIdentity(", runtimeSource, StringComparison.Ordinal);
        Assert.Contains(
            "activeObjectiveContinuation is not null ||",
            runtimeSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectedQueueContinuationBoundaryRejectedExecution(",
            runtimeSource,
            StringComparison.Ordinal);
        Assert.DoesNotContain("BuildQueueFromDailyPlanAsync(", runtimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("effectiveDecisionArtifacts.Replace(", runtimeSource, StringComparison.Ordinal);
        Assert.Contains("/api/v1/planner/options/availability", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains("policy_model_invoked\"] = false", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains("no_policy_rerank", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains("new[] { \"story.advance_event\" }", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains("candidateKindOverride: string.Empty", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains("candidateIdOverride: string.Empty", queueBuildingSource, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "selected queue continuation must use deterministic continuation compilation",
            queueBuildingSource,
            StringComparison.Ordinal);

        var mainSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.cs"));
        Assert.Contains("hasDecisionLease", mainSource, StringComparison.Ordinal);
        Assert.Contains("resumedSelectedQueueDecision", mainSource, StringComparison.Ordinal);
        Assert.Contains(
            "suppressedObjectiveContinuations:",
            mainSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "activeObjectiveContinuation:",
            mainSource,
            StringComparison.Ordinal);
    }

    [Fact]
    public void MainLoopExecutesPendingSubsetOnlyWhenContinueFlagIsEnabled()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.cs"));

        Assert.Contains("options.ContinueAfterBlockedQueueItems", source, StringComparison.Ordinal);
        Assert.Contains("ExecutableQueueItems(queue).Length", source, StringComparison.Ordinal);
        Assert.Contains("executing_pending_subset", source, StringComparison.Ordinal);
        Assert.Contains("executableSubsetCount == 0", source, StringComparison.Ordinal);

        var inspection = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.QueueInspection.cs"));
        Assert.Contains(".TakeWhile(item => item is not null && IsExecutableQueueItem(item))", inspection, StringComparison.Ordinal);
        Assert.DoesNotContain(".Where(item => item is not null && IsExecutableQueueItem(item))", inspection, StringComparison.Ordinal);
        Assert.Contains("\"clock\"", inspection, StringComparison.Ordinal);
        Assert.Contains("ReadExecutionSnapshotAsync", inspection, StringComparison.Ordinal);
        Assert.Contains("options.ExecutionSnapshotProfile", inspection, StringComparison.Ordinal);
        Assert.Contains("forceRefresh: false", inspection, StringComparison.Ordinal);
        Assert.Contains("product_after_snapshot_cache_match", inspection, StringComparison.Ordinal);
        Assert.Contains("product_after_state_hash", inspection, StringComparison.Ordinal);
        Assert.Contains("product_after_game_tick", inspection, StringComparison.Ordinal);

        var jsonHttp = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.JsonHttp.cs"));
        Assert.Contains("SnapshotUrlForProfile", jsonHttp, StringComparison.Ordinal);
        Assert.Contains("query.Add(\"fresh=1\")", jsonHttp, StringComparison.Ordinal);
        Assert.Contains("expected_state_hash=", jsonHttp, StringComparison.Ordinal);
        Assert.Contains("expected_game_tick=", jsonHttp, StringComparison.Ordinal);

        var bridge = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "ModEntry.cs"));
        Assert.Contains("TryReadExpectedSnapshotCacheIdentity", bridge, StringComparison.Ordinal);
        Assert.Contains("SnapshotMatchesExpectedCacheIdentity", bridge, StringComparison.Ordinal);
        Assert.Contains("forceRefresh = true", bridge, StringComparison.Ordinal);
    }

    [Fact]
    public void MainLoopReleasesUnavailableContinuationBeforeNoProgressBackoff()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.cs"));
        var queueBuildingSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.QueueBuilding.cs"));
        var policyTrajectorySource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.PolicyTrajectory.cs"));
        var runtimeExecutionSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.RuntimeExecution.cs"));
        var connectorRuntimeSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.cs"));

        Assert.Contains("ShouldReleaseUnavailableContinuation", source, StringComparison.Ordinal);
        Assert.Contains("continuation_released", source, StringComparison.Ordinal);
        Assert.Contains("activeObjectiveContinuation = null", source, StringComparison.Ordinal);
        Assert.Contains("noProgressBackoff.Reset()", source, StringComparison.Ordinal);
        Assert.Contains("suppressedObjectiveContinuations", source, StringComparison.Ordinal);
        Assert.Contains("objective_suppression_reset", source, StringComparison.Ordinal);
        Assert.Contains("completed_objective_continuations", source, StringComparison.Ordinal);
        Assert.Contains("AddSuppressedContinuation", source, StringComparison.Ordinal);
        Assert.Contains("completed_objective_continuations", runtimeExecutionSource, StringComparison.Ordinal);
        Assert.Contains("AddSuppressedContinuation", runtimeExecutionSource, StringComparison.Ordinal);
        Assert.Contains("FilterSuppressedContinuations", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains(
            "FilterGoalResolutionBoundCandidates",
            queueBuildingSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "exclusiveRecovery);",
            queueBuildingSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "exclusive_recovery_preempts_strategic_goal_binding",
            queueBuildingSource,
            StringComparison.Ordinal);
        Assert.Contains("ContinuationRequestParameters(effectiveContinuation)", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains("\"continuation.\" + property.Key", queueBuildingSource, StringComparison.Ordinal);
        Assert.Contains("IsTrainingVerifiedExecution(execution)", source, StringComparison.Ordinal);
        var failure = source.Split("if (!primitiveVerified)", StringSplitOptions.None)[1]
            .Split("unverifiedExecutionBackoff.ObserveUnverifiedExecution", StringSplitOptions.None)[0];
        Assert.Contains("execution[\"selected_queue_redecision_required\"]?.GetValue<bool>() == true", failure);
        Assert.Contains("ReleaseDecisionLease();", failure);
        Assert.Contains("IsTrainingVerifiedExecution(step)", policyTrajectorySource, StringComparison.Ordinal);
        Assert.Contains("policyAppend.AppendedCount == 0 &&", source, StringComparison.Ordinal);
        Assert.Contains("horizonObservations == 0", source, StringComparison.Ordinal);
        Assert.Contains("connector_native_arrival_tile_adjusted", connectorRuntimeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("reasons.Add(\"connector_unexpected_arrival_tile\")", connectorRuntimeSource, StringComparison.Ordinal);
    }

    [Fact]
    public void StageOneCollectionPreservesContinuationAcrossConnectorReplans()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.cs"));
        var teacherSource = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.LiveTrainingLoop",
            "Program.StageOneCollectionTeacher.cs"));
        var queueBuildingSource = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.LiveTrainingLoop",
            "Program.QueueBuilding.cs"));

        Assert.Contains(
            "activeObjectiveContinuation:",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "QueueReplanFilter.FilterRankedCandidates",
            teacherSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "ShouldReleaseUnavailableContinuation",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "continuationFilterActive",
            queueBuildingSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "typed_objective_identity_match;fail_closed_no_objective_switch",
            teacherSource,
            StringComparison.Ordinal);
        var recoverySelection = teacherSource.IndexOf(
            "StageOneInventoryCapacityRecovery.TrySelect",
            StringComparison.Ordinal);
        var continuationFilter = teacherSource.IndexOf(
            "QueueReplanFilter.FilterRankedCandidates",
            StringComparison.Ordinal);
        Assert.True(recoverySelection >= 0);
        Assert.True(continuationFilter >= 0);
        Assert.True(recoverySelection < continuationFilter);
        Assert.Contains(
            "objective_safe_inventory_capacity_recovery_preempts_filter;",
            teacherSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "continuation_preserved",
            teacherSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "deferredObjectiveContinuationForCapacityRecovery",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "capacityRecoveryControlActive",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "leasedDecisionIsInventoryCapacityRecovery",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "selectedQueueDecisionLeaseContinues",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "crop_teacher_harvest_inventory_capacity_recovery",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "? new List<JsonObject>()",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "inventory_capacity_recovery_objective_restored",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ContinuationLeaseReleasesOnlyWhenActiveFilterHasNoCandidate()
    {
        var continuation = new JsonObject
        {
            ["option_id"] = "economy.buy_supplies"
        };
        var unavailable = new JsonObject
        {
            ["objective_continuation_filter"] = new JsonObject
            {
                ["active"] = true,
                ["selected_candidate_count"] = 0
            }
        };
        var available = new JsonObject
        {
            ["objective_continuation_filter"] = new JsonObject
            {
                ["active"] = true,
                ["selected_candidate_count"] = 1
            }
        };

        Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(continuation, unavailable));
        Assert.False(QueueReplanFilter.ShouldReleaseUnavailableContinuation(continuation, available));
        Assert.False(QueueReplanFilter.ShouldReleaseUnavailableContinuation(null, unavailable));
        Assert.False(QueueReplanFilter.ShouldReleaseUnavailableContinuation(continuation, new JsonObject()));
    }

    [Fact]
    public void MasterAnglerUnavailableSourceRelaxesOnceBeforeDaySuppression()
    {
        var continuation = new JsonObject
        {
            ["kind"] = "master_angler",
            ["option_id"] = "fishing.catch_fish",
            ["master_angler_target_qualified_item_id"] = "(O)136",
            ["master_angler_target_location"] = "Backwoods",
            ["master_angler_source_kind"] = "location_rule",
            ["master_angler_source_key"] = "Backwoods:0",
            ["master_angler_effective_start_time"] = "830"
        };
        var unavailable = new JsonObject
        {
            ["objective_continuation_filter"] = new JsonObject
            {
                ["active"] = true,
                ["selected_candidate_count"] = 0
            }
        };

        var relaxed = QueueReplanFilter
            .RelaxUnavailableMasterAnglerSourceVariant(
                continuation,
                unavailable);

        Assert.NotNull(relaxed);
        Assert.Equal(
            "(O)136",
            relaxed!["master_angler_target_qualified_item_id"]!
                .GetValue<string>());
        Assert.Null(relaxed["master_angler_target_location"]);
        Assert.Null(relaxed["master_angler_source_kind"]);
        Assert.Null(relaxed["master_angler_source_key"]);
        Assert.Null(relaxed["master_angler_effective_start_time"]);
        Assert.False(QueueReplanFilter.ShouldReleaseUnavailableContinuation(
            continuation,
            unavailable));
        Assert.Null(QueueReplanFilter
            .RelaxUnavailableMasterAnglerSourceVariant(
                relaxed,
                unavailable));
        Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(
            relaxed,
            unavailable));

        var selected = QueueReplanFilter.FilterRankedCandidates(
            new JsonArray
            {
                MasterAnglerCandidate(
                    "(O)136",
                    "Mountain",
                    "Mountain:2",
                    "840"),
                MasterAnglerCandidate(
                    "(O)145",
                    "Mountain",
                    "Mountain:2",
                    "840")
            },
            relaxed);
        var equivalentSource = Assert.IsType<JsonObject>(
            Assert.Single(selected));
        Assert.Equal(
            "master-angler:(O)136:Mountain",
            equivalentSource["candidate_id"]!.GetValue<string>());
    }

    [Fact]
    public void AppliedEquivalentMasterAnglerSourceRebindsFullIdentity()
    {
        var unavailable = new JsonObject
        {
            ["objective_continuation_filter"] = new JsonObject
            {
                ["active"] = true,
                ["selected_candidate_count"] = 0
            }
        };
        var original = FullMasterAnglerContinuation(
            "Backwoods",
            "Backwoods:0",
            "830");
        var relaxed = QueueReplanFilter
            .RelaxUnavailableMasterAnglerSourceVariant(
                original,
                unavailable);
        Assert.NotNull(relaxed);

        var replacement = FullMasterAnglerContinuation(
            "Mountain",
            "Mountain:2",
            "840");
        var queueItem = QueueItem(
            "queue.master-angler.route",
            "executor.traverse_connector",
            "0",
            "0",
            string.Empty);
        var parameters = queueItem["normalized_command"]!["parameters"]!
            .AsArray();
        foreach (var property in replacement.Where(property =>
                     !string.Equals(
                         property.Key,
                         "kind",
                         StringComparison.Ordinal)))
        {
            parameters.Add(Parameter(
                "continuation." + property.Key,
                property.Value!.GetValue<string>()));
        }

        var rebound = QueueReplanFilter.RefreshAppliedObjectiveContinuation(
            queueItem,
            relaxed!);

        Assert.Equal(
            "Mountain",
            rebound["master_angler_target_location"]!.GetValue<string>());
        Assert.Equal(
            "Mountain:2",
            rebound["master_angler_source_key"]!.GetValue<string>());
        Assert.Equal(
            "840",
            rebound["master_angler_effective_start_time"]!.GetValue<string>());
    }

    [Fact]
    public void EmptySameIterationRefreshPreservesActiveContinuationLease()
    {
        var continuation = new JsonObject
        {
            ["option_id"] = "minigame.play_prairie_king"
        };

        Assert.True(QueueReplanFilter.ShouldResumeContinuationOnNextIteration(
            continuation,
            refreshedItemCount: 0));
        Assert.False(QueueReplanFilter.ShouldResumeContinuationOnNextIteration(
            continuation,
            refreshedItemCount: 1));
        Assert.False(QueueReplanFilter.ShouldResumeContinuationOnNextIteration(
            null,
            refreshedItemCount: 0));

        var runtimeSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.RuntimeExecution.cs"));
        Assert.Contains(
            "selected_queue_continuation_retry_next_iteration",
            runtimeSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "queueItems.Take(itemIndex + 1)",
            runtimeSource,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("executor.move_to_tile", "verified", "applied", true)]
    [InlineData("executor.play_prairie_king", "simulated_equivalent", "applied", true)]
    [InlineData("executor.play_junimo_kart", "simulated_equivalent", "applied", true)]
    [InlineData("executor.move_to_tile", "simulated_equivalent", "applied", false)]
    [InlineData("executor.play_prairie_king", "simulated_equivalent", "blocked", false)]
    [InlineData("executor.play_prairie_king", "unverified", "applied", false)]
    public void TrainingVerificationAllowsOnlyExplicitTimedEquivalentExecutors(
        string optionId,
        string verificationStatus,
        string executionStatus,
        bool expected)
    {
        var execution = new JsonObject
        {
            ["option_id"] = optionId,
            ["primitive_verification_status"] = verificationStatus,
            ["status"] = executionStatus
        };

        Assert.Equal(
            expected,
            QueueReplanFilter.IsTrainingVerifiedExecution(execution));
    }

    [Theory]
    [InlineData("blocked", true, true, false, true, true, false, true, false, "blocked_continue_after_fresh_after_snapshot")]
    [InlineData("blocked", true, true, false, false, true, false, false, true, "stale_after_snapshot")]
    [InlineData("applied", true, true, false, true, true, false, false, false, "continuable_execution")]
    [InlineData("applied", true, true, false, true, true, true, true, false, "continuable_execution_requires_fresh_snapshot_replan")]
    [InlineData("no_op", true, true, false, true, true, true, true, false, "continuable_execution_requires_fresh_snapshot_replan")]
    [InlineData("applied", true, true, false, false, true, true, false, true, "stale_after_snapshot")]
    [InlineData("applied", true, true, false, true, false, true, false, true, "max_queue_item_attempts_reached")]
    [InlineData("applied", true, false, false, true, true, true, false, false, "non_daily_plan_fresh_snapshot_replan_not_applicable")]
    [InlineData("blocked", false, true, false, true, true, false, false, true, "continue_after_blocked_disabled")]
    [InlineData("blocked", true, false, false, true, true, false, false, false, "non_daily_plan_continue_after_blocked")]
    [InlineData("blocked", true, true, true, true, true, false, false, false, "non_daily_plan_continue_after_blocked")]
    public void DecideAfterExecutionCoversBlockedFreshStaleAndSkipCases(
        string executionStatus,
        bool continueAfterBlocked,
        bool useDailyPlan,
        bool hasExecutorOverride,
        bool afterSnapshotFresh,
        bool canAttemptMoreItems,
        bool requiresFreshSnapshotReplan,
        bool shouldReplan,
        bool shouldStop,
        string reason)
    {
        var decision = QueueReplanFilter.DecideAfterExecution(
            executionStatus,
            continueAfterBlocked,
            useDailyPlan,
            hasExecutorOverride,
            afterSnapshotFresh,
            canAttemptMoreItems,
            requiresFreshSnapshotReplan);

        Assert.Equal(shouldReplan, decision.ShouldReplan);
        Assert.Equal(shouldStop, decision.ShouldStop);
        Assert.Equal(reason, decision.Reason);
    }

    [Fact]
    public void CompletedObjectiveContinuesToNextSelectedQueueCandidate()
    {
        var decision = QueueReplanFilter.DecideAfterExecution(
            "applied",
            continueAfterBlocked: true,
            useDailyPlan: true,
            hasExecutorOverride: false,
            afterSnapshotFresh: true,
            canAttemptMoreItems: true,
            requiresFreshSnapshotReplan: true,
            objectiveContinuationCompleted: true);

        Assert.False(decision.ShouldReplan);
        Assert.False(decision.ShouldStop);
        Assert.False(decision.ShouldFilterRegeneratedQueue);
        Assert.Equal(
            "selected_queue_candidate_completed_continue_in_order",
            decision.Reason);

        var runtimeSource = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.LiveTrainingLoop", "Program.RuntimeExecution.cs"));
        Assert.Contains(
            "objectiveContinuationCompleted: completedContinuationThisStep,",
            runtimeSource,
            StringComparison.Ordinal);
        Assert.Contains("hasPendingCounterSale: counterSale is not null", runtimeSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("applied", true, true, true, false)]
    [InlineData("applied", false, true, false, true)]
    [InlineData("applied", true, false, false, true)]
    [InlineData("no_op", true, true, false, false)]
    public void OnlyAppliedSaleWithFreshStateAndBudgetCanRebindAtCounter(
        string status, bool fresh, bool room, bool replan, bool stop)
    {
        var result = QueueReplanFilter.DecideAfterExecution(status,
            continueAfterBlocked: true, useDailyPlan: true, hasExecutorOverride: false,
            afterSnapshotFresh: fresh, canAttemptMoreItems: room, requiresFreshSnapshotReplan: false,
            objectiveContinuationCompleted: true, hasPendingCounterSale: true);
        Assert.Equal(replan, result.ShouldReplan);
        Assert.Equal(stop, result.ShouldStop);
    }

    [Theory]
    [InlineData("applied", true)]
    [InlineData("no_op", true)]
    [InlineData("blocked", false)]
    [InlineData("rejected", false)]
    public void OnlyContinuableTerminalStepCompletesSelectedCandidate(
        string status,
        bool expected)
    {
        Assert.Equal(
            expected,
            QueueReplanFilter.CompletesSelectedQueueCandidate(
                status,
                activeObjectiveContinuation: null,
                selectedCandidateId: "candidate.first",
                nextCandidateId: "candidate.second"));
    }

    [Fact]
    public void SelectedCandidateCompletionWaitsForSameCandidateCleanup()
    {
        Assert.False(QueueReplanFilter.CompletesSelectedQueueCandidate(
            "applied",
            activeObjectiveContinuation: null,
            selectedCandidateId: "candidate.first",
            nextCandidateId: "candidate.first"));
    }

    [Fact]
    public void CompletedVerifiedCandidateSurvivesLaterQueueInvalidation()
    {
        var completed = new JsonObject
        {
            ["status"] = "applied",
            ["primitive_verification_status"] = "verified",
            ["after_snapshot_fresh"] = true,
            ["selected_queue_candidate_completed"] = true,
            ["effective_selected_candidate_id"] = "candidate.first"
        };
        var invalidated = new JsonObject
        {
            ["status"] = "blocked",
            ["primitive_verification_status"] = "blocked",
            ["after_snapshot_fresh"] = true,
            ["selected_queue_candidate_completed"] = false,
            ["effective_selected_candidate_id"] = "candidate.second"
        };
        var aggregate = new JsonObject
        {
            ["step_results"] = new JsonArray(completed, invalidated)
        };

        Assert.Same(
            completed,
            QueueReplanFilter.LastTrainingVerifiedCompletedSelectedCandidateStep(
                aggregate));
    }

    [Fact]
    public void FreshSnapshotReplanSignalAcceptsCompilerAndExpectedEffectForms()
    {
        var direct = QueueItem("queue.replan.direct", "executor.traverse_connector", "1", "2", string.Empty);
        direct["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("fresh_snapshot_replan_required", "true"));
        var compiler = QueueItem("queue.replan.compiler", "executor.traverse_connector", "1", "2", string.Empty);
        compiler["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("compiler_context.fresh_snapshot_replan_required", "true"));
        var expectedEffect = QueueItem("queue.replan.effect", "executor.interact", "1", "2", string.Empty);
        expectedEffect["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("expected_effect", "menu_open=true;fresh_snapshot_replan_required=true"));
        var ordinary = QueueItem("queue.replan.ordinary", "executor.move_to_tile", "1", "2", string.Empty);

        Assert.True(QueueReplanFilter.RequiresFreshSnapshotReplan(direct));
        Assert.True(QueueReplanFilter.RequiresFreshSnapshotReplan(compiler));
        Assert.True(QueueReplanFilter.RequiresFreshSnapshotReplan(expectedEffect));
        Assert.False(QueueReplanFilter.RequiresFreshSnapshotReplan(ordinary));
    }

    [Fact]
    public void MailContinuationSurvivesRouteAndCompletesOnlyAtExactNativeLetterTerminal()
    {
        var route = QueueItem(
            "queue.mail.route",
            "executor.traverse_connector",
            "3",
            "4",
            string.Empty);
        var routeParameters = route["normalized_command"]!["parameters"]!.AsArray();
        routeParameters.Add(Parameter("continuation.option_id", "mail.process_letter"));
        routeParameters.Add(Parameter("continuation.mail_id", "spring_18"));
        routeParameters.Add(Parameter("continuation.mail_data_sha256", "mail-hash"));
        routeParameters.Add(Parameter("continuation.target_location", "Farm"));
        routeParameters.Add(Parameter("fresh_snapshot_replan_required", "true"));

        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("mail", continuation!["kind"]!.GetValue<string>());
        Assert.Equal("spring_18", continuation["mail_id"]!.GetValue<string>());
        Assert.True(QueueReplanFilter.RequiresFreshSnapshotReplan(route));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            route,
            continuation,
            "applied"));

        var exact = MailCandidate("mailbox_approach", "spring_18");
        var other = MailCandidate("mailbox_approach", "spring_19");
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(
            new JsonArray { exact, other },
            continuation));
        Assert.Equal("spring_18", selected!["parameters"]![0]!["value"]!.GetValue<string>());

        var unsuppressed = QueueReplanFilter.FilterSuppressedContinuations(
            new JsonArray
            {
                MailCandidate("mailbox_approach", "spring_18"),
                MailCandidate("mailbox_approach", "spring_19")
            },
            new[] { continuation });
        var remaining = Assert.Single(unsuppressed);
        Assert.Equal("spring_19", remaining!["parameters"]![0]!["value"]!.GetValue<string>());

        var interact = QueueItem("queue.mail.open", "executor.interact", "68", "15", string.Empty);
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            interact,
            continuation,
            "applied"));

        var terminal = QueueItem("queue.mail.close", "executor.close_menu", "0", "0", string.Empty);
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("target_runtime_type", "LetterViewerMenu"));
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("mail_menu_identity_sha256", "menu-hash"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            terminal,
            continuation,
            "applied"));
        terminal["normalized_command"]!["parameters"]!.AsArray()
            .Single(node => node!["name"]!.GetValue<string>() == "target_runtime_type")!["value"] = "ShopMenu";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            terminal,
            continuation,
            "applied"));
    }

    [Fact]
    public void RecompiledShopQuestionCannotOutliveItsFilteredInteraction()
    {
        var interact = QueueItem("open", "executor.interact", "8", "19", "");
        var response = QueueItem("answer", "executor.choose_dialogue_response", "8", "19", "");
        var other = QueueItem("other", "executor.choose_dialogue_response", "3", "5", "");
        QueueReplanFilter.StampSelectedQueueIdentity(interact, "shop", 0);
        QueueReplanFilter.StampSelectedQueueIdentity(response, "shop", 0);
        QueueReplanFilter.StampSelectedQueueIdentity(other, "other", 1);
        var attempted = new HashSet<string> { QueueReplanFilter.SemanticQueueItemKey(interact) };
        var filtered = QueueReplanFilter.FilterContinuation([interact, response, other], attempted, attempted);
        Assert.Same(other, Assert.Single(filtered));
        Assert.Empty(QueueReplanFilter.FilterContinuation([interact, response], attempted, new HashSet<string>()));
        Assert.Equal(2, QueueReplanFilter.FilterContinuation([interact, response], new HashSet<string>(), new HashSet<string>()).Length);
    }

    [Fact]
    public void FailedApproachCannotUnlockCounterButSuccessfulApproachCan()
    {
        var move = QueueItem("move", "executor.move_to_tile", "8", "20", "");
        var open = QueueItem("open", "executor.interact", "8", "19", "");
        var answer = QueueItem("answer", "executor.choose_dialogue_response", "8", "19", "");
        var other = QueueItem("other", "executor.move_to_tile", "5", "1", "");
        foreach (var item in new[] { move, open, answer })
            QueueReplanFilter.StampSelectedQueueIdentity(item, "shop", 0);
        QueueReplanFilter.StampSelectedQueueIdentity(other, "independent", 1);
        var attempted = new HashSet<string> { QueueReplanFilter.SemanticQueueItemKey(move) };
        var queue = new[] { move, open, answer, other };
        Assert.Same(other, Assert.Single(QueueReplanFilter.FilterContinuation(queue, attempted, attempted)));
        Assert.Equal([open, answer, other], QueueReplanFilter.FilterContinuation(queue, attempted, new HashSet<string>()));
        Assert.Equal([open, answer], QueueReplanFilter.FilterContinuation([open, answer], attempted, attempted));
    }

    [Fact]
    public void FilterUnattemptedUsesStableSemanticIdentityInsteadOfQueueItemId()
    {
        var blockedOriginal = QueueItem("queue_item.original.blocked", "executor.collect_machine_output", "64", "15", "(O)388");
        var completedOriginal = QueueItem("queue_item.original.completed", "executor.load_machine_input", "65", "15", "(O)262");
        var regeneratedBlocked = QueueItem("queue_item.regenerated.blocked", "executor.collect_machine_output", "64", "15", "(O)388");
        var regeneratedCompleted = QueueItem("queue_item.regenerated.completed", "executor.load_machine_input", "65", "15", "(O)262");
        var differentValidRemaining = QueueItem("queue_item.regenerated.remaining", "executor.load_machine_input", "66", "15", "(O)262");
        var attempted = new HashSet<string>(StringComparer.Ordinal)
        {
            QueueReplanFilter.SemanticQueueItemKey(blockedOriginal),
            QueueReplanFilter.SemanticQueueItemKey(completedOriginal)
        };

        var filtered = QueueReplanFilter.FilterUnattempted(
            new[] { regeneratedBlocked, regeneratedCompleted, differentValidRemaining },
            attempted);

        var remaining = Assert.Single(filtered);
        Assert.Equal("queue_item.regenerated.remaining", remaining["queue_item_id"]!.GetValue<string>());
        Assert.DoesNotContain(filtered, item => item["queue_item_id"]!.GetValue<string>() == "queue_item.regenerated.blocked");
        Assert.DoesNotContain(filtered, item => item["queue_item_id"]!.GetValue<string>() == "queue_item.regenerated.completed");
    }

    [Fact]
    public void FilterUnattemptedIgnoresRecomputedBudgetMetadata()
    {
        var original = QueueItem("queue.original", "executor.clear_obstacle", "62", "21", string.Empty);
        original["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("budget.remaining_minutes_before", "859"));
        var regenerated = QueueItem("queue.regenerated", "executor.clear_obstacle", "62", "21", string.Empty);
        regenerated["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("budget.remaining_minutes_before", "857"));
        var attempted = new HashSet<string>(StringComparer.Ordinal)
        {
            QueueReplanFilter.SemanticQueueItemKey(original)
        };

        var filtered = QueueReplanFilter.FilterUnattempted(new[] { regenerated }, attempted);

        Assert.Empty(filtered);
    }

    [Fact]
    public void ContinuationFilterKeepsSameNpcAndRejectsObjectiveSwitch()
    {
        var continuation = new JsonObject
        {
            ["option_id"] = "social.talk_npc",
            ["npc_name"] = "Abigail",
            ["target_location"] = "SeedShop",
            ["slot_index"] = string.Empty,
            ["qualified_item_id"] = string.Empty
        };
        var candidates = new JsonArray
        {
            SocialCandidate("social.talk_npc", "Leah", false),
            SocialCandidate("social.talk_npc", "Abigail", true),
            SocialCandidate("social.gift_npc", "Abigail", false)
        };

        var filtered = QueueReplanFilter.FilterRankedCandidates(candidates, continuation);

        var selectedNode = Assert.Single(filtered);
        Assert.NotNull(selectedNode);
        var selected = selectedNode!.AsObject();
        var parameters = Assert.IsType<JsonArray>(selected["parameters"]);
        var parameter = Assert.IsType<JsonObject>(Assert.Single(parameters));
        Assert.Equal("Abigail", parameter["value"]!.GetValue<string>());
    }

    [Fact]
    public void ExplicitCalibrationKindFilterKeepsOnlyRequestedSlice()
    {
        var candidates = new JsonArray
        {
            MachineCandidate(
                "collect_machine_output_tile",
                "Farm",
                5,
                5),
            MachineCandidate(
                "relocate_machine_item",
                "Farm",
                15,
                5)
        };

        var filtered = QueueReplanFilter.FilterCandidateKind(
            candidates,
            "relocate_machine_item");

        var selected = Assert.Single(filtered);
        Assert.Equal(
            "relocate_machine_item",
            selected!["kind"]!.GetValue<string>());
        Assert.Equal(2, candidates.Count);
    }

    [Fact]
    public void AppliedWaitCarriesContinuationAndAppliedMatchingInteractionCompletesIt()
    {
        var wait = QueueItem("queue.wait", "executor.wait_ticks", "0", "0", string.Empty);
        wait["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.option_id", "social.talk_npc"));
        wait["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.npc_name", "Abigail"));
        wait["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.target_location", "SeedShop"));
        wait["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.retry_count", "1"));
        wait["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.retry_game_time", "900"));
        var continuation = QueueReplanFilter.ReadSocialContinuation(wait);

        Assert.NotNull(continuation);
        Assert.Equal("Abigail", continuation!["npc_name"]!.GetValue<string>());
        Assert.Equal("1", continuation["retry_count"]!.GetValue<string>());
        Assert.Equal("900", continuation["retry_game_time"]!.GetValue<string>());

        var prior = new JsonObject
        {
            ["kind"] = "social",
            ["option_id"] = "social.talk_npc",
            ["npc_name"] = "Abigail",
            ["target_location"] = "SeedShop"
        };
        var refreshed = QueueReplanFilter.RefreshAppliedObjectiveContinuation(
            wait,
            prior);
        Assert.Equal("1", refreshed["retry_count"]!.GetValue<string>());
        Assert.Equal("900", refreshed["retry_game_time"]!.GetValue<string>());

        var interact = QueueItem("queue.social", "executor.social_interact", "10", "10", string.Empty);
        interact["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("npc_name", "Abigail"));
        interact["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("social_action_kind", "talk"));
        Assert.True(QueueReplanFilter.CompletesSocialContinuation(interact, continuation, "applied"));
        Assert.False(QueueReplanFilter.CompletesSocialContinuation(interact, continuation, "blocked"));
    }

    [Fact]
    public void PartnershipContinuationKeepsIrreversibleActionKindBound()
    {
        var route = QueueItem("queue.partnership.route", "executor.traverse_connector", "2", "3", string.Empty);
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.option_id", "social.advance_partnership"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.npc_name", "Abigail"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.target_location", "SeedShop"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.slot_index", "0"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.qualified_item_id", "(O)460"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.partnership_action_kind", "propose_marriage"));
        var continuation = QueueReplanFilter.ReadSocialContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("propose_marriage", continuation!["partnership_action_kind"]!.GetValue<string>());

        var wrong = QueueItem("queue.partnership.wrong", "executor.social_interact", "10", "10", "(O)460");
        wrong["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("npc_name", "Abigail"));
        wrong["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("social_action_kind", "bouquet"));
        Assert.False(QueueReplanFilter.CompletesSocialContinuation(wrong, continuation, "applied"));

        var exact = QueueItem("queue.partnership.exact", "executor.social_interact", "10", "10", "(O)460");
        exact["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("npc_name", "Abigail"));
        exact["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("social_action_kind", "propose_marriage"));
        Assert.True(QueueReplanFilter.CompletesSocialContinuation(exact, continuation, "applied"));
    }

    [Fact]
    public void PurchaseContinuationLocksShopAndItemUntilExactNativeBuyApplies()
    {
        var route = QueueItem(
            "queue.purchase.route",
            "executor.traverse_connector",
            "2",
            "3",
            string.Empty);
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.option_id", "economy.buy_supplies"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.shop_id", "Blacksmith"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.target_location", "Blacksmith"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.qualified_item_id", "(O)378"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.stock_id", "blacksmith-copper"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.output_stack_per_purchase", "1"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.output_quality", "0"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.max_unit_price", "150"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.quantity", "1"));

        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal(
            "economy_purchase",
            continuation!["kind"]!.GetValue<string>());
        var candidates = new JsonArray
        {
            PurchaseCandidate(
                "Blacksmith",
                "(O)378",
                "blacksmith-copper",
                150),
            PurchaseCandidate(
                "Blacksmith",
                "(O)378",
                "same-item-same-price-other-stock",
                150),
            PurchaseCandidate("Blacksmith", "(O)380"),
            PurchaseCandidate("SeedShop", "(O)378")
        };
        var selected = Assert.Single(
            QueueReplanFilter.FilterRankedCandidates(
                candidates,
                continuation));
        Assert.Equal(
            "(O)378",
            selected!["qualified_item_id"]!.GetValue<string>());

        var interact = QueueItem(
            "queue.purchase.interact",
            "executor.interact",
            "3",
            "5",
            string.Empty);
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            interact,
            continuation,
            "applied"));

        var buy = QueueItem(
            "queue.purchase.buy",
            "executor.buy_shop_item",
            "0",
            "0",
            "(O)378");
        buy["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("expected_shop_id", "Blacksmith"));
        buy["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("quantity", "1"));
        buy["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("expected_stock_id", "blacksmith-copper"));
        buy["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("expected_output_stack", "1"));
        buy["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("expected_output_quality", "0"));
        buy["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("max_unit_price", "150"));
        buy["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("expected_unit_price", "80"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            buy,
            continuation,
            "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            buy,
            continuation,
            "blocked"));
        buy["normalized_command"]!["parameters"]!.AsArray()
            .Select(node => node!.AsObject())
            .Single(parameter =>
                parameter["name"]!.GetValue<string>() ==
                    "max_unit_price")["value"] = "149";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            buy,
            continuation,
            "applied"));
    }

    [Fact]
    public void AppliedPurchaseCleanupRetainsProvenanceWithoutStartingAnotherPurchase()
    {
        var close = QueueItem("queue.purchase.close", "executor.close_menu", "0", "0", string.Empty);
        var parameters = close["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("continuation.option_id", "economy.buy_supplies"));
        parameters.Add(Parameter("continuation.shop_id", "FishShop"));
        parameters.Add(Parameter("continuation.qualified_item_id", "(O)219"));
        parameters.Add(Parameter("continuation.quantity", "1"));

        Assert.Equal("economy_purchase", QueueReplanFilter.ReadObjectiveContinuation(close)!["kind"]!.GetValue<string>());
        var restarted = QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(close);
        Assert.Null(restarted);
        Assert.True(QueueReplanFilter.CompletesSelectedQueueCandidate("applied", restarted, "purchase:219", "next"));

        close["option_id"] = "executor.interact";
        Assert.NotNull(QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(close));
    }

    [Fact]
    public void ReleasedPurchaseSuppressionRemovesOnlyExactShopAndItem()
    {
        var suppressed = new JsonObject
        {
            ["kind"] = "economy_purchase",
            ["option_id"] = "economy.buy_supplies",
            ["shop_id"] = "Sandy",
            ["qualified_item_id"] = "(O)494"
        };
        var candidates = new JsonArray
        {
            PurchaseCandidate("Sandy", "(O)494"),
            PurchaseCandidate("Sandy", "(O)495"),
            PurchaseCandidate("AnimalShop", "(O)494")
        };

        var selected = QueueReplanFilter.FilterSuppressedContinuations(
            candidates,
            new[] { suppressed });

        Assert.Equal(2, selected.Count);
        Assert.Contains(selected, node =>
            node!["shop_id"]!.GetValue<string>() == "Sandy" &&
            node["qualified_item_id"]!.GetValue<string>() == "(O)495");
        Assert.Contains(selected, node =>
            node!["shop_id"]!.GetValue<string>() == "AnimalShop" &&
            node["qualified_item_id"]!.GetValue<string>() == "(O)494");
    }

    [Fact]
    public void SnapshotDayKeyRequiresCompleteGameDayIdentity()
    {
        var snapshot = SnapshotWithDay(1, "spring", 4);

        Assert.Equal("1:spring:4", QueueReplanFilter.SnapshotDayKey(snapshot));

        snapshot["state"]!["time"]!["day"]!["value"] = 5;
        Assert.Equal("1:spring:5", QueueReplanFilter.SnapshotDayKey(snapshot));

        snapshot["state"]!["time"]!.AsObject().Remove("season");
        Assert.Equal(string.Empty, QueueReplanFilter.SnapshotDayKey(snapshot));
    }

    [Fact]
    public void CompletedObjectiveSuppressionIsExactAndIdempotent()
    {
        var completed = new JsonObject
        {
            ["kind"] = "economy_purchase",
            ["option_id"] = "economy.buy_supplies",
            ["shop_id"] = "AnimalShop",
            ["qualified_item_id"] = "(BC)45",
            ["quantity"] = "1"
        };
        var suppressed = new List<JsonObject>();

        Assert.True(QueueReplanFilter.AddSuppressedContinuation(suppressed, completed));
        Assert.False(QueueReplanFilter.AddSuppressedContinuation(suppressed, completed));
        Assert.Single(suppressed);

        var selected = QueueReplanFilter.FilterSuppressedContinuations(
            new JsonArray(
                PurchaseCandidate("AnimalShop", "(BC)45"),
                PurchaseCandidate("Sandy", "(O)494")),
            suppressed);

        var remaining = Assert.IsType<JsonObject>(Assert.Single(selected));
        Assert.Equal("purchase:Sandy:(O)494", remaining["candidate_id"]?.GetValue<string>());
    }

    [Fact]
    public void MasterAnglerSuppressionIgnoresRollingEffectiveStartTime()
    {
        var first = new JsonObject
        {
            ["kind"] = "master_angler",
            ["option_id"] = "fishing.catch_fish",
            ["master_angler_target_qualified_item_id"] = "(O)SeaJelly",
            ["master_angler_target_location"] = "Beach",
            ["master_angler_source_kind"] = "location_rule",
            ["master_angler_source_key"] = "Beach:22",
            ["master_angler_effective_start_time"] = "730"
        };
        var later = JsonNode.Parse(first.ToJsonString())!.AsObject();
        later["master_angler_effective_start_time"] = "1250";
        var suppressed = new List<JsonObject>();

        Assert.True(QueueReplanFilter.AddSuppressedContinuation(
            suppressed,
            first));
        Assert.False(QueueReplanFilter.AddSuppressedContinuation(
            suppressed,
            later));

        var candidates = new JsonArray
        {
            MasterAnglerCandidate("(O)SeaJelly", "Beach", "Beach:22", "1250"),
            MasterAnglerCandidate("(O)RiverJelly", "Town", "Town:4", "1250")
        };
        var remaining = Assert.IsType<JsonObject>(Assert.Single(
            QueueReplanFilter.FilterSuppressedContinuations(
                candidates,
                suppressed)));
        Assert.Equal(
            "(O)RiverJelly",
            remaining["parameters"]![0]!["value"]!.GetValue<string>());
    }

    [Fact]
    public void StageOneTeacherFiltersReleasedObjectivesAfterCapacityRecovery()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.LiveTrainingLoop",
            "Program.StageOneCollectionTeacher.cs"));
        var main = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.LiveTrainingLoop",
            "Program.cs"));

        Assert.Contains(
            "QueueReplanFilter.FilterSuppressedContinuations(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "same_typed_objective_suppressed_until_game_day_changes",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "suppressedObjectiveContinuations:",
            main,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("route_connector_tile", "Vault/23", "23", "2500", "native_money_payment", "money", true)]
    [InlineData("route_connector_tile", "Vault/23", "23", "5000", "native_money_payment", "money", false)]
    [InlineData("route_connector_tile", "Vault/24", "23", "2500", "native_money_payment", "money", false)]
    [InlineData("route_connector_tile", "Vault/23", "24", "2500", "native_money_payment", "money", false)]
    [InlineData("route_connector_tile", "Vault/23", "23", "2500", "item_donation", "money", false)]
    [InlineData("route_connector_tile", "Vault/23", "23", "2500", "native_money_payment", "inventory", false)]
    [InlineData("pay_community_center_vault_bundle", "Vault/23", "23", "2500", "", "", true)]
    [InlineData("pay_community_center_vault_bundle", "Vault/23", "23", "5000", "", "", false)]
    public void VaultPaymentRebindsOnlyTheSelectedBundleAndAmount(
        string kind, string bundleKey, string bundleId, string amount,
        string routeKind, string sourceId, bool expected)
    {
        const string optionId = "community_center.donate_bundle_items";
        var fromFarmHouse = QueueItem(
            "queue.vault.farmhouse", "executor.traverse_connector", "5", "10", string.Empty);
        var routeParameters = fromFarmHouse["normalized_command"]!["parameters"]!.AsArray();
        routeParameters.Add(Parameter("continuation.option_id", optionId));
        routeParameters.Add(Parameter("continuation.bundle_data_key", "Vault/23"));
        routeParameters.Add(Parameter("continuation.bundle_id", "23"));
        routeParameters.Add(Parameter("continuation.required_money", "2500"));
        routeParameters.Add(Parameter("continuation.route_kind", "native_money_payment"));
        routeParameters.Add(Parameter("continuation.source_id", "money"));
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(fromFarmHouse);
        Assert.NotNull(continuation);

        var isConnector = kind == "route_connector_tile";
        var parameters = isConnector
            ? new JsonArray(
                Parameter("continuation.bundle_data_key", bundleKey),
                Parameter("continuation.bundle_id", bundleId),
                Parameter("continuation.required_money", amount),
                Parameter("continuation.route_kind", routeKind),
                Parameter("continuation.source_id", sourceId))
            : new JsonArray(
                Parameter("bundle_data_key", bundleKey),
                Parameter("bundle_id", bundleId),
                Parameter("price", amount));
        var candidate = new JsonObject
        {
            ["option_id"] = optionId,
            ["kind"] = kind,
            ["location_id"] = isConnector ? "Farm" : "CommunityCenter",
            ["parameters"] = parameters
        };

        var selected = QueueReplanFilter.FilterRankedCandidates(new JsonArray(candidate), continuation);

        Assert.Equal(expected ? 1 : 0, selected.Count);
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(fromFarmHouse, continuation, "applied"));
    }

    [Fact]
    public void PrairieKingRouteKeepsObjectiveLeaseUntilExactTerminalActionApplies()
    {
        var route = QueueItem(
            "queue.prairie-king.route",
            "executor.traverse_connector",
            "3",
            "12",
            string.Empty);
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.option_id", "minigame.play_prairie_king"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("continuation.prairie_king_completion_goal", "complete_without_dying"));

        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("prairie_king", continuation!["kind"]!.GetValue<string>());
        var selected = QueueReplanFilter.FilterRankedCandidates(
            new JsonArray
            {
                PrairieKingCandidate("route_connector_tile", "complete_without_dying", continuationParameter: true),
                PrairieKingCandidate("play_prairie_king", "complete_without_dying", continuationParameter: false),
                PurchaseCandidate("AnimalShop", "(BC)45")
            },
            continuation);
        Assert.Equal(2, selected.Count);

        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            route,
            continuation,
            "applied"));
        var terminal = QueueItem(
            "queue.prairie-king.terminal",
            "executor.play_prairie_king",
            "30",
            "28",
            string.Empty);
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("prairie_king_completion_goal", "complete_without_dying"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            terminal,
            continuation,
            "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            terminal,
            continuation,
            "blocked"));
    }

    [Theory]
    [InlineData(false, 3, 35, true)]
    [InlineData(false, 2, 35, false)]
    [InlineData(false, 4, 35, false)]
    [InlineData(false, 3, 20, false)]
    [InlineData(false, 3, 40, false)]
    [InlineData(true, 1, 150, true)]
    [InlineData(true, 1, 125, true)]
    [InlineData(true, 1, 175, false)]
    public void ShopRouteAfterLeaseReleaseKeepsTheSameOrderAsTheSelectedRefresh(
        bool buy, int count, int price, bool allowed)
    {
        var option = buy ? "economy.buy_supplies" : "economy.sell_items";
        SnapshotEnvelope Source(int stack, int unitPrice) => buy
            ? CandidateOptionAvailabilityEvaluatorTests.BuyPreviewSnapshot(JsonSerializer.Serialize(new
            {
                item_id = "378", qualified_item_id = "(O)378", price = unitPrice, stock = int.MaxValue,
                infinite_stock = true, currency_balance = 500, executor_purchase_preview_enabled = true,
                executor_block_reasons = Array.Empty<string>()
            }))
            : CandidateOptionAvailabilityEvaluatorTests.SellPreviewSnapshot(JsonSerializer.Serialize(new
            {
                slot_index = 0, item_id = "24", qualified_item_id = "(O)24", stack, category = -75,
                context_tags = new[] { "category_vegetable" }, sell_to_store_price = unitPrice,
                protected_from_auto_sell = false, auto_sell_protection_reasons = Array.Empty<string>(), is_empty = false
            }));
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var ranker = new EventCandidateRanker();
        JsonArray Rows(SnapshotEnvelope frame, SmallModelActionParameter[] parameters) =>
            JsonSerializer.SerializeToNode(ranker.Rank(new(), evaluator.Evaluate(frame,
                [new OptionAvailabilityCandidate { OptionId = option, Parameters = parameters }])))!.AsArray();
        JsonObject? Route(SnapshotEnvelope frame, JsonArray candidates)
        {
            var plan = new DailyPlanCompiler().CompileJointRequest(new DailyPlanCompileRequest
            {
                StateHash = frame.StateHash, UseJointCalendar = true,
                RankedEventCandidates = candidates.Deserialize<PolicyEventCandidatePrediction[]>()!
            }, frame, 900, 540, 270);
            var queue = new ActionQueueCompiler().Compile(plan, frame);
            if (candidates.Count == 0)
            {
                Assert.Empty(queue.Items);
                return null;
            }
            Assert.Equal("pending", queue.Status);
            var step = Assert.Single(queue.Items);
            Assert.Equal("executor.traverse_connector", step.OptionId);
            return QueueReplanFilter.ReadObjectiveContinuation(JsonSerializer.SerializeToNode(step)!.AsObject());
        }
        var before = Source(buy ? 1 : 3, buy ? 150 : 35);
        var order = Assert.IsType<JsonObject>(Route(before, Rows(before, [])));
        if (buy) Assert.Equal("", order["stock_id"]!.ToString());
        var after = Source(count, price);
        var parameters = order.Where(p => p.Key != "kind").Select(p => new SmallModelActionParameter
            { Name = "continuation." + p.Key, Value = p.Value!.ToString() }).ToArray();
        var locked = SelectedQueueCandidateMatcher.FilterMaterializedCandidates(Rows(after, parameters),
            new SelectedQueueCandidateLock(0, "prior", option, new(), order));
        var fresh = Rows(after, []);
        Assert.Single(fresh);
        var resumed = QueueReplanFilter.FilterRankedCandidates(fresh, order);
        Assert.Equal(allowed, Route(after, locked) is not null);
        Assert.Equal(allowed, Route(after, resumed) is not null);
        Assert.Empty(QueueReplanFilter.FilterSuppressedContinuations(fresh, [order]));
        if (!allowed) return;
        var conflicted = fresh.DeepClone().AsArray();
        conflicted[0]![buy ? "unit_price" : "slot_index"] = buy ? price + 1 : 1;
        Assert.Empty(QueueReplanFilter.FilterRankedCandidates(conflicted, order));
    }

    [Theory]
    [InlineData(0, 3, 35, true)]
    [InlineData(1, 3, 35, false)]
    [InlineData(0, 2, 35, false)]
    [InlineData(0, 3, 20, false)]
    public void SaleContinuationAtOpenCounterRecognizesTheUnboundNumericSlot(int slot, int stack, int price, bool matches)
    {
        var order = new JsonObject
        {
            ["kind"] = "economy_sale", ["option_id"] = "economy.sell_items", ["shop_id"] = "SeedShop",
            ["qualified_item_id"] = "(O)24", ["slot_index"] = "0", ["quantity"] = "3", ["expected_unit_price"] = "35"
        };
        var frame = CandidateOptionAvailabilityEvaluatorTests.SellSnapshot(JsonSerializer.Serialize(new
        {
            slot_index = slot, item_id = "24", qualified_item_id = "(O)24", stack, category = -75,
            context_tags = new[] { "category_vegetable" }, sell_to_store_price = price,
            protected_from_auto_sell = false, auto_sell_protection_reasons = Array.Empty<string>(), is_empty = false
        }));
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["money"] = JsonSerializer.SerializeToNode(new { status = "available", value = 500 });
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var menus = frame.State["menus"].Deserialize<JsonObject>()!;
        menus["sleep_prompt_context"] = JsonSerializer.SerializeToNode(new { status = "available", value = new { prompt_open = false } });
        frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(frame, ["economy.sell_items"]);
        var rows = JsonSerializer.SerializeToNode(new EventCandidateRanker().Rank(new(), availability))!.AsArray();
        var row = Assert.Single(rows)!;
        Assert.Equal(slot, row["slot_index"]!.GetValue<int>());
        Assert.DoesNotContain("continuation.slot_index", row["parameters"]!.ToJsonString());
        var selected = QueueReplanFilter.FilterRankedCandidates(rows, order);
        Assert.Equal(matches ? 1 : 0, selected.Count);
        Assert.Equal(slot == 0 ? 0 : 1, QueueReplanFilter.FilterSuppressedContinuations(rows, [order]).Count);
        if (!matches) return;
        var plan = new DailyPlanCompiler().Compile(selected.Deserialize<PolicyEventCandidatePrediction[]>()!, frame.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, frame);
        Assert.Equal("pending", queue.Status);
        var sale = Assert.Single(queue.Items, item => item.OptionId == "executor.sell_shop_item");
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(JsonSerializer.SerializeToNode(sale)!.AsObject(), order, "applied"));
    }

    [Theory]
    [InlineData("150", true)]
    [InlineData("125", true)]
    [InlineData("175", false)]
    [InlineData("", false)]
    public void PurchaseWithoutSyncedStockStillNeedsTheBoundPriceLimitAtCompletion(string limit, bool matches)
    {
        var purchase = new JsonObject
        {
            ["kind"] = "economy_purchase", ["option_id"] = "economy.buy_supplies", ["shop_id"] = "Blacksmith",
            ["qualified_item_id"] = "(O)378", ["quantity"] = "1", ["stock_id"] = "", ["max_unit_price"] = "150"
        };
        var item = QueueItem("copper", "executor.buy_shop_item", "0", "0", "(O)378");
        var parameters = item["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("expected_shop_id", "Blacksmith"));
        parameters.Add(Parameter("quantity", "1"));
        parameters.Add(Parameter("max_unit_price", limit));
        Assert.Equal(matches, QueueReplanFilter.CompletesObjectiveContinuation(item, purchase, "applied"));
    }

    [Fact]
    public void SaleContinuationLocksExactStackUntilVerifiedNativeSaleApplies()
    {
        var route = QueueItem(
            "queue.sale.route",
            "executor.traverse_connector",
            "2",
            "3",
            string.Empty);
        var parameters = route["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("continuation.option_id", "economy.sell_items"));
        parameters.Add(Parameter("continuation.shop_id", "SeedShop"));
        parameters.Add(Parameter("continuation.target_location", "SeedShop"));
        parameters.Add(Parameter("continuation.qualified_item_id", "(O)24"));
        parameters.Add(Parameter("continuation.slot_index", "0"));
        parameters.Add(Parameter("continuation.quantity", "3"));
        parameters.Add(Parameter("continuation.expected_unit_price", "35"));

        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("economy_sale", continuation!["kind"]!.GetValue<string>());
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(
            new JsonArray
            {
                SaleCandidate("SeedShop", "(O)24", 0),
                SaleCandidate("SeedShop", "(O)24", 1),
                SaleCandidate("FishShop", "(O)24", 0)
            },
            continuation));
        Assert.Equal(0, selected!["slot_index"]!.GetValue<int>());

        var sell = QueueItem(
            "queue.sale.sell",
            "executor.sell_shop_item",
            "0",
            "0",
            "(O)24");
        var sellParameters = sell["normalized_command"]!["parameters"]!.AsArray();
        sellParameters.Add(Parameter("expected_shop_id", "SeedShop"));
        sellParameters.Add(Parameter("slot_index", "0"));
        sellParameters.Add(Parameter("quantity", "3"));
        sellParameters.Add(Parameter("expected_unit_price", "35"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            sell,
            continuation,
            "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            sell,
            continuation,
            "blocked"));

        sellParameters
            .Select(node => node!.AsObject())
            .Single(parameter =>
                parameter["name"]!.GetValue<string>() ==
                "expected_unit_price")["value"] = "34";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            sell,
            continuation,
            "applied"));
    }

    [Fact]
    public void ShippingContinuationLocksItemBinAndPriceUntilVerifiedDepositApplies()
    {
        var approach = QueueItem(
            "queue.shipping.approach",
            "executor.move_to_tile",
            "67",
            "15",
            "(O)24");
        var parameters = approach["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("continuation.option_id", "economy.ship_items"));
        parameters.Add(Parameter("continuation.target_location", "Farm"));
        parameters.Add(Parameter("continuation.qualified_item_id", "(O)24"));
        parameters.Add(Parameter("continuation.slot_index", "0"));
        parameters.Add(Parameter("continuation.quantity", "1"));
        parameters.Add(Parameter("continuation.expected_unit_price", "35"));
        parameters.Add(Parameter("continuation.bin_location", "Farm"));
        parameters.Add(Parameter("continuation.bin_tile_x", "68"));
        parameters.Add(Parameter("continuation.bin_tile_y", "15"));
        parameters.Add(Parameter("continuation.stand_tile_x", "67"));
        parameters.Add(Parameter("continuation.stand_tile_y", "15"));

        var continuation = QueueReplanFilter.ReadObjectiveContinuation(approach);

        Assert.NotNull(continuation);
        Assert.Equal("economy_shipping", continuation!["kind"]!.GetValue<string>());
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(
            new JsonArray
            {
                ShippingCandidate("(O)24", 0, 35, 68, 15),
                ShippingCandidate("(O)24", 1, 35, 68, 15),
                ShippingCandidate("(O)24", 0, 34, 68, 15)
            },
            continuation));
        Assert.Equal(0, selected!["slot_index"]!.GetValue<int>());

        var deposit = QueueItem(
            "queue.shipping.deposit",
            "executor.ship_inventory_item_to_bin",
            "68",
            "15",
            "(O)24");
        var depositParameters = deposit["normalized_command"]!["parameters"]!.AsArray();
        depositParameters.Add(Parameter("slot_index", "0"));
        depositParameters.Add(Parameter("quantity", "1"));
        depositParameters.Add(Parameter("expected_unit_price", "35"));
        depositParameters.Add(Parameter("stand_tile_x", "67"));
        depositParameters.Add(Parameter("stand_tile_y", "15"));
        foreach (var continuationParameter in parameters
                     .Select(node => node!.AsObject())
                     .Where(parameter => parameter["name"]!.GetValue<string>()
                         .StartsWith("continuation.", StringComparison.Ordinal))
                     .Select(parameter => JsonNode.Parse(parameter.ToJsonString())))
        {
            depositParameters.Add(continuationParameter);
        }
        var terminalDiscoveredContinuation =
            QueueReplanFilter.ReadObjectiveContinuation(deposit);
        Assert.NotNull(terminalDiscoveredContinuation);
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            deposit,
            terminalDiscoveredContinuation,
            "applied"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            deposit,
            continuation,
            "applied"));

        depositParameters
            .Select(node => node!.AsObject())
            .Single(parameter => parameter["name"]!.GetValue<string>() == "stand_tile_x")["value"] = "66";
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            deposit,
            continuation,
            "applied"));

        depositParameters
            .Select(node => node!.AsObject())
            .Single(parameter => parameter["name"]!.GetValue<string>() == "expected_unit_price")["value"] = "34";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
            deposit,
            continuation,
            "applied"));
    }

    [Fact]
    public void MachineContinuationKeepsSameExecutorLocationAndTileUntilApplied()
    {
        var route = QueueItem("queue.machine.route", "executor.traverse_connector", "4", "8", string.Empty);
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.option_id", "executor.collect_machine_output"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.machine_location_id", "Cellar"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.machine_tile_x", "5"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.machine_tile_y", "6"));
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("machine", continuation!["kind"]!.GetValue<string>());
        var candidates = new JsonArray
        {
            MachineCandidate("collect_machine_output_tile", "Cellar", 5, 7),
            MachineCandidate("collect_machine_output_tile", "Cellar", 5, 6),
            MachineCandidate("load_machine_input_tile", "Cellar", 5, 6)
        };
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(candidates, continuation));
        Assert.Equal(6, selected!["tile_y"]!.GetValue<int>());

        var collect = QueueItem("queue.machine.collect", "executor.collect_machine_output", "5", "6", string.Empty);
        collect["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("machine_location_id", "Cellar"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(collect, continuation, "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(collect, continuation, "blocked"));
    }

    [Fact]
    public void MachinePlacementContinuationSelectsTargetMapThenCompletesNativePlacement()
    {
        var route = QueueItem(
            "queue.machine.place.route",
            "executor.traverse_connector",
            "2",
            "3",
            string.Empty);
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter(
                "continuation.option_id",
                "executor.place_machine"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter(
                "continuation.machine_location_id",
                "Cellar"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter(
                "continuation.machine_inventory_slot_index",
                "4"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter(
                "continuation.machine_qualified_item_id",
                "(BC)12"));
        var continuation =
            QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal(
            "machine_placement",
            continuation!["kind"]!.GetValue<string>());
        var candidates = new JsonArray
        {
            MachinePlacementCandidate("FarmHouse", 4, "(BC)12"),
            MachinePlacementCandidate("Cellar", 5, "(BC)12"),
            MachinePlacementCandidate("Cellar", 4, "(BC)12")
        };
        var selected = Assert.Single(
            QueueReplanFilter.FilterRankedCandidates(
                candidates,
                continuation));
        Assert.Equal(
            4,
            selected!["slot_index"]!.GetValue<int>());

        var place = QueueItem(
            "queue.machine.place",
            "executor.place_machine",
            "5",
            "6",
            "(BC)12");
        place["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("location_id", "Cellar"));
        place["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("inventory_slot_index", "4"));
        Assert.True(
            QueueReplanFilter.CompletesObjectiveContinuation(
                place,
                continuation,
                "applied"));
        Assert.Equal(
            string.Empty,
            QueueReplanFilter.EffectiveCandidateKindFilter(
                "route_connector_tile",
                continuation));
        Assert.Equal(
            "route_connector_tile",
            QueueReplanFilter.EffectiveCandidateKindFilter(
                "route_connector_tile",
                null));
        var exactCandidates = QueueReplanFilter.FilterCandidateId(
            new JsonArray
            {
                MachinePlacementCandidate(
                    "FarmHouse",
                    4,
                    "(BC)12"),
                MachinePlacementCandidate(
                    "Cellar",
                    4,
                    "(BC)12")
            },
            "machine-place-FarmHouse");
        Assert.Equal(
            "machine-place-FarmHouse",
            Assert.Single(exactCandidates)!
                ["candidate_id"]!
                .GetValue<string>());
        Assert.Equal(
            string.Empty,
            QueueReplanFilter.EffectiveCandidateIdFilter(
                "machine-place-FarmHouse",
                continuation));
        Assert.Equal(
            "machine-place-FarmHouse",
            QueueReplanFilter.EffectiveCandidateIdFilter(
                "machine-place-FarmHouse",
                null));
    }

    [Fact]
    public void QuestContinuationKeepsExactQuestAcrossNpcRouteUntilNativeTerminal()
    {
        var route = QueueItem("queue.quest.route", "executor.traverse_connector", "4", "8", string.Empty);
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.option_id", "quest.advance"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.quest_candidate_id", "quest:3:ItemDeliveryQuest"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.npc_name", "Robin"));
        route["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("continuation.target_location", "ScienceHouse"));
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("quest", continuation!["kind"]!.GetValue<string>());
        var candidates = new JsonArray
        {
            QuestCandidate("quest:7:FishingQuest"),
            QuestCandidate("quest:3:ItemDeliveryQuest")
        };
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(candidates, continuation));
        Assert.Equal(
            "quest:3:ItemDeliveryQuest",
            selected!["parameters"]![0]!["value"]!.GetValue<string>());

        var terminal = QueueItem("queue.quest.terminal", "executor.quest_npc_interact", "10", "10", "(O)388");
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("quest_candidate_id", "quest:3:ItemDeliveryQuest"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "blocked"));

        var dropBoxTerminal = QueueItem(
            "queue.quest.dropbox",
            "executor.quest_drop_box_donate",
            "10",
            "10",
            "(O)24");
        dropBoxTerminal["normalized_command"]!["parameters"]!.AsArray().Add(
            Parameter("quest_candidate_id", "quest:3:ItemDeliveryQuest"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
            dropBoxTerminal,
            continuation,
            "applied"));
    }

    [Fact]
    public void HomeRenovationContinuationKeepsExactRenovationUntilNativeTerminal()
    {
        var route = QueueItem("queue.renovation.route", "executor.traverse_connector", "2", "3", string.Empty);
        var parameters = route["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("continuation.option_id", "housing.renovate"));
        parameters.Add(Parameter("continuation.renovation_id", "remove_crib"));
        parameters.Add(Parameter("continuation.selected_index", "0"));
        parameters.Add(Parameter("continuation.renovation_reason", "explicit player request"));
        parameters.Add(Parameter("continuation.confirm_renovation", "true"));
        parameters.Add(Parameter("continuation.confirm_destructive", "true"));
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("home_renovation", continuation!["kind"]!.GetValue<string>());
        var candidates = new JsonArray
        {
            HomeRenovationCandidate("build_crib", "0", "false"),
            HomeRenovationCandidate("remove_crib", "1", "true"),
            HomeRenovationCandidate("remove_crib", "0", "true")
        };
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(candidates, continuation));
        Assert.Equal(
            "remove_crib",
            selected!["parameters"]![0]!["value"]!.GetValue<string>());

        var terminal = QueueItem("queue.renovation.terminal", "executor.renovate_home", "10", "10", string.Empty);
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("renovation_id", "remove_crib"));
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("selected_index", "0"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "blocked"));

        terminal["normalized_command"]!["parameters"]!.AsArray()
            .Single(node => node!["name"]!.GetValue<string>() == "selected_index")!["value"] = "1";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
    }

    [Fact]
    public void MultiplayerWalletContinuationKeepsExactTransferUntilNativeTerminal()
    {
        var route = QueueItem("queue.wallet.route", "executor.traverse_connector", "2", "5", string.Empty);
        var parameters = route["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("continuation.option_id", "multiplayer.manage_wallet"));
        parameters.Add(Parameter("continuation.wallet_operation", "transfer"));
        parameters.Add(Parameter("continuation.wallet_reason", "explicit player request"));
        parameters.Add(Parameter("continuation.confirm_wallet_operation", "true"));
        parameters.Add(Parameter("continuation.confirm_wallet_transfer", "true"));
        parameters.Add(Parameter("continuation.wallet_recipient_player_id", "2002"));
        parameters.Add(Parameter("continuation.wallet_transfer_amount", "175"));
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("multiplayer_wallet", continuation!["kind"]!.GetValue<string>());
        var candidates = new JsonArray
        {
            MultiplayerWalletCandidate("transfer", "2001", "175"),
            MultiplayerWalletCandidate("transfer", "2002", "100"),
            MultiplayerWalletCandidate("transfer", "2002", "175")
        };
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(candidates, continuation));
        Assert.Equal(
            "2002",
            selected!["parameters"]![4]!["value"]!.GetValue<string>());

        var terminal = QueueItem("queue.wallet.terminal", "executor.manage_multiplayer_wallet", "2", "5", string.Empty);
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("wallet_operation", "transfer"));
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("wallet_reason", "explicit player request"));
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("wallet_recipient_player_id", "2002"));
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("wallet_transfer_amount", "175"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "blocked"));

        terminal["normalized_command"]!["parameters"]!.AsArray()
            .Single(node => node!["name"]!.GetValue<string>() == "wallet_transfer_amount")!["value"] = "100";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
    }

    [Fact]
    public void BobberContinuationKeepsExactExplicitStyleUntilNativeTerminal()
    {
        var route = QueueItem("queue.bobber.route", "executor.traverse_connector", "4", "4", string.Empty);
        var parameters = route["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("continuation.option_id", "player.choose_bobber"));
        parameters.Add(Parameter("continuation.bobber_style_id", "7"));
        parameters.Add(Parameter("continuation.bobber_reason", "explicit player request"));
        parameters.Add(Parameter("continuation.confirm_bobber_style", "true"));
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("bobber_selection", continuation!["kind"]!.GetValue<string>());
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(new JsonArray
        {
            BobberCandidate("-2"), BobberCandidate("7")
        }, continuation));
        Assert.Equal("7", selected!["parameters"]![0]!["value"]!.GetValue<string>());

        var terminal = QueueItem("queue.bobber.terminal", "executor.choose_bobber_style", "10", "4", string.Empty);
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("bobber_style_id", "7"));
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("bobber_reason", "explicit player request"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
        terminal["normalized_command"]!["parameters"]!.AsArray()
            .Single(node => node!["name"]!.GetValue<string>() == "bobber_style_id")!["value"] = "-2";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
    }

    [Fact]
    public void JukeboxContinuationKeepsExactExplicitTrackUntilNativeTerminal()
    {
        var route = QueueItem("queue.jukebox.route", "executor.traverse_connector", "4", "4", string.Empty);
        var parameters = route["normalized_command"]!["parameters"]!.AsArray();
        parameters.Add(Parameter("continuation.option_id", "player.choose_jukebox_track"));
        parameters.Add(Parameter("continuation.jukebox_track_id", "spring1"));
        parameters.Add(Parameter("continuation.jukebox_reason", "explicit player request"));
        parameters.Add(Parameter("continuation.confirm_jukebox_track", "true"));
        var continuation = QueueReplanFilter.ReadObjectiveContinuation(route);

        Assert.NotNull(continuation);
        Assert.Equal("jukebox_selection", continuation!["kind"]!.GetValue<string>());
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(new JsonArray
        {
            JukeboxCandidate("summer1"), JukeboxCandidate("spring1")
        }, continuation));
        Assert.Equal("spring1", selected!["parameters"]![0]!["value"]!.GetValue<string>());

        var terminal = QueueItem("queue.jukebox.terminal", "executor.choose_jukebox_track", "1", "17", string.Empty);
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("jukebox_track_id", "spring1"));
        terminal["normalized_command"]!["parameters"]!.AsArray().Add(Parameter("jukebox_reason", "explicit player request"));
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
        terminal["normalized_command"]!["parameters"]!.AsArray()
            .Single(node => node!["name"]!.GetValue<string>() == "jukebox_track_id")!["value"] = "summer1";
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(terminal, continuation, "applied"));
    }

    private static JsonObject QueueItem(string queueItemId, string optionId, string targetX, string targetY, string qualifiedItemId)
    {
        return new JsonObject
        {
            ["queue_item_id"] = queueItemId,
            ["option_id"] = optionId,
            ["status"] = "pending",
            ["normalized_command"] = new JsonObject
            {
                ["command_type"] = "compiled_action_steps",
                ["parameters"] = new JsonArray
                {
                    Parameter("target_tile_x", targetX),
                    Parameter("target_tile_y", targetY),
                    Parameter("qualified_item_id", qualifiedItemId),
                    Parameter("compiler_context.season", "spring"),
                    Parameter("estimated_minutes", "1")
                },
                ["steps"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["step_type"] = "move_to_tile",
                        ["target"] = "Farm(" + targetX + "," + targetY + ")"
                    }
                }
            }
        };
    }

    private static JsonObject MailCandidate(string kind, string mailId)
    {
        return new JsonObject
        {
            ["candidate_id"] = "mail:" + kind + ":" + mailId,
            ["option_id"] = "mail.process_letter",
            ["kind"] = kind,
            ["parameters"] = new JsonArray
            {
                Parameter("continuation.mail_id", mailId)
            }
        };
    }

    private static JsonObject MasterAnglerCandidate(
        string qualifiedItemId,
        string locationId,
        string sourceKey,
        string effectiveStartTime)
    {
        return new JsonObject
        {
            ["candidate_id"] = "master-angler:" + qualifiedItemId + ":" + locationId,
            ["option_id"] = "fishing.catch_fish",
            ["kind"] = "catch_fish",
            ["parameters"] = new JsonArray
            {
                Parameter(
                    "master_angler_target_qualified_item_id",
                    qualifiedItemId),
                Parameter("master_angler_target_location", locationId),
                Parameter("master_angler_source_kind", "location_rule"),
                Parameter("master_angler_source_key", sourceKey),
                Parameter(
                    "master_angler_effective_start_time",
                    effectiveStartTime)
            }
        };
    }

    private static JsonObject FullMasterAnglerContinuation(
        string locationId,
        string sourceKey,
        string effectiveStartTime)
    {
        return new JsonObject
        {
            ["kind"] = "master_angler",
            ["option_id"] = "fishing.catch_fish",
            ["master_angler_target_qualified_item_id"] = "(O)136",
            ["master_angler_target_location"] = locationId,
            ["master_angler_source_kind"] = "location_rule",
            ["master_angler_source_key"] = sourceKey,
            ["master_angler_window_first_total_day"] = "0",
            ["master_angler_window_last_total_day"] = "27",
            ["master_angler_target_total_day"] = "5",
            ["master_angler_effective_start_time"] = effectiveStartTime,
            ["master_angler_last_cast_time_exclusive"] = "1900",
            ["master_angler_stage_one_deadline_total_day_exclusive"] = "224",
            ["master_angler_window_index_path"] = "window-index.json",
            ["master_angler_window_index_sha256"] = "window-index-sha",
            ["master_angler_validation_status"] =
                "authoritative_stage_one_window_match",
            ["master_angler_runtime_terminal_validation_required"] = "true",
            ["master_angler_route_timing_calibration_path"] =
                "route-timing.json",
            ["master_angler_route_timing_calibration_sha256"] =
                "route-timing-sha",
            ["master_angler_full_route_timing_validation_required"] =
                "true"
        };
    }

    private static JsonObject PurchaseCandidate(
        string shopId,
        string qualifiedItemId,
        string stockId = "",
        int maxUnitPrice = 0)
    {
        var parameters = new JsonArray();
        if (!string.IsNullOrWhiteSpace(stockId))
        {
            parameters.Add(Parameter("continuation.stock_id", stockId));
            parameters.Add(Parameter(
                "continuation.output_stack_per_purchase",
                "1"));
            parameters.Add(Parameter("continuation.output_quality", "0"));
        }
        if (maxUnitPrice > 0)
        {
            parameters.Add(Parameter(
                "continuation.max_unit_price",
                maxUnitPrice.ToString()));
        }
        return new JsonObject
        {
            ["candidate_id"] = "purchase:" + shopId + ":" + qualifiedItemId,
            ["option_id"] = "economy.buy_supplies",
            ["kind"] = "buy_shop_item",
            ["quantity"] = 1,
            ["unit_price"] = maxUnitPrice,
            ["shop_id"] = shopId,
            ["qualified_item_id"] = qualifiedItemId,
            ["parameters"] = parameters
        };
    }

    private static JsonObject SnapshotWithDay(int year, string season, int day)
    {
        return new JsonObject
        {
            ["state"] = new JsonObject
            {
                ["time"] = new JsonObject
                {
                    ["year"] = new JsonObject { ["value"] = year },
                    ["season"] = new JsonObject { ["value"] = season },
                    ["day"] = new JsonObject { ["value"] = day }
                }
            }
        };
    }

    private static JsonObject PrairieKingCandidate(
        string kind,
        string completionGoal,
        bool continuationParameter)
    {
        return new JsonObject
        {
            ["candidate_id"] = "prairie-king:" + kind,
            ["option_id"] = "minigame.play_prairie_king",
            ["kind"] = kind,
            ["parameters"] = new JsonArray
            {
                Parameter(
                    continuationParameter
                        ? "continuation.prairie_king_completion_goal"
                        : "prairie_king_completion_goal",
                    completionGoal)
            }
        };
    }

    private static JsonObject SaleCandidate(
        string shopId,
        string qualifiedItemId,
        int slotIndex)
    {
        return new JsonObject
        {
            ["candidate_id"] = "sale:" + shopId + ":" + qualifiedItemId + ":" + slotIndex,
            ["option_id"] = "economy.sell_items",
            ["kind"] = "sell_shop_item",
            ["quantity"] = 3,
            ["unit_price"] = 35,
            ["shop_id"] = shopId,
            ["qualified_item_id"] = qualifiedItemId,
            ["slot_index"] = slotIndex,
            ["parameters"] = new JsonArray
            {
                Parameter("continuation.slot_index", slotIndex.ToString())
            }
        };
    }

    private static JsonObject ShippingCandidate(
        string qualifiedItemId,
        int slotIndex,
        int unitPrice,
        int binTileX,
        int binTileY)
    {
        return new JsonObject
        {
            ["candidate_id"] = "shipping:" + slotIndex + ":" + unitPrice,
            ["option_id"] = "economy.ship_items",
            ["kind"] = "ship_inventory_item_to_bin",
            ["qualified_item_id"] = qualifiedItemId,
            ["slot_index"] = slotIndex,
            ["quantity"] = 1,
            ["parameters"] = new JsonArray
            {
                Parameter("continuation.qualified_item_id", qualifiedItemId),
                Parameter("continuation.slot_index", slotIndex.ToString()),
                Parameter("continuation.quantity", "1"),
                Parameter("continuation.expected_unit_price", unitPrice.ToString()),
                Parameter("continuation.bin_location", "Farm"),
                Parameter("continuation.bin_tile_x", binTileX.ToString()),
                Parameter("continuation.bin_tile_y", binTileY.ToString()),
                Parameter("continuation.stand_tile_x", "67"),
                Parameter("continuation.stand_tile_y", "15")
            }
        };
    }

    private static JsonObject MachineCandidate(string kind, string locationId, int tileX, int tileY)
    {
        return new JsonObject
        {
            ["option_id"] = "farm.process_machines",
            ["kind"] = kind,
            ["location_id"] = locationId,
            ["tile_x"] = tileX,
            ["tile_y"] = tileY,
            ["parameters"] = new JsonArray()
        };
    }

    private static JsonObject MachinePlacementCandidate(
        string locationId,
        int slotIndex,
        string qualifiedItemId)
    {
        return new JsonObject
        {
            ["candidate_id"] = "machine-place-" + locationId,
            ["option_id"] = "farm.process_machines",
            ["kind"] = "place_machine_item",
            ["location_id"] = locationId,
            ["slot_index"] = slotIndex,
            ["qualified_item_id"] = qualifiedItemId,
            ["parameters"] = new JsonArray()
        };
    }

    private static JsonObject SocialCandidate(string optionId, string npcName, bool continuationParameters)
    {
        return new JsonObject
        {
            ["candidate_id"] = "social:" + optionId + ":" + npcName,
            ["option_id"] = optionId,
            ["parameters"] = new JsonArray
            {
                Parameter(continuationParameters ? "continuation.npc_name" : "npc_name", npcName)
            }
        };
    }

    private static JsonObject Candidate(
        string candidateId,
        string optionId) => new()
    {
        ["candidate_id"] = candidateId,
        ["option_id"] = optionId,
        ["parameters"] = new JsonArray()
    };

    private static JsonObject QuestCandidate(string candidateId)
    {
        return new JsonObject
        {
            ["candidate_id"] = candidateId,
            ["option_id"] = "quest.advance",
            ["parameters"] = new JsonArray
            {
                Parameter("quest_candidate_id", candidateId)
            }
        };
    }

    private static JsonObject HomeRenovationCandidate(
        string renovationId,
        string selectedIndex,
        string confirmDestructive)
    {
        return new JsonObject
        {
            ["candidate_id"] = "home-renovation:" + renovationId + ":" + selectedIndex,
            ["option_id"] = "housing.renovate",
            ["kind"] = "renovate_home",
            ["parameters"] = new JsonArray
            {
                Parameter("renovation_id", renovationId),
                Parameter("selected_index", selectedIndex),
                Parameter("renovation_reason", "explicit player request"),
                Parameter("confirm_renovation", "true"),
                Parameter("confirm_destructive", confirmDestructive)
            }
        };
    }

    private static JsonObject MultiplayerWalletCandidate(
        string operation,
        string recipientPlayerId,
        string transferAmount)
    {
        return new JsonObject
        {
            ["candidate_id"] = "multiplayer-wallet:" + operation + ":" + recipientPlayerId + ":" + transferAmount,
            ["option_id"] = "multiplayer.manage_wallet",
            ["kind"] = "manage_multiplayer_wallet",
            ["parameters"] = new JsonArray
            {
                Parameter("wallet_operation", operation),
                Parameter("wallet_reason", "explicit player request"),
                Parameter("confirm_wallet_operation", "true"),
                Parameter("confirm_wallet_transfer", "true"),
                Parameter("wallet_recipient_player_id", recipientPlayerId),
                Parameter("wallet_transfer_amount", transferAmount)
            }
        };
    }

    private static JsonObject BobberCandidate(string styleId) => new()
    {
        ["candidate_id"] = "bobber-selection:" + styleId,
        ["option_id"] = "player.choose_bobber",
        ["kind"] = "choose_bobber_style",
        ["parameters"] = new JsonArray
        {
            Parameter("bobber_style_id", styleId),
            Parameter("bobber_reason", "explicit player request"),
            Parameter("confirm_bobber_style", "true")
        }
    };

    private static JsonObject JukeboxCandidate(string trackId) => new()
    {
        ["candidate_id"] = "jukebox-selection:" + trackId,
        ["option_id"] = "player.choose_jukebox_track",
        ["kind"] = "choose_jukebox_track",
        ["parameters"] = new JsonArray
        {
            Parameter("jukebox_track_id", trackId),
            Parameter("jukebox_reason", "explicit player request"),
            Parameter("confirm_jukebox_track", "true")
        }
    };

    private static JsonObject Parameter(string name, string value)
    {
        return new JsonObject
        {
            ["name"] = name,
            ["value"] = value
        };
    }

    private static string FindRepositoryFile(params string[] segments)
    {
        // Source guards also run with --artifacts-path outside the checkout.
        var directory = new DirectoryInfo(Path.GetDirectoryName(SourceFilePath())!);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new InvalidOperationException("Cannot find repository root.");
        }

        return Path.Combine(new[] { directory.FullName }.Concat(segments).ToArray());
    }

    private static string SourceFilePath(
        [System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
