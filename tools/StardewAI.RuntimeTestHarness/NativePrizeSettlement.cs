using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal sealed class NativePrizeSettlement
{
    // The projection fingerprint intentionally excludes transient availability.
    public static bool Ready(PrizeTicketRewardProjectionRef? live, TrainingExecutionRequest request) =>
        live is { MenuClear: true, ServiceStatus: "ready", CurrentLocationMatches: true } &&
        live.ProjectionFingerprint == request.PrizeTicketProjectionFingerprint;

    public bool Drifted { get; private set; }

    // The native animation is not cancelable. Remember interruptions even if counts later recover.
    public void ObservePending(TrainingExecutionRequest request, int tickets, int pending, int claimed, bool samePrize)
    {
        Drifted |= !samePrize || tickets != request.PrizeTicketInventoryCountBefore ||
            pending != request.PrizeTicketPendingCountBefore || claimed != request.PrizeTicketClaimedCountBefore;
    }

    public bool Matches(TrainingExecutionRequest request, int tickets, int pending, int claimed,
        int rewardDelta, bool trackAdvanced) =>
        !Drifted && trackAdvanced && tickets == request.PrizeTicketInventoryCountBefore - 1 &&
        pending == request.PrizeTicketPendingCountBefore && claimed == request.PrizeTicketClaimedCountBefore + 1 &&
        rewardDelta == request.PrizeTicketRewardStack;
}
