using Microsoft.Xna.Framework;
using StardewAI.SharedNative;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private const string ObjectTrapBlocked = "destructive_object_trap_preamble_blocked";

    // Recheck the live stand at the actual call, including after movement.
    private static bool WouldTriggerObjectTrap(GameLocation location, Point target, bool direct = false)
    {
        if (!location.objects.TryGetValue(target.ToVector2(), out var item) ||
            !direct && (Game1.player.isRidingHorse() || item.Type is not ("Crafting" or "interactive")))
            return false;

        return NativeObjectTrap.IsSealed(item.Location ?? location, Game1.player.TilePoint) &&
            NativeObjectTrap.ReachesPreamble(item, NativeObjectTrap.ActionOwner(item), Game1.player);
    }
}
