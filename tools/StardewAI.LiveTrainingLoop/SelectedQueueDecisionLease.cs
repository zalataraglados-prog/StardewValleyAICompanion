using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;

namespace StardewAI.LiveTrainingLoop;

public sealed record SelectedQueueCandidateLock(
    int QueueIndex,
    string CandidateId,
    string OptionId,
    JsonObject RankedCandidate,
    JsonObject? ObjectiveContinuation)
{
    internal bool BoundToSourceGoal { get; init; }
    internal bool ExactLocalContact { get; init; }
    internal string? HeldScheduleLeg { get; init; }
    internal SmallModelPlanEnvelope? GateWork { get; init; }
}

public sealed class SelectedQueueDecisionLease
{
    private readonly IReadOnlyDictionary<int, SelectedQueueCandidateLock> byIndex;

    private SelectedQueueDecisionLease(SelectedQueueCandidateLock[] candidates)
    {
        Candidates = candidates;
        byIndex = candidates.ToDictionary(candidate => candidate.QueueIndex);
    }

    public IReadOnlyList<SelectedQueueCandidateLock> Candidates { get; }
    public IReadOnlyList<JsonObject> CounterSales { get; private init; } = Array.Empty<JsonObject>();

    public SelectedQueueCandidateLock CandidateAt(int queueIndex)
    {
        return byIndex.TryGetValue(queueIndex, out var candidate)
            ? candidate
            : throw new InvalidOperationException(
                "selected queue decision is missing candidate index " + queueIndex);
    }

    public static SelectedQueueDecisionLease Load(
        string compiledQueuePath,
        string rankingPath)
    {
        if (string.IsNullOrWhiteSpace(compiledQueuePath) ||
            string.IsNullOrWhiteSpace(rankingPath))
        {
            throw new InvalidOperationException(
                "selected queue decision artifact paths are required");
        }

        var queue = JsonNode.Parse(File.ReadAllText(compiledQueuePath))?.AsObject()
            ?? throw new InvalidOperationException(
                "selected queue decision compiled queue is invalid");
        var ranking = JsonNode.Parse(File.ReadAllText(rankingPath))?.AsObject()
            ?? throw new InvalidOperationException(
                "selected queue decision ranking is invalid");
        return Create(queue, ranking);
    }

    public static SelectedQueueDecisionLease Create(
        JsonObject compiledQueue,
        JsonObject ranking)
    {
        // A fresh endpoint can have a different ID. Keep the original goal
        // binding with the lock, not with the newly materialized quote.
        var bound = ranking["goal_resolution"] is JsonObject resolution &&
            ReadString(resolution, "status") == "resolved" &&
            ReadString(resolution, "source_state_hash") is { Length: > 0 } source &&
            source == ReadString(compiledQueue, "state_hash")
            ? resolution["bound_candidate_ids"] as JsonArray : null;
        var rankedCandidates = (ranking["ranked_event_candidates"] as JsonArray)?
            .Select(node => node as JsonObject)
            .Where(candidate => candidate is not null)
            .Cast<JsonObject>()
            .ToArray() ?? Array.Empty<JsonObject>();
        var rankedById = rankedCandidates
            .Where(candidate => !string.IsNullOrWhiteSpace(
                ReadString(candidate, "candidate_id")))
            .GroupBy(candidate => ReadString(candidate, "candidate_id"), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        var selected = ((compiledQueue["items"] as JsonArray)?
                .Select(node => node as JsonObject)
                .Where(item => item is not null)
                .Cast<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            .Select(item => new
            {
                Item = item,
                QueueIndex = QueueReplanFilter.ReadAcceptedCandidateIndex(item),
                CandidateId = EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(item)
            })
            .Where(row => row.QueueIndex >= 0 && !string.IsNullOrWhiteSpace(row.CandidateId))
            .GroupBy(row => row.QueueIndex)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var candidateIds = group
                    .Select(row => row.CandidateId)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (candidateIds.Length != 1)
                {
                    throw new InvalidOperationException(
                        "selected queue index maps to multiple high-level candidates");
                }

                var candidateId = candidateIds[0];
                if (!rankedById.TryGetValue(candidateId, out var matches) ||
                    matches.Length != 1)
                {
                    throw new InvalidOperationException(
                        "selected queue candidate is absent or ambiguous in original ranking: " +
                        candidateId);
                }

                var objectiveContinuations = group
                    .Select(row =>
                        QueueReplanFilter.ReadObjectiveContinuation(row.Item))
                    .Where(value => value is not null)
                    .Cast<JsonObject>()
                    .GroupBy(
                        value => value.ToJsonString(),
                        StringComparer.Ordinal)
                    .Select(values => values.First())
                    .ToArray();
                if (objectiveContinuations.Length > 1)
                {
                    if (!QueueReplanFilter.IsBoundShopVisit(group.Select(row => row.Item).ToArray(), matches[0]))
                        throw new InvalidOperationException(
                            "selected queue index maps to multiple objective continuations");
                    objectiveContinuations = [objectiveContinuations[0]];
                }
                return new SelectedQueueCandidateLock(
                    group.Key,
                    candidateId,
                    ReadString(matches[0], "option_id"),
                    Clone(matches[0]),
                    CloneNullable(objectiveContinuations.SingleOrDefault()))
                {
                    BoundToSourceGoal = bound?.Any(id => id is JsonValue value &&
                        value.TryGetValue<string>(out var originalId) && originalId == candidateId) == true
                };
            })
            .ToArray();

        if (selected.Length == 0)
        {
            throw new InvalidOperationException(
                "selected queue decision contains no accepted high-level candidates");
        }

        for (var index = 0; index < selected.Length; index++)
        {
            if (selected[index].QueueIndex != index)
            {
                throw new InvalidOperationException(
                    "selected queue candidate order is not contiguous");
            }
        }

        return new SelectedQueueDecisionLease(selected)
        {
            CounterSales = selected.Length == 1 && selected[0].OptionId == "economy.sell_items"
                ? QueueReplanFilter.BoundCounterSales(ranking, selected[0], rankedById)
                : Array.Empty<JsonObject>()
        };
    }

