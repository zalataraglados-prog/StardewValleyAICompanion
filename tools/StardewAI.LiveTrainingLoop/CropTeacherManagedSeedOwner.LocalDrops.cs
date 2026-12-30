using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.LiveTrainingLoop;

public sealed partial class CropTeacherManagedSeedOwner
{
    private sealed record ReturnDrops(string StartPath, CropTeacherSharedSourceReturn First, CropTeacherSharedSourceReturn Latest);
    private ReturnDrops? returnDrops;

    // Keep file identities and the verified terminal, not a day's worth of snapshots.
    private sealed record ReturnWork(int Sequence, string Source, string After, string BeforeHash, string AfterHash,
        ActionQueueItem Action, IReadOnlyDictionary<string, string> Inputs);
    private readonly List<ReturnWork> returnWork = [];

    // SetHead also runs during recovery. Only an unbroken chain of reviewed,
    // accepted pickups may retain the last producer on an existing return.
    private void TrackReturnProducer(CropTeacherManagedSeedOperation accepted)
    {
        if (accepted.SharedSourceStart is { } start && accepted.SharedSourceReturn is
            { AppliedNativeWorkQueue: true, HasMechanicalContinuation: false } work)
        {
            if (lastAcceptedOperation?.SharedSourceReturn?.AfterStateHash != work.SourceStateHash)
            {
                returnDrops = null;
                returnWork.Clear();
            }
            var items = work.VerifiedNativeWorkItems;
            var producer = items.LastOrDefault()?.OptionId is "executor.clear_obstacle" or
                "executor.harvest_tree_product" or "executor.harvest_fruit_tree";
            var pickup = items is [{ OptionId: "executor.pickup_debris" } reviewed] &&
                reviewed.NormalizedCommand.Parameters.Any(p =>
                    p.Name == CandidateOptionAvailabilityEvaluator.DropReviewState && p.Value == work.SourceStateHash);
            // Placement, like production, may omit its zero-distance approach.
            var storage = items is [{ OptionId: "executor.craft_storage_item" or "executor.place_storage" }] or
                [{ OptionId: "executor.move_to_tile" }, { OptionId: "executor.place_storage" }];
            // Before a return is committed only the latest producer and its
            // uninterrupted reviewed pickups may inform the departure.
            if (!ReturningToSleep && producer) returnWork.Clear();
            if (producer && items is [_] or [{ OptionId: "executor.move_to_tile" }, _] ||
                returnWork.Count > 0 && (pickup || ReturningToSleep && storage))
            {
                returnWork.Add(new(accepted.Sequence, start.SourcePath, work.AfterSnapshotPath,
                    work.SourceStateHash, work.AfterStateHash, items[^1], work.InputHashes));
            }
            else returnWork.Clear();

            if (!ReturningToSleep) return;
            if (producer)
            {
                returnDrops = returnDrops is null ? new(start.SourcePath, work, work) : returnDrops with { Latest = work };
                return;
            }
            if (pickup) return;
        }
        else returnWork.Clear();
        returnDrops = null;
    }

    internal EventCandidate? EarlierHomewardDrop(SnapshotEnvelope snapshot, string home)
    {
        if (Pending is not null || HeadRecoveryRequired || returnWork.Count == 0)
            return null;
        ValidateState();
        if (returnWork[^1].AfterHash != snapshot.StateHash || !SamePath(returnWork[^1].After, CurrentSnapshotPath))
            throw new InvalidDataException("Return work is not the accepted head.");

        // Reopen the accepted chain on demand, only after the other work is exhausted.
        var source = new CropSeedRuntimeArtifacts(returnWork[0].Inputs).Read<SnapshotEnvelope>(returnWork[0].Source);
        IEnumerable<(ActionQueueItem, SnapshotEnvelope)> Steps()
        {
            var hash = source.StateHash;
            foreach (var step in returnWork)
            {
                var accepted = acceptedHistory[step.Sequence - 1];
                if (accepted.Sequence != step.Sequence || HashFile(accepted.Path) != accepted.Hash)
                    throw new InvalidDataException("Return work acceptance changed.");
                var inputs = new CropSeedRuntimeArtifacts(step.Inputs);
                inputs.Validate();
                var after = inputs.Read<SnapshotEnvelope>(step.After);
                if (step.BeforeHash != hash || step.AfterHash != after.StateHash)
                    throw new InvalidDataException("Return work changed its source or result.");
                yield return (step.Action, after);
                hash = after.StateHash;
            }
        }
        return ReturningToSleep
            ? CandidateOptionAvailabilityEvaluator.HomewardWorkDrop(source, Steps(), home)
            : CandidateOptionAvailabilityEvaluator.BeforeHomeDepartureDrop(source, Steps(), home);
    }

    internal EventCandidate? LastHomewardRemainder(SnapshotEnvelope snapshot, string home)
    {
        if (!ReturningToSleep || Pending is not null || HeadRecoveryRequired || returnDrops is not { } drops ||
            lastAcceptedOperation?.SharedSourceStart is not { } start ||
            lastAcceptedOperation.SharedSourceReturn is not { AppliedNativeWorkQueue: true, HasMechanicalContinuation: false } work ||
            work.VerifiedNativeWorkItems is not [{ OptionId: "executor.pickup_debris" } pickup])
            return null;
        ValidateState();
        var producer = drops.Latest;
        if (drops.First != producer) drops.First.ValidateInputsUnchanged();
        producer.ValidateInputsUnchanged();
        work.ValidateInputsUnchanged();
        var origin = Read<SnapshotEnvelope>(drops.StartPath);
        var before = Read<SnapshotEnvelope>(start.SourcePath);
        var produced = SamePath(producer.AfterSnapshotPath, start.SourcePath)
            ? before : Read<SnapshotEnvelope>(producer.AfterSnapshotPath);
        if (origin.StateHash != drops.First.SourceStateHash || produced.StateHash != producer.AfterStateHash ||
            before.StateHash != work.SourceStateHash ||
            snapshot.StateHash != work.AfterStateHash || !SamePath(work.AfterSnapshotPath, CurrentSnapshotPath))
            throw new InvalidDataException("Homeward pickup review changed its accepted source or head.");
        return CandidateOptionAvailabilityEvaluator.HomewardDropRemainder(origin, produced, producer.VerifiedNativeWorkItems[^1],
            before, pickup, snapshot, home);
    }

    // A pickup cannot trigger a new detour before another job.
    internal EventCandidate? LastWorkDrop(SnapshotEnvelope snapshot)
    {
        if (Pending is not null || HeadRecoveryRequired ||
            lastAcceptedOperation?.SharedSourceStart is not { } start ||
            lastAcceptedOperation.SharedSourceReturn is not { AppliedNativeWorkQueue: true, HasMechanicalContinuation: false } work ||
            work.VerifiedNativeWorkItems.LastOrDefault() is not { OptionId: "executor.clear_obstacle" or
                "executor.harvest_tree_product" or "executor.harvest_fruit_tree" } terminal)
            return null;
        ValidateState();
        work.ValidateInputsUnchanged();
        var before = Read<SnapshotEnvelope>(start.SourcePath);
        if (before.StateHash != work.SourceStateHash || snapshot.StateHash != work.AfterStateHash ||
            !SamePath(work.AfterSnapshotPath, CurrentSnapshotPath))
            throw new InvalidDataException("Drop review does not belong to the accepted work transition.");
        return CandidateOptionAvailabilityEvaluator.LocalDropAfterWork(before, snapshot, terminal);
    }
}
