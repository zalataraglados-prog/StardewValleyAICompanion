using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    public static QueueReplanDecision DecideAfterExecution(
        string executionStatus,
        bool continueAfterBlocked,
        bool useDailyPlan,
        bool hasExecutorOverride,
        bool afterSnapshotFresh,
        bool canAttemptMoreItems,
        bool requiresFreshSnapshotReplan,
        bool objectiveContinuationCompleted = false,
        bool hasPendingCounterSale = false)
    {
        var continuable = IsContinuableExecutionStatus(executionStatus);
        if (continuable)
        {
            var continueAtCounter = objectiveContinuationCompleted && hasPendingCounterSale && executionStatus == "applied";
            if (objectiveContinuationCompleted && !continueAtCounter)
            {
                return new QueueReplanDecision(
                    false,
                    false,
                    false,
                    "selected_queue_candidate_completed_continue_in_order");
            }
            if (!requiresFreshSnapshotReplan && !continueAtCounter)
            {
                return new QueueReplanDecision(false, false, false, "continuable_execution");
            }
            if (!useDailyPlan || hasExecutorOverride)
            {
                return new QueueReplanDecision(
                    false,
                    false,
                    false,
                    "non_daily_plan_fresh_snapshot_replan_not_applicable");
            }
            if (!afterSnapshotFresh)
            {
                return new QueueReplanDecision(false, true, false, "stale_after_snapshot");
            }
            if (!canAttemptMoreItems)
            {
                return new QueueReplanDecision(
                    false,
                    true,
                    false,
                    "max_queue_item_attempts_reached");
            }

            return new QueueReplanDecision(
                true,
                false,
                true,
                "continuable_execution_requires_fresh_snapshot_replan");
        }

        if (!continueAfterBlocked)
        {
            return new QueueReplanDecision(false, true, false, "continue_after_blocked_disabled");
        }

        if (!useDailyPlan || hasExecutorOverride)
        {
            return new QueueReplanDecision(false, false, false, "non_daily_plan_continue_after_blocked");
        }

        if (!afterSnapshotFresh)
        {
            return new QueueReplanDecision(false, true, false, "stale_after_snapshot");
        }

        if (!canAttemptMoreItems)
        {
            return new QueueReplanDecision(false, true, false, "max_queue_item_attempts_reached");
        }

        return new QueueReplanDecision(true, false, true, "blocked_continue_after_fresh_after_snapshot");
    }

    public static bool RequiresFreshSnapshotReplan(JsonObject? queueItem)
    {
        if (queueItem?["normalized_command"]?["parameters"] is not JsonArray parameters)
        {
            return false;
        }

        foreach (var node in parameters)
        {
            if (node is not JsonObject parameter)
            {
                continue;
            }

            var name = ReadString(parameter, "name");
            var value = ReadString(parameter, "value");
            if ((string.Equals(
                     name,
                     "fresh_snapshot_replan_required",
                     StringComparison.Ordinal) ||
                 string.Equals(
                     name,
                     "compiler_context.fresh_snapshot_replan_required",
                     StringComparison.Ordinal)) &&
                string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(name, "expected_effect", StringComparison.Ordinal) &&
                value.Contains(
                    "fresh_snapshot_replan_required=true",
                    StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string SemanticQueueItemKey(JsonObject item)
    {
        var optionId = ReadString(item, "option_id");
        var command = item["normalized_command"]?.AsObject();
        var commandType = ReadString(command, "command_type");
        var parameters = command?["parameters"]?.AsArray()
            .Select(node => node?.AsObject())
            .Where(parameter => parameter is not null)
            .Cast<JsonObject>()
            .Select(parameter => new
            {
                Name = ReadString(parameter, "name"),
                Value = ReadString(parameter, "value")
            })
            .Where(parameter => !string.IsNullOrWhiteSpace(parameter.Name))
            .Where(parameter => !NonSemanticParameterNames.Contains(parameter.Name))
            .Where(parameter => !parameter.Name.StartsWith("compiler_context.", StringComparison.Ordinal))
            .Where(parameter => !parameter.Name.StartsWith("budget.", StringComparison.Ordinal))
            .OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
            .ThenBy(parameter => parameter.Value, StringComparer.Ordinal)
            .Select(parameter => parameter.Name + "=" + parameter.Value)
            .ToArray() ?? Array.Empty<string>();
        var steps = command?["steps"]?.AsArray()
            .Select(node => node?.AsObject())
            .Where(step => step is not null)
            .Cast<JsonObject>()
            .Select(step => ReadString(step, "step_type") + ":" + ReadString(step, "target"))
            .Where(value => value != ":")
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray() ?? Array.Empty<string>();

        return optionId + "|" + commandType + "|params:" + string.Join(";", parameters) + "|steps:" + string.Join(";", steps);
    }

    private static string ReadString(JsonObject? obj, string propertyName)
    {
        return obj is not null && obj.TryGetPropertyValue(propertyName, out var value) && value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var result)
            ? result
            : string.Empty;
    }

    private static string ReadSnapshotField(JsonObject? section, string fieldName)
    {
        if (section?[fieldName] is not JsonObject field || field["value"] is not JsonValue value)
        {
            return string.Empty;
        }

        return value.TryGetValue<string>(out var text)
            ? text
            : value.TryGetValue<int>(out var number)
                ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty;
    }

    private static bool MatchesContinuation(JsonObject candidate, JsonObject continuation) =>
        ReadString(continuation, "kind") == ManagedTransfer
            ? JsonNode.DeepEquals(continuation, ManagedTransferObjective(candidate))
            : StardewAI.Core.Training.DailyObjectiveFilter.MatchesContinuation(candidate, continuation);

    private static string ReadCandidateParameter(JsonObject candidate, string name)
    {
        var parameters = candidate["parameters"]?.AsArray();
        if (parameters is null)
        {
            return string.Empty;
        }

        var parameter = parameters
            .Select(node => node?.AsObject())
            .FirstOrDefault(value => value is not null && string.Equals(ReadString(value, "name"), name, StringComparison.Ordinal));
        return ReadString(parameter, "value");
    }

    private static string ReadParameter(JsonObject? queueItem, string name)
    {
        var parameters = queueItem?["normalized_command"]?["parameters"]?.AsArray();
        if (parameters is null)
        {
            return string.Empty;
        }

        var parameter = parameters
            .Select(node => node?.AsObject())
            .FirstOrDefault(value => value is not null && string.Equals(ReadString(value, "name"), name, StringComparison.Ordinal));
        return ReadString(parameter, "value");
    }

    public static bool IsContinuableExecutionStatus(string status)
    {
        return string.Equals(status, "applied", StringComparison.Ordinal) ||
            string.Equals(status, "no_op", StringComparison.Ordinal);
    }

    public static bool CompletesSelectedQueueCandidate(
        string executionStatus,
        JsonObject? activeObjectiveContinuation,
        string selectedCandidateId,
        string nextCandidateId)
    {
        return IsContinuableExecutionStatus(executionStatus) &&
            activeObjectiveContinuation is null &&
            (string.IsNullOrWhiteSpace(nextCandidateId) ||
             !string.Equals(
                 nextCandidateId,
                 selectedCandidateId,
                 StringComparison.Ordinal));
    }
}

public readonly struct QueueReplanDecision
{
    public QueueReplanDecision(bool shouldReplan, bool shouldStop, bool shouldFilterRegeneratedQueue, string reason)
    {
        ShouldReplan = shouldReplan;
        ShouldStop = shouldStop;
        ShouldFilterRegeneratedQueue = shouldFilterRegeneratedQueue;
        Reason = reason;
    }

    public bool ShouldReplan { get; }
    public bool ShouldStop { get; }
    public bool ShouldFilterRegeneratedQueue { get; }
    public string Reason { get; }
}