    public static SelectedQueueDecisionLease CreateFromPlan(SmallModelPlanEnvelope plan, JsonObject ranking)
    {
        if (plan.SourceModel != "StardewAI.Core.Training.DailyPlanCompiler" || plan.PlanType != "daily_candidate_plan")
            throw new InvalidDataException("A selected daily decision requires the original compiler plan.");
        // Adapt only selection annotations to the existing readers; this is not an executable queue.
        var items = new JsonArray(plan.Steps.Select(step => (JsonNode)new JsonObject
        {
            ["option_id"] = step.Kind is "buy_shop_item" or "close_menu" ? "executor." + step.Kind : null,
            ["normalized_command"] = new JsonObject
            {
                ["parameters"] = new JsonArray(step.Parameters.Select(parameter => (JsonNode)new JsonObject
                    { ["name"] = parameter.Name, ["value"] = parameter.Value })
                    .Concat(step.Preconditions.Select(value => (JsonNode)new JsonObject
                        { ["name"] = "precondition", ["value"] = value })).ToArray())
            }
        }).ToArray());
        if (items.OfType<JsonObject>().Any(item => QueueReplanFilter.ReadAcceptedCandidateIndex(item) < 0 ||
            string.IsNullOrWhiteSpace(EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(item))))
            throw new InvalidDataException("Daily decision steps lost their selected candidate annotations.");
        var lease = Create(new JsonObject { ["state_hash"] = plan.StateHash, ["items"] = items }, ranking);
        if (plan.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is [var work] &&
            work.Reasons.Contains(StardewAI.Core.Training.DailyPlanCompiler.SocialGateWork))
        {
            if (lease.Candidates is not [var job] || job.CandidateId != work.CandidateId || job.ObjectiveContinuation is not null)
                throw new InvalidDataException("Pre-departure work requires one local selection.");
            return new SelectedQueueDecisionLease([job with { GateWork = plan }]);
        }
        SelectedQueueCandidateLock[]? bound = null;
        // Local interactions need a typed cursor like an incoming route when
        // the managed owner yields just the approach. Never infer one for a walk alone.
        for (var i = 1; i < plan.Steps.Length; i++)
        {
            if (plan.Steps[i].Kind is not ("social_interact" or "quest_npc_interact" or "transfer_material")) continue;
            var transfer = plan.Steps[i].Kind == "transfer_material";
            var previous = plan.Steps[i - 1];
            var index = QueueReplanFilter.ReadAcceptedCandidateIndex(items[i]!.AsObject());
            var sameChoice = index == QueueReplanFilter.ReadAcceptedCandidateIndex(items[i - 1]!.AsObject());
            // SharesTransferStand can omit the next choice's walk, never its separate stack identity.
            var sharedStand = transfer && !sameChoice && previous.Kind == "transfer_material";
            if (!sharedStand && (previous.Kind != "move_to_tile" || !sameChoice) ||
                lease.CandidateAt(index).ObjectiveContinuation is not null) continue;
            var objective = transfer
                ? QueueReplanFilter.ManagedTransferObjective(lease.CandidateAt(index).RankedCandidate,
                    sharedStand ? null : previous, plan.Steps[i])
                : QueueReplanFilter.LocalContactObjective(items[i]!.AsObject(), lease.CandidateAt(index).OptionId);
            if (objective is null) continue;
            bound ??= lease.Candidates.ToArray();
            bound[index] = bound[index] with { ObjectiveContinuation = objective, ExactLocalContact = !transfer };
        }
        return bound is null ? lease : new SelectedQueueDecisionLease(bound);
    }

    private static JsonObject Clone(JsonObject value) =>
        JsonNode.Parse(value.ToJsonString())!.AsObject();

    private static JsonObject? CloneNullable(JsonObject? value) =>
        value is null ? null : Clone(value);

    private static string ReadString(JsonObject value, string propertyName)
    {
        return value[propertyName] is JsonValue jsonValue &&
            jsonValue.TryGetValue<string>(out var result)
                ? result
                : string.Empty;
    }
}

public static class SelectedQueueCandidateMatcher
{
    public static JsonArray FilterMaterializedCandidates(
        JsonArray materializedCandidates,
        SelectedQueueCandidateLock selected)
    {
        if (selected.ObjectiveContinuation is not null && !selected.ExactLocalContact)
        {
            return QueueReplanFilter.FilterRankedCandidates(
                materializedCandidates,
                selected.ObjectiveContinuation);
        }

        var exact = materializedCandidates
            .Select(node => node as JsonObject)
            .Where(candidate => candidate is not null &&
                string.Equals(
                    ReadString(candidate, "candidate_id"),
                    selected.CandidateId,
                    StringComparison.Ordinal))
            .Select(candidate => JsonNode.Parse(candidate!.ToJsonString()))
            .ToArray();
        return new JsonArray(exact);
    }

    private static string ReadString(JsonObject? value, string propertyName)
    {
        return value?[propertyName] is JsonValue jsonValue &&
            jsonValue.TryGetValue<string>(out var result)
                ? result
                : string.Empty;
    }
}
