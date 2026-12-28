using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;

namespace StardewAI.LiveTrainingLoop;

public sealed partial class CropTeacherManagedSeedOwner
{
    // Planning metadata only: a rejected refresh does not advance the owner, complete
    // the work, or suppress its objective in a later decision on the same day.
    internal async Task SaveDailyRouteReleaseAsync(CropTeacherDailyDecisionReference decision,
        string planPath, string queuePath, string evidencePath)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            RequireDailyDecisionHead();
            var release = new JsonObject
            {
                ["schema_version"] = "managed_daily_route_release.v1", ["decision_sha256"] = decision.Sha256,
                ["owner_anchor_sequence"] = lastAcceptedOperation?.Sequence, ["owner_anchor_sha256"] = lastAcceptedHash,
                ["plan_path"] = planPath, ["plan_sha256"] = HashFile(planPath),
                ["queue_path"] = queuePath, ["queue_sha256"] = HashFile(queuePath),
                ["evidence_path"] = evidencePath, ["evidence_sha256"] = HashFile(evidencePath)
            };
            _ = ReadDailyDecisionReference(decision, ReadAcceptedPlanningCertificates().ToArray(), release);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(release.ToJsonString(JsonOptions)))).ToLowerInvariant();
            var path = decision.Path + ".release-" + hash;
            await SaveAsync(path, release).ConfigureAwait(false);
            if (HashFile(path) != hash) throw new InvalidDataException("Daily release writer changed its immutable body.");
            TrackFrontier(path);
            ValidateState();
        }
        finally { gate.Release(); }
    }

    private IReadOnlySet<string> ReadDailyRouteReleases(CropTeacherManagedDailyDecision decision, SelectedQueueDecisionLease lease,
        (int Sequence, string Path, string Hash, JsonObject Certificate)[] history, int decisionAnchor, JsonObject? proposed)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var prefix = Path.GetFileName(decision.Reference.Path) + ".release-";
        foreach (var path in Directory.EnumerateFiles(options.EvidenceDirectory, prefix + "*"))
            Check(ReadBoundPlanningRecord(path, Path.GetFileName(path)[prefix.Length..]));
        if (proposed is not null) Check(proposed);
        return ids;

        void Check(JsonObject record)
        {
            var anchor = record["owner_anchor_sequence"]?.GetValue<int>() ?? 0;
            // Reopening replays each admission against its then-accepted prefix.
            // A later rejection cannot retrospectively veto the trip that led to it.
            if (rebuildingIndex && anchor > history.Length) return;
            if (Text(record, "schema_version") != "managed_daily_route_release.v1" ||
                Text(record, "decision_sha256") != decision.Reference.Sha256 || anchor <= decisionAnchor ||
                anchor > history.Length || history[anchor - 1].Hash != Text(record, "owner_anchor_sha256"))
                throw new InvalidDataException("Daily release lost its original decision or accepted anchor.");

            var certificate = history[anchor - 1].Certificate;
            var source = StoredPath(certificate, "after_snapshot_path");
            var inputs = new CropSeedRuntimeArtifacts(new Dictionary<string, string> { [source] = Text(certificate, "after_snapshot_sha256") });
            var snapshot = inputs.Read<SnapshotEnvelope>(source);
            var plan = ReadBoundPlanningRecord(StoredPath(record, "plan_path"), Text(record, "plan_sha256"));
            var queue = ReadBoundPlanningRecord(StoredPath(record, "queue_path"), Text(record, "queue_sha256"));
            var evidence = ReadBoundPlanningRecord(StoredPath(record, "evidence_path"), Text(record, "evidence_sha256"));
            var selected = lease.CandidateAt(evidence["selected_queue_index"]!.GetValue<int>());
            var id = selected.CandidateId;
            if (snapshot.SaveId.Value != saveId || snapshot.PlayerId.Value != playerId ||
                SnapshotInt(snapshot, "time", "total_days") != decision.TotalDay ||
                Text(evidence, "joint_candidate_disposition") != "route_window_released" ||
                evidence["selection_locked"]?.GetValue<bool>() != true || evidence["policy_model_invoked"]?.GetValue<bool>() != false ||
                evidence["native_dispatch_performed"]?.GetValue<bool>() != false || evidence["selected_candidate_completed"]?.GetValue<bool>() != false ||
                evidence["shared_source_return_required"]?.GetValue<bool>() != false || Text(evidence, "goal_id") != decision.GoalId ||
                !SamePath(StoredPath(evidence, "decision_snapshot_path"), decision.SourceSnapshotPath) ||
                !SamePath(StoredPath(evidence, "decision_plan_path"), decision.PlanPath) ||
                !SamePath(StoredPath(evidence, "decision_ranking_path"), decision.RankingPath) ||
                Text(evidence, "selected_candidate_id") != id || Text(evidence, "selected_option_id") != selected.OptionId ||
                decision.OwnedCandidateIds.Contains(id, StringComparer.Ordinal) || decision.CompletedForeignCandidateIds.Contains(id) ||
                decision.ContactArrivals.ContainsKey(id) ||
                !QueueReplanFilter.MatchesBlockedManagedRoute(selected, decision.ForeignObjectiveContinuations,
                    !SamePath(decision.SourceSnapshotPath, source), snapshot.StateHash, evidence, plan, queue) || !ids.Add(id))
                throw new InvalidDataException("Daily release does not match the accepted trip and its blocked refresh.");
            inputs.Validate();
        }
    }
}
