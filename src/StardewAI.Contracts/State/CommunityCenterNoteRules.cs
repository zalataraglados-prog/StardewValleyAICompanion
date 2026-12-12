namespace StardewAI.Contracts.State;

public static class CommunityCenterNoteRules
{
    // CommunityCenter.shouldNoteAppearInArea: area 6 has an event gate, not a bundle threshold.
    public static bool? MeetsBundleThreshold(int areaId, int completeBundleCount) => areaId switch
    {
        1 => true,
        0 or 2 => completeBundleCount > 0,
        3 => completeBundleCount > 1,
        5 => completeBundleCount > 2,
        4 => completeBundleCount > 3,
        _ => null
    };
}
