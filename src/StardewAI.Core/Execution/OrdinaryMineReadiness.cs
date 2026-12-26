using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

internal static class OrdinaryMineReadiness
{
    // Native mine defeat can leave the player at 10 HP and at most 2 stamina.
    // This is a risk threshold, not evidence that a death event actually occurred.
    internal const int RevivalHealth = 10;
    internal const int UnchargedSwing = 2;

    internal static bool NeedsSurfaceRecovery(SnapshotEnvelope snapshot) =>
        ReadStateFieldIntOptional(snapshot, "player", "current_mine_level") == 0 &&
        ReadStateFieldIntOptional(snapshot, "player", "health") is > 0 and <= RevivalHealth &&
        ReadStateFieldDoubleOptional(snapshot, "player", "energy") is <= UnchargedSwing;
}
