using System.Text.Json;
using StardewAI.Contracts.Execution;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class NativeExecutionActionSourceReader
{
    private static bool HasSingleCompiledMechanicalCandidate(
        SmallModelPlanEnvelope plan, ActionQueueEnvelope queue, JsonElement evidence)
    {
        var count = evidence.GetProperty("selected_candidate_count").GetInt32();
        if (count == 1) return true;
        // Refresh counts legal endpoints before max_candidates=1 is compiled.
        // Multiple alternatives are not multiple executed objectives.
        var audit = plan.CandidateAudit;
        if (count <= 1 || audit.Length != count ||
            audit.Any(row => string.IsNullOrWhiteSpace(row.CandidateId)) ||
            audit.Select(row => row.CandidateId).Distinct(StringComparer.Ordinal).Count() != count)
            return false;
        var accepted = audit.Where(row => row.Decision == "accepted").ToArray();
        if (accepted.Length != 1 || plan.Steps.Length == 0) return false;
        var expected = "candidate_id:" + accepted[0].CandidateId;
        var stepIds = plan.Steps.Select(step => step.StepId).ToHashSet(StringComparer.Ordinal);
        return plan.Steps.All(step => step.Preconditions.Where(value =>
                value.StartsWith("candidate_id:", StringComparison.Ordinal)).SequenceEqual(new[] { expected })) &&
            queue.Items.All(item => stepIds.Contains(item.SourceActionId));
    }
}
