using StardewValley;
using StardewValley.Locations;

namespace StardewAI.TransparentBridge.Adapters;

internal static class NativeShopGateRules
{
    private const int FishShopGoneFishingDoorTileIndex = 496;
    private const int GuildNoticeTileIndex = 1136;

    // Forest.checkAction handles the tower before the normal LockedDoorWarp.
    public static bool IsWizardHouseLocked(GameLocation location, int x, int y) =>
        location is Forest &&
        location.getTileIndexAt(x, y, "Buildings", "outdoors") == 901 &&
        !Forest.isWizardHouseUnlocked();

    // Mountain.checkAction shows the notice before delegating to LockedDoorWarp.
    public static bool IsAdventureGuildNotice(GameLocation location, int x, int y) =>
        location is Mountain &&
        location.getTileIndexAt(x, y, "Buildings", "outdoors") == GuildNoticeTileIndex &&
        Game1.player?.mailReceived.Contains("guildMember") != true &&
        Game1.player?.hasQuest("16") != true;

    public static bool IsFishShopGoneFishingClosed(
        GameLocation fromLocation,
        int tileX,
        int tileY,
        string? targetLocation) =>
        Game1.Date.TotalDays < 1 &&
        fromLocation is Beach &&
        string.Equals(
            targetLocation,
            "FishShop",
            StringComparison.OrdinalIgnoreCase) &&
        fromLocation.getTileIndexAt(
            tileX,
            tileY,
            "Buildings",
            "untitled tile sheet") == FishShopGoneFishingDoorTileIndex;
}
