namespace StardewAI.RuntimeTestHarness;

internal static class NativePickupSettlement
{
    // Half a second at 60 Hz is a ceiling, never a mandatory delay.
    // Reserve the next update for reporting the already verified pickup.
    internal const int MaxTicks = 30;

    internal static bool ShouldWait(int waited, int elapsed, int deadline, bool inFlight) =>
        inFlight && waited < MaxTicks && elapsed < deadline;
}
