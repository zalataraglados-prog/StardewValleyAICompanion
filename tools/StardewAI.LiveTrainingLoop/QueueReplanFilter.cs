using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    public static int RemainingQueueItemCount(int queueItemCount, int attemptedCount)
    {
        return Math.Max(0, queueItemCount - attemptedCount);
    }

    private static readonly HashSet<string> NonSemanticParameterNames = new(StringComparer.Ordinal)
    {
        "precondition",
        "safety_constraint",
        "failure_policy",
        "estimated_minutes"
    };

    private static readonly string[] PlayerCustomizationContinuationNames =
    {
        "customization_name", "customization_favorite_thing", "customization_gender",
        "customization_skin_index", "customization_hair_style_id", "customization_accessory_index",
        "customization_eye_hue", "customization_eye_saturation", "customization_eye_value",
        "customization_hair_hue", "customization_hair_saturation", "customization_hair_value"
    };

    private static readonly string[] MasterAnglerContinuationNames =
    {
        "master_angler_target_qualified_item_id",
        "master_angler_target_location",
        "master_angler_source_kind",
        "master_angler_source_key",
        "master_angler_window_first_total_day",
        "master_angler_window_last_total_day",
        "master_angler_target_total_day",
        "master_angler_effective_start_time",
        "master_angler_last_cast_time_exclusive",
        "master_angler_stage_one_deadline_total_day_exclusive",
        "master_angler_window_index_path",
        "master_angler_window_index_sha256",
        "master_angler_validation_status",
        "master_angler_runtime_terminal_validation_required",
        MasterAnglerRouteTimingValidator.CalibrationPathParameter,
        MasterAnglerRouteTimingValidator.CalibrationSha256Parameter,
        MasterAnglerRouteTimingValidator.ValidationRequiredParameter
    };

    private static readonly string[] MasterAnglerSourceVariantContinuationNames =
    {
        "master_angler_target_location",
        "master_angler_source_kind",
        "master_angler_source_key",
        "master_angler_window_first_total_day",
        "master_angler_window_last_total_day",
        "master_angler_effective_start_time",
        "master_angler_last_cast_time_exclusive"
    };

    public static JsonObject[] FilterUnattempted(JsonObject[] queueItems, ISet<string> attemptedSemanticKeys)
    {
        return queueItems
            .Where(item => !attemptedSemanticKeys.Contains(SemanticQueueItemKey(item)))
            .ToArray();
    }

    public static JsonObject[] FilterContinuation(
        JsonObject[] queueItems, ISet<string> attemptedSemanticKeys, ISet<string> failedSemanticKeys)
    {
        var remaining = new List<JsonObject>(queueItems.Length);
        var blocked = new HashSet<(int, string)>();
        foreach (var item in queueItems)
        {
            var candidate = (ReadAcceptedCandidateIndex(item),
                EffectiveDecisionArtifactTracker.ReadQueueItemCandidateId(item));
            if (blocked.Contains(candidate))
                continue;

            var key = SemanticQueueItemKey(item);
            if (!attemptedSemanticKeys.Contains(key))
            {
                remaining.Add(item);
                continue;
            }

            // A fresh plan that still requires a failed step cannot skip ahead to
            // its dependents. A verified open question uses CanContinuePlannedShopResponse.
            if (failedSemanticKeys.Contains(key) || ReadString(item, "option_id") == "executor.interact")
                blocked.Add(candidate);
        }
        return remaining.ToArray();
    }

    public static int ReadAcceptedCandidateIndex(JsonObject? queueItem)
    {
        if (queueItem?["selected_queue_index"] is JsonValue explicitIndex &&
            explicitIndex.TryGetValue<int>(out var selectedIndex) &&
            selectedIndex >= 0)
        {
            return selectedIndex;
        }

        var compiledIndex = ReadParameter(
            queueItem,
            "budget.accepted_candidate_index");
        return int.TryParse(compiledIndex, out var acceptedIndex) && acceptedIndex >= 0
            ? acceptedIndex
            : -1;
    }

    public static void StampSelectedQueueIndex(JsonObject queueItem, int selectedQueueIndex)
    {
        queueItem["selected_queue_index"] = selectedQueueIndex;
    }

    public static void StampSelectedQueueIdentity(
        JsonObject queueItem,
        string selectedCandidateId,
        int selectedQueueIndex)
    {
        queueItem["selected_queue_candidate_id"] = selectedCandidateId;
        StampSelectedQueueIndex(queueItem, selectedQueueIndex);
    }

    public static bool ShouldReleaseUnavailableContinuation(
        JsonObject? continuation,
        JsonObject? ranking)
    {
        if (!HasActiveContinuationFilterWithNoCandidate(
                continuation,
                ranking))
        {
            return false;
        }

        // Leave an unanswered question on the normal bounded no-progress path.
        // No other objective or snapshot can borrow this temporary hold.
        if (ReadString(continuation, "kind") == "social" &&
            ReadString(continuation, "option_id") is "social.talk_npc" or "social.gift_npc" &&
            ranking?["objective_continuation_filter"] is JsonObject filter &&
            JsonNode.DeepEquals(filter["objective"], continuation) &&
            ReadString(filter, "npc_question_state_hash") is { Length: > 0 } hash &&
            ranking["goal_resolution"] is JsonObject resolution &&
            ReadString(resolution, "source_state_hash") == hash)
            return false;

        return !IsMasterAnglerSourceBoundContinuation(continuation);
    }

    public static JsonObject? RelaxUnavailableMasterAnglerSourceVariant(
        JsonObject? continuation,
        JsonObject? ranking)
    {
        if (!HasActiveContinuationFilterWithNoCandidate(
                continuation,
                ranking) ||
            !IsMasterAnglerSourceBoundContinuation(continuation))
        {
            return null;
        }

        var relaxed = JsonNode.Parse(
            continuation!.ToJsonString())!.AsObject();
        foreach (var name in MasterAnglerSourceVariantContinuationNames)
        {
            relaxed.Remove(name);
        }
        return relaxed;
    }

    public static bool ShouldResumeContinuationOnNextIteration(
        JsonObject? continuation,
        int refreshedItemCount)
    {
        return continuation is not null && refreshedItemCount == 0;
    }

    private static bool HasActiveContinuationFilterWithNoCandidate(
        JsonObject? continuation,
        JsonObject? ranking)
    {
        return continuation is not null &&
            ranking?["objective_continuation_filter"] is JsonObject filter &&
            filter["active"]?.GetValue<bool>() == true &&
            filter["selected_candidate_count"]?.GetValue<int>() == 0;
    }

    private static bool IsMasterAnglerSourceBoundContinuation(
        JsonObject? continuation)
    {
        return string.Equals(
                ReadString(continuation, "kind"),
                "master_angler",
                StringComparison.Ordinal) &&
            MasterAnglerSourceVariantContinuationNames.Any(name =>
                !string.IsNullOrWhiteSpace(ReadString(continuation, name)));
    }

    private static bool IsMasterAnglerSourceVariantContinuationName(
        string name)
    {
        return MasterAnglerSourceVariantContinuationNames.Contains(
            name,
            StringComparer.Ordinal);
    }

    public static bool IsTrainingVerifiedExecution(JsonObject? execution) =>
        StardewAI.Contracts.Training.TrainingExecutionVerification.IsAcceptedProgress(
            ReadString(execution, "status"), ReadString(execution, "primitive_verification_status"),
            ReadString(execution, "option_id"));

    public static JsonObject? LastTrainingVerifiedCompletedSelectedCandidateStep(
        JsonObject? aggregateExecution)
    {
        if (aggregateExecution?["step_results"] is not JsonArray steps)
        {
            return IsTrainingVerifiedExecution(aggregateExecution) &&
                aggregateExecution?["selected_queue_candidate_completed"]?.GetValue<bool>() == true
                    ? aggregateExecution
                    : null;
        }

        return steps
            .OfType<JsonObject>()
            .GroupBy(
                EffectiveDecisionArtifactTracker.ReadCandidateId,
                StringComparer.Ordinal)
            .Where(group =>
                !string.IsNullOrWhiteSpace(group.Key) &&
                group.Last()["selected_queue_candidate_completed"]?.GetValue<bool>() == true &&
                group.All(step =>
                    IsTrainingVerifiedExecution(step) &&
                    step["after_snapshot_fresh"]?.GetValue<bool>() == true))
            .Select(group => group.Last())
            .LastOrDefault();
    }

    public static JsonObject? ReadSocialContinuation(JsonObject? queueItem)
    {
        var continuation = ReadObjectiveContinuation(queueItem);
        return string.Equals(ReadString(continuation, "kind"), "social", StringComparison.Ordinal)
            ? continuation
            : null;
    }

}
