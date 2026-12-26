using Microsoft.Xna.Framework;
using StardewAI.Contracts.Execution;
using StardewAI.SharedNative;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static bool PlacementWouldSealStand(GameLocation location, Point anchor, int width = 1, int height = 1)
    {
        var stand = Game1.player.TilePoint;
        return PlacementExitPolicy.WouldSeal(stand.X, stand.Y, anchor.X, anchor.Y, width, height, Blocked);

        bool Blocked(int x, int y)
        {
            var tile = new Point(x, y);
            return !IsTileOnMap(location, tile) || !IsTileWalkable(location, tile) ||
                NativeObjectTrap.At(location, x, y)?.isPassable() == false;
        }
    }
}
