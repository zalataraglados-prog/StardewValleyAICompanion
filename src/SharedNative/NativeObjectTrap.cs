using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Objects;
using StardewObject = StardewValley.Object;

namespace StardewAI.SharedNative;

internal static class NativeObjectTrap
{
    // Match Object.checkForAction's object lookup, not terrain or character collision.
    internal static StardewObject? At(GameLocation location, int x, int y) =>
        location.isObjectAtTile(x, y) ? location.getObjectAtTile(x, y, false) : null;

    internal static bool IsSealed(GameLocation location, Point stand) =>
        At(location, stand.X, stand.Y - 1)?.isPassable() == false &&
        At(location, stand.X, stand.Y + 1)?.isPassable() == false &&
        At(location, stand.X - 1, stand.Y)?.isPassable() == false &&
        At(location, stand.X + 1, stand.Y)?.isPassable() == false;

    internal static Type? ActionOwner(StardewObject? item) =>
        item?.GetType().GetMethod(nameof(StardewObject.checkForAction),
            new[] { typeof(Farmer), typeof(bool) })?.DeclaringType;

    internal static bool ReachesPreamble(StardewObject? item, Type? owner, Farmer player)
    {
        if (item is null || item.isTemporarilyInvisible)
            return false;

        // Inherited actions (including casks) run the base preamble. These
        // two overrides can also delegate, but not on their independent paths.
        return owner == typeof(StardewObject) ||
            owner == typeof(Torch) && !item.bigCraftable.Value ||
            owner == typeof(WoodChipper) &&
                !(player.IsLocalPlayer && item.readyForHarvest.Value && item.heldObject.Value is not null);
    }
}
