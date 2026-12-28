using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using TileLocation = xTile.Dimensions.Location;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    // Only the native mover owns this interaction. A closed door is never
    // walkable terrain for fixtures, placement, destination or stand selection.
    private static bool IsPlainInteriorDoor(GameLocation location, Point tile)
    {
        if (!location.interiorDoors.ContainsKey(tile) || location.interiorDoors[tile] ||
            location.doors.ContainsKey(tile) ||
            location.doesTileHaveProperty(tile.X, tile.Y, "Action", "Buildings") != "Door" ||
            !string.IsNullOrEmpty(location.doesTileHaveProperty(tile.X, tile.Y, "TouchAction", "Back")) ||
            location.warps.Any(w => w.X == tile.X && w.Y == tile.Y)) return false;
        var key = new Vector2(tile.X, tile.Y);
        return !location.objects.ContainsKey(key) && !location.terrainFeatures.ContainsKey(key);
    }

    private bool TickInteriorDoor(ActiveTileMove move, Point current, Point next)
    {
        var location = Game1.currentLocation;
        if (move.OpeningInteriorDoor is Point pending)
        {
            StopAllMovement();
            // Returning early skips the normal movement tick at the end of this update.
            move.Tick++;
            if (pending != next || !AreAdjacent(current, next) ||
                !location.interiorDoors.ContainsKey(next) || !location.interiorDoors[next])
            {
                CompleteBlockedMove(move, "movement_interior_door_not_confirmed");
                return true;
            }
            if (!IsTileWalkable(location, next))
            {
                if (move.Tick - move.InteriorDoorRequestedAt >= 60)
                    CompleteBlockedMove(move, "movement_interior_door_still_blocked");
                return true;
            }
            move.OpeningInteriorDoor = null;
            move.StuckTicks = 0;
            return false;
        }

        if (move.Pending.Request.OptionId is not ("executor.move_to_tile" or "executor.traverse_connector") ||
            next == move.TargetTile || !AreAdjacent(current, next) || !IsPlainInteriorDoor(location, next)) return false;
        if (IsTileOccupiedByCharacter(location, next))
        {
            TickTileMoveSoftObstacle(move, current, next);
            return true;
        }
        StopAllMovement();
        move.CurrentDirection = null;
        if (!Context.IsPlayerFree || Game1.eventUp || Game1.activeClickableMenu is not null ||
            !location.performAction(new[] { "Door" }, Game1.player, new TileLocation(next.X, next.Y)))
        {
            CompleteBlockedMove(move, "movement_interior_door_action_rejected");
            return true;
        }

        // Verify both the native open flag and the actual collision on a later
        // update. Never write door state or walk through a still-solid tile.
        move.OpeningInteriorDoor = next;
        move.InteriorDoorRequestedAt = move.Tick;
        Monitor.Log($"Requested ordinary interior door at {move.LocationId} {next.X},{next.Y}.", LogLevel.Trace);
        return true;
    }
}
