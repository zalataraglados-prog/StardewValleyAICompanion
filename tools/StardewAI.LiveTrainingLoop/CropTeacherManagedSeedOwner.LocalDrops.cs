using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.LiveTrainingLoop;

public sealed partial class CropTeacherManagedSeedOwner
{
    private sealed record ReturnDrops(string StartPath, CropTeacherSharedSourceReturn First, CropTeacherSharedSourceReturn Latest);
    private ReturnDrops? returnDrops;

    // SetHead also runs during recovery. Only an unbroken chain of reviewed,
    // accepted pickups may retain the last producer on an existing return.
    private void TrackReturnProducer(CropTeacherManagedSeedOperation accepted)
    {
        if (ReturningToSleep && accepted.SharedSourceStart is { } start && accepted.SharedSourceReturn is
            { AppliedNativeWorkQueue: true, HasMechanicalContinuation: false } work)
        {
            if (lastAcceptedOperation?.SharedSourceReturn?.AfterStateHash != work.SourceStateHash)
                returnDrops = null;
            if (work.VerifiedNativeWorkItems.LastOrDefault()?.OptionId is "executor.clear_obstacle" or
                "executor.harvest_tree_product" or "executor.harvest_fruit_tree")
            {
                returnDrops = returnDrops is null ? new(start.SourcePath, work, work) : returnDrops with { Latest = work };
                return;
            }
            if (work.VerifiedNativeWorkItems is [{ OptionId: "executor.pickup_debris" } pickup] &&
                pickup.NormalizedCommand.Parameters.Any(p =>
                    p.Name == CandidateOptionAvailabilityEvaluator.DropReviewState && p.Value == work.SourceStateHash))
                return;
        }
        returnDrops = null;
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
