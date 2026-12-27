namespace StardewAI.RuntimeTestHarness;

internal static class CropWateringEffect
{
    // HoeDirt.needsWatering() describes the growth requirement, not today's deficit.
    internal static string Fields(bool requiresWateringForGrowth, bool watered) =>
        "needs_watering=" + (requiresWateringForGrowth && !watered).ToString().ToLowerInvariant() +
        ";requires_watering_for_growth=" + requiresWateringForGrowth.ToString().ToLowerInvariant() +
        ";watered=" + watered.ToString().ToLowerInvariant();
}
