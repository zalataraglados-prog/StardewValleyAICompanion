using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Characters;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private bool TryReleaseOccupiedPathStart(
        ActiveTileMove move,
        Point pathStartTile)
    {
        var location = Game1.currentLocation;
        if (!IsTileOccupiedByCharacter(location, pathStartTile))
        {
            return false;
        }

        var remainingTiles = move.TileBudget.Remaining;
        if (remainingTiles == 0) return false;
        var warpTiles = OrdinaryMoveWarpTiles(move.Pending.Request, location);
        var needsEgressCentering = false;
        if (!TryBuildOccupiedStartEgressPath(
                location,
                pathStartTile,
                move.TargetTile,
                remainingTiles,
                warpTiles,
                avoidSoftObstacles: true,
                out var path))
        {
            if (!TryBuildOccupiedStartEgressPath(
                    location,
                    pathStartTile,
                    move.TargetTile,
                    remainingTiles,
                    warpTiles,
                    avoidSoftObstacles: false,
                    out path))
            {
                return false;
            }

            // The destination may still require walking past the same pet. Align
            // in the free tile before approaching it again with native input.
            needsEgressCentering = true;
        }

        // Native push-through can leave the farmer sharing a tile with a pet or
        // NPC. First move toward the free adjacent tile with the greatest
        // separation from the overlapping character, then follow the ordinary
        // collision-safe path using the same native directional input lease.
        StopAllMovement("occupied_path_start_replan");
        move.CurrentDirection = null;
        move.Path = path;
        move.PathIndex = 0;
        move.OccupiedStartEgressTileToCenter = needsEgressCentering ? path[0] : null;
        move.NeedsPathStartCentering = false;
        move.StuckTicks = 0;
        move.SoftObstacleTicks = 0;
        move.LastPosition = Game1.player.Position;
        move.Pending.MovementExtraTicks += 30;
        return true;
    }

    private static bool TryBuildOccupiedStartEgressPath(
        GameLocation location,
        Point startTile,
        Point targetTile,
        int maxTiles,
        HashSet<Point>? warpTiles,
        bool avoidSoftObstacles,
        out List<Point> path)
    {
        path = new List<Point>();
        if (maxTiles < 1)
        {
            return false;
        }

        var startRectangle = TileRectangle(startTile);
        var overlappingBounds = location.characters
            .Select(character => character.GetBoundingBox())
            .Where(bounds => bounds.Intersects(startRectangle))
            .ToArray();
        if (overlappingBounds.Length == 0)
        {
            return false;
        }

        List<Point>? bestPath = null;
        long bestClearance = long.MinValue;
        foreach (var egressTile in Neighbors(startTile))
        {
            if (warpTiles?.Contains(egressTile) == true ||
                !IsTileOnMap(location, egressTile) ||
                !IsTileWalkable(location, egressTile) ||
                IsTileOccupiedByCharacter(location, egressTile))
            {
                continue;
            }

            var tail = TryBuildTilePath(
                location,
                egressTile,
                targetTile,
                maxTiles - 1,
                out _,
                avoidSoftObstacles: avoidSoftObstacles,
                allowRemovableObstacles: false,
                requireWalkableTerrain: !avoidSoftObstacles,
                ordinaryMoveWarpTiles: warpTiles,
                allowInteriorDoors: true);
            if (tail is null)
            {
                continue;
            }

            var clearance = OccupiedStartClearanceSquared(
                egressTile,
                overlappingBounds);
            var candidatePath = new List<Point>(tail.Count + 1) { egressTile };
            candidatePath.AddRange(tail);
            if (bestPath is not null &&
                (clearance < bestClearance ||
                 clearance == bestClearance && candidatePath.Count >= bestPath.Count))
            {
                continue;
            }

            bestClearance = clearance;
            bestPath = candidatePath;
        }

        if (bestPath is null)
        {
            return false;
        }

        path = bestPath;
        return true;
    }

    private static long OccupiedStartClearanceSquared(
        Point tile,
        IReadOnlyList<Rectangle> overlappingBounds)
    {
        var center = TileRectangle(tile).Center;
        var minimum = long.MaxValue;
        foreach (var bounds in overlappingBounds)
        {
            var deltaX = (long)center.X - bounds.Center.X;
            var deltaY = (long)center.Y - bounds.Center.Y;
            minimum = Math.Min(minimum, deltaX * deltaX + deltaY * deltaY);
        }

        return minimum;
    }

    private static bool IsNextNativeStepBlockedByCharacter(GameLocation location, int direction)
    {
        var farmer = Game1.player;
        if (farmer.temporarilyInvincible || !farmer.TemporaryPassableTiles.IsEmpty())
        {
            return false;
        }

        var current = farmer.GetBoundingBox();
        var next = farmer.nextPosition(direction);
        foreach (var character in location.characters)
        {
            // The native character collision timer needs uninterrupted movement.
            // Leave special actors, scripted gatekeepers and mounted travel alone.
            if (character.farmerPassesThrough || character.IsInvisible ||
                character is not Pet && (character.GetType() != typeof(NPC) || !character.IsVillager ||
                    character.IsMonster || character.Name is "Bouncer" or "Henchman" || farmer.isRidingHorse()))
            {
                continue;
            }

            var bounds = character.GetBoundingBox();
            if (character.layingDown)
            {
                bounds.Y -= Game1.tileSize;
                bounds.Height += Game1.tileSize;
            }

            if (next.Intersects(bounds) && !current.Intersects(bounds))
            {
                return true;
            }
        }

        return false;
    }

    private void TickTileMoveSoftObstacle(
        ActiveTileMove move,
        Point currentTile,
        Point nextTile,
        bool allowReplan = true)
    {
        var incoming = move.CurrentDirection;
        move.SoftObstacleTicks++;
        if (allowReplan && (move.SoftObstacleTicks == 1 || move.SoftObstacleTicks % 30 == 0))
        {
            StopAllMovement("soft_obstacle_replan");
            move.CurrentDirection = null;
            if (ReplanTileMove(move, avoidSoftObstacles: true))
            {
                return;
            }
        }

        if (move.SoftObstacleTicks > NativeMovementStall.PushLimit)
        {
            CompleteBlockedMove(move, "movement_soft_obstacle_timeout");
            return;
        }

        // Native movement lets pets and NPCs yield when no alternate route exists.
        var direction = OccupiedStepDirection(
            currentTile, DirectionTo(currentTile, nextTile), incoming, move.LastPosition);
        move.LastPosition = Game1.player.Position;
        StartMovingIfNeeded(move, direction);
        MovePlayerForTick();
        if (Game1.player.TilePoint != nextTile)
        {
            return;
        }

        move.PathIndex++;
        move.SoftObstacleTicks = 0;
        move.StuckTicks = 0;
        move.LastPosition = Game1.player.Position;
    }

    private static int OccupiedStepDirection(Point tile, int next, int? incoming, Vector2 lastPosition)
    {
        if (incoming is not int previous || previous == next)
            return next;

        var delta = Game1.player.Position - lastPosition;
        return NativeMovementStall.OccupiedStepDirection(
            previous, next, delta.X, delta.Y, HasReachedTurnCenter(tile, previous));
    }
}
