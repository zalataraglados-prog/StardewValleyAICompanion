using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Contracts.State;

namespace StardewAI.Core.Training;

public sealed class StructuredPolicyRanker
{
    private readonly StructuredPolicyCheckpointStore checkpointStore;
    private readonly PolicyTrainingAdmissionFilter admissionFilter;

    public StructuredPolicyRanker()
        : this(new StructuredPolicyCheckpointStore(), new PolicyTrainingAdmissionFilter())
    {
    }

    public StructuredPolicyRanker(
        StructuredPolicyCheckpointStore checkpointStore,
        PolicyTrainingAdmissionFilter admissionFilter)
    {
        this.checkpointStore = checkpointStore;
        this.admissionFilter = admissionFilter;
    }

    public PolicyEventCandidatePrediction[] Rank(
        StructuredPolicyCheckpointEnvelope checkpoint,
        FeatureVector stateFeatures,
        IReadOnlyList<PolicyEventCandidatePrediction> candidates,
        SnapshotEnvelope? snapshot = null)
    {
        checkpointStore.Validate(checkpoint);
        var result = Prepare(stateFeatures, candidates, snapshot, checkpoint.CheckpointId, false, out var eligible);
        foreach (var candidate in eligible)
        {
            var encoded = StructuredPolicyFeatureEncoder.Encode(stateFeatures, candidate, checkpoint.Model);
            SetScore(candidate, Dot(checkpoint.Model.Weights, encoded));
        }
        return Order(result);
    }

    public async Task<PolicyEventCandidatePrediction[]> RankExperimentalAsync(
        string source, FeatureVector state, IReadOnlyList<PolicyEventCandidatePrediction> candidates,
        SnapshotEnvelope snapshot,
        Func<StudentAction[], Task<double[]>> score)
    {
        var result = Prepare(state, candidates, snapshot, source, true, out var admitted);
        if (admitted.Length > 0)
        {
            if (admitted.Any(c => string.IsNullOrWhiteSpace(c.CandidateId)) ||
                admitted.Select(c => c.CandidateId).Distinct(StringComparer.Ordinal).Count() != admitted.Length)
                throw new InvalidOperationException("Expected distinct candidate identifiers.");
            var scores = await score(admitted.Select(c => StructuredPolicyFeatureEncoder.ProjectAction(state, c)).ToArray());
            if (scores.Length != admitted.Length)
                throw new InvalidOperationException("Incomplete candidate scores.");
            for (var i = 0; i < scores.Length; i++)
                SetScore(admitted[i], scores[i]);
        }
        return Order(result);
    }

    private PolicyEventCandidatePrediction[] Prepare(FeatureVector stateFeatures,
        IReadOnlyList<PolicyEventCandidatePrediction> candidates, SnapshotEnvelope? snapshot, string source, bool experimental,
        out PolicyEventCandidatePrediction[] eligible)
    {
        if (stateFeatures is null)
            throw new ArgumentNullException(nameof(stateFeatures));
        var effectiveAdmission = snapshot is null
            ? admissionFilter.ForState(stateFeatures) : admissionFilter.ForSnapshot(snapshot);
        var admitted = new HashSet<string>(effectiveAdmission.Allowlist, StringComparer.Ordinal);
        var result = candidates.Select(Clone).ToArray();
        var ready = new List<PolicyEventCandidatePrediction>();
        foreach (var candidate in result)
        {
            candidate.ModelScore = null;
            candidate.PolicyModelSource = source;
            if (IsNativeSaveBoundary(candidate) && (experimental || !admitted.Contains(candidate.OptionId)))
            {
                candidate.PolicyModelSource = "control_plane.native_save_boundary";
                continue;
            }
            if (!admitted.Contains(candidate.OptionId))
            {
                candidate.Available = false;
                candidate.BlockReasons = (candidate.BlockReasons ?? Array.Empty<string>())
                    .Append(PolicyTrainingAdmissionFilter.OptionNotAdmittedReason)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
            }
            else if (candidate.Available)
                ready.Add(candidate);
        }
        eligible = ready.ToArray();
        return result;
    }

    private static void SetScore(PolicyEventCandidatePrediction candidate, double score)
    {
        if (!double.IsFinite(score))
            throw new InvalidOperationException("Structured policy produced a non-finite score.");
        candidate.ModelScore = Math.Round(score, 8);
        candidate.Score = candidate.ModelScore.Value;
    }

    private static PolicyEventCandidatePrediction[] Order(PolicyEventCandidatePrediction[] result)
    {
        var ordered = result
            .OrderByDescending(candidate => candidate.Available && candidate.ModelScore.HasValue)
            .ThenByDescending(candidate => candidate.ModelScore ?? double.MinValue)
            .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
            .ToArray();
        for (var index = 0; index < ordered.Length; index++)
            ordered[index].Rank = index + 1;
        return ordered;
    }

    private static bool IsNativeSaveBoundary(PolicyEventCandidatePrediction candidate) =>
        candidate.Available &&
        string.Equals(candidate.OptionId, "recovery.stabilize_day", StringComparison.Ordinal) &&
        (candidate.Parameters ?? Array.Empty<SmallModelActionParameter>()).Any(parameter =>
            string.Equals(parameter.Name, "control_plane.native_save_boundary", StringComparison.Ordinal) &&
            string.Equals(parameter.Value, "true", StringComparison.OrdinalIgnoreCase));

    public PolicyPredictionEnvelope Summarize(
        StructuredPolicyCheckpointEnvelope checkpoint,
        IReadOnlyList<PolicyEventCandidatePrediction> candidates) =>
        Summarize(checkpoint.CheckpointId, candidates, "structured_policy_checkpoint");

    public PolicyPredictionEnvelope Summarize(string source,
        IReadOnlyList<PolicyEventCandidatePrediction> candidates, string evidence)
    {
        var options = candidates
            .Where(candidate => candidate.Available && candidate.ModelScore.HasValue)
            .GroupBy(candidate => candidate.OptionId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(candidate => candidate.ModelScore)
                .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal).First())
            .OrderByDescending(candidate => candidate.ModelScore)
            .ThenBy(candidate => candidate.OptionId, StringComparer.Ordinal)
            .Select((candidate, index) => new PolicyOptionPrediction
            {
                OptionId = candidate.OptionId,
                Rank = index + 1,
                Score = candidate.ModelScore!.Value,
                ExpectedReward = candidate.ExpectedReward,
                Evidence = evidence
            })
            .ToArray();
        return new PolicyPredictionEnvelope
        {
            Source = source,
            RankedOptions = options,
            Audit = new PolicyPredictionAudit
            {
                Predictor = "StardewAI.Core.Training.StructuredPolicyRanker",
                Policy = evidence == "experimental_student" ? "Experimental scores only rerank admitted candidates." :
                    "The checkpoint only reranks complete evidence-admitted candidates; deterministic authorities retain candidate generation, constraints, compilation and execution."
            }
        };
    }

    private static PolicyEventCandidatePrediction Clone(PolicyEventCandidatePrediction candidate) =>
        JsonSerializer.Deserialize<PolicyEventCandidatePrediction>(
            JsonSerializer.Serialize(candidate, JsonOptions), JsonOptions)
        ?? throw new InvalidOperationException("Policy event candidate clone failed.");

    private static double Dot(double[] left, double[] right)
    {
        var result = 0d;
        for (var index = 0; index < left.Length; index++)
            result += left[index] * right[index];
        return result;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
