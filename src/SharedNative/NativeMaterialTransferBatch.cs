using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;

namespace StardewAI.SharedNative;

internal static class NativeMaterialTransferBatch
{
    // A lease or custody transfer needs its own fresh acknowledgement before the next dispatch.
    internal static bool Compatible(TrainingExecutionRequest head, MaterialTransferBatch batch)
    {
        if (head.ExecutionMode != "training_singleplayer" || head.MaterialTransferIntent is not { } first ||
            string.IsNullOrWhiteSpace(head.RunId) || string.IsNullOrWhiteSpace(head.SaveIsolationPath) ||
            string.IsNullOrWhiteSpace(head.LocationId) || !head.TargetTileX.HasValue || !head.TargetTileY.HasValue ||
            !head.StandTileX.HasValue || !head.StandTileY.HasValue ||
            string.IsNullOrWhiteSpace(first.SourceNodeId) || string.IsNullOrWhiteSpace(first.DestinationNodeId) ||
            first.SourceNodeId == first.DestinationNodeId ||
            string.IsNullOrWhiteSpace(head.QueueId) || string.IsNullOrWhiteSpace(head.BeforeStateHash) ||
            batch.Following is not { Length: > 0 and <= 35 } ||
            batch.DispatchChecks is not { Length: > 0 } checks || checks.Length != batch.Following.Length + 1 ||
            checks[0] is null || string.IsNullOrWhiteSpace(checks[0].CurrentLedgerId)) return false;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var slots = new HashSet<int>();
        var stacks = new HashSet<(string, int)>();
        for (var i = 0; i < checks.Length; i++)
        {
            var row = i == 0 ? head : batch.Following[i - 1];
            var check = checks[i];
            if (row is null || row.OptionId != "executor.transfer_material" ||
                row.RunId != head.RunId || row.ExecutionMode != head.ExecutionMode || row.Actor != head.Actor ||
                row.QueueId != head.QueueId || row.BeforeStateHash != head.BeforeStateHash ||
                row.SourcePlanningOptionId != head.SourcePlanningOptionId ||
                row.SaveIsolationPath != head.SaveIsolationPath || row.LocationId != head.LocationId ||
                row.TargetTileX != head.TargetTileX || row.TargetTileY != head.TargetTileY ||
                row.StandTileX != head.StandTileX || row.StandTileY != head.StandTileY ||
                row.ActionOriginObservationScopeId is not null || row.FixtureMaterialTransferProfile is not null ||
                i > 0 && row.MaterialTransferBatch is not null ||
                string.IsNullOrWhiteSpace(row.QueueItemId) || !ids.Add(row.QueueItemId) ||
                check is not { Ready: true, Status: "not_applicable", RequiredLedgerRevision: null,
                    BlockingReasons.Length: 0 } || !string.IsNullOrEmpty(check.RequiredLedgerId) ||
                check.CurrentLedgerId != checks[0].CurrentLedgerId || check.CurrentLedgerRevision != checks[0].CurrentLedgerRevision ||
                check.QueueId != row.QueueId || check.QueueItemId != row.QueueItemId ||
                check.StateHash != row.BeforeStateHash || check.OptionId != row.OptionId ||
                row.MaterialTransferIntent is not { SchemaVersion: "material_transfer_intent.v1" } intent ||
                intent.SourceNodeId != first.SourceNodeId || intent.DestinationNodeId != first.DestinationNodeId ||
                intent.SourceSlotIndex < 0 || !slots.Add(intent.SourceSlotIndex) ||
                string.IsNullOrWhiteSpace(intent.QualifiedItemId) || intent.Quality < 0 ||
                !stacks.Add((intent.QualifiedItemId, intent.Quality)) ||
                intent.Quantity <= 0 || intent.Quantity > intent.ExpectedSourceStack ||
                row.MaterialTransferProjection is not { Status: "projected", SchemaVersion: "material_transfer_projection.v1",
                    BlockingReasons.Length: 0 } projection ||
                projection.SourceStackAfter != intent.ExpectedSourceStack - intent.Quantity ||
                projection.DestinationQuantityBefore < 0 ||
                projection.DestinationQuantityAfter != (long)projection.DestinationQuantityBefore + intent.Quantity)
                return false;
        }
        return true;
    }

    internal static TrainingExecutionResult Settle(TrainingExecutionRequest head, List<TrainingExecutionResult> rows,
        bool released)
    {
        var complete = rows.Count == head.MaterialTransferBatch!.Following.Length + 1;
        var reasons = rows.SelectMany(r => r.BlockReasons).Distinct().ToList();
        if (!complete) reasons.Add("material_transfer_batch_tail_not_attempted");
        if (!released) reasons.Add("material_transfer_native_lock_release_timeout");
        var success = complete && released && rows.All(r => r.Status == "applied" &&
            r.PrimitiveVerificationStatus == "verified" && r.MaterialTransferNativeMenuOpened == true);
        if (!success && reasons.Count == 0) reasons.Add("material_transfer_batch_incomplete");
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            // Sharing the menu is not a second open. Final release is observed only at the boundary.
            row.MaterialTransferNativeLockReleased = released;
            row.ObservedEffect += $";menu_session={(i == 0 ? "first" : "continued")};session_lock_released={released}";
            if (!released && row.Status == "applied")
            {
                row.Status = row.PrimitiveVerificationStatus = "blocked";
                row.BlockReasons = row.PrimitiveVerificationReasons = new[] { "material_transfer_native_lock_release_timeout" };
            }
        }
        return new TrainingExecutionResult
        {
            RunId = head.RunId, QueueId = head.QueueId, QueueItemId = head.QueueItemId,
            BeforeStateHash = head.BeforeStateHash, OptionId = head.OptionId, FeedbackAvailable = true,
            PrimitiveKind = "transfer_material_batch", Status = success ? "applied" : "blocked",
            PrimitiveVerificationStatus = success ? "verified" : "blocked",
            BlockReasons = reasons.Distinct().ToArray(), PrimitiveVerificationReasons = reasons.Distinct().ToArray(),
            StartedAt = rows[0].StartedAt, CompletedAt = rows[^1].CompletedAt, ActualTicks = rows.Sum(r => r.ActualTicks ?? 0),
            MaterialTransferClickCount = rows.Sum(r => r.MaterialTransferClickCount ?? 0),
            MaterialTransferNativeMenuOpened = rows[0].MaterialTransferNativeMenuOpened,
            MaterialTransferNativeLockReleased = released, MaterialTransferReceipts = rows.ToArray(),
            ChangedFacts = rows.SelectMany(r => r.ChangedFacts).ToArray(),
            RequestedEffect = "material_transfer_count=" + (head.MaterialTransferBatch.Following.Length + 1),
            ObservedEffect = $"attempted={rows.Count};applied={rows.Count(r => r.Status == "applied")};lock_released={released}"
        };
    }

    internal static bool SpecialPickup(MaterialTransferIntent intent) =>
        intent.QualifiedItemId is "(O)102" or "(O)326" or "(O)434";

    internal static int ClickUnits(MaterialTransferIntent intent, int transferred, bool ordinaryStack) =>
        ordinaryStack && transferred == 0 && intent.ExpectedSourceStack == intent.Quantity &&
        !SpecialPickup(intent) ? intent.Quantity : 1;
}
