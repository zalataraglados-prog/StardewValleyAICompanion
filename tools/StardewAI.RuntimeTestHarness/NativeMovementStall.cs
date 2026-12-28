namespace StardewAI.RuntimeTestHarness;

internal static class NativeMovementStall
{
    public const int OrdinaryLimit = 45;
    public const int PushLimit = 180;

    // A character can move away after the farmer's blocked step. Give the held
    // direction one native update to take effect, without resetting the hard cap.
    public static bool CenteringTimedOut(int stuckTicks, bool nativeContact, bool wasPushing) =>
        stuckTicks > (nativeContact || wasPushing ? PushLimit : OrdinaryLimit);
}
