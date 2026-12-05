namespace StardewAI.RuntimePrimitives
{
    public static class NativeWeedClearanceCompletion
    {
        // Vanilla Hoe.DoFunction can remove weeds and till the same tile in one swing.
        public static bool CanRetainHoeDirt(bool targetWasWeeds, bool toolIsHoe,
            bool targetObjectPresent, bool unplantedHoeDirtPresent, bool otherBlockerPresent) =>
            targetWasWeeds && toolIsHoe && !targetObjectPresent && unplantedHoeDirtPresent && !otherBlockerPresent;
    }
}
