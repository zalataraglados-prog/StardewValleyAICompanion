using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.LiveTrainingLoop;

public sealed partial class CropTeacherManagedSeedOwner
{
    // Only the transition that installed this head can open a review. In
    // particular, a pickup cannot open another review on the remaining pile.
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
