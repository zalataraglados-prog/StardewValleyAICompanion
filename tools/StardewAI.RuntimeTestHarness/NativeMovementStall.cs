namespace StardewAI.RuntimeTestHarness;

internal static class NativeMovementStall
{
    public const int OrdinaryLimit = 45;
    public const int PushLimit = 180;

    // A blocked turn can slide the farmer sideways across the tile just entered.
    // Finish the incoming leg only while there is actual progress along that axis.
    public static int OccupiedStepDirection(int incoming, int next, float dx, float dy, bool reachedCenter)
    {
        if (reachedCenter || (incoming & 1) == (next & 1))
            return next;

        var advance = incoming switch { 0 => -dy, 1 => dx, 2 => dy, 3 => -dx, _ => 0f };
        return advance >= 0.1f ? incoming : next;
    }

    // A character can move away after the farmer's blocked step. Give the held
    // direction one native update to take effect, without resetting the hard cap.
    public static bool CenteringTimedOut(int stuckTicks, bool nativeContact, bool wasPushing) =>
        stuckTicks > (nativeContact || wasPushing ? PushLimit : OrdinaryLimit);
}
