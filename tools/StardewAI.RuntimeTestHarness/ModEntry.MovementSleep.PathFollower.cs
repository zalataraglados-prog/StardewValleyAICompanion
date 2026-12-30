using Microsoft.Xna.Framework;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private sealed class ExecutorPathCursor
    {
        public ExecutorPathCursor()
        {
            LastPosition = Game1.player.Position;
        }

        public int PathIndex { get; set; }
        public int StuckTicks { get; set; }
        public Vector2 LastPosition { get; set; }
        public int? CurrentDirection { get; set; }
    }

    private bool TryAdvanceExecutorPath(
        GameLocation location,
        IReadOnlyList<Point> path,
        ExecutorPathCursor cursor,
        out string reason,
        bool waitForSoftObstacle = false)
    {
        while (cursor.PathIndex < path.Count &&
            Game1.player.TilePoint == path[cursor.PathIndex])
        {
            cursor.PathIndex++;
            cursor.StuckTicks = 0;
        }

        if (cursor.PathIndex >= path.Count)
        {
            reason = "path_exhausted_before_target";
            return false;
        }

        var next = path[cursor.PathIndex];
        var occupiedByCharacter = IsTileOccupiedByCharacter(location, next);
        if (occupiedByCharacter && waitForSoftObstacle)
        {
            // This cursor cannot replan. Return control to the owner instead
            // of choosing one axis of a stale diagonal as a push direction.
            if (!AreAdjacent(Game1.player.TilePoint, next))
            {
                reason = "path_desynchronized";
                return false;
            }

            var obstacleDirection = DirectionTo(Game1.player.TilePoint, next);
            obstacleDirection = OccupiedStepDirection(
                Game1.player.TilePoint, obstacleDirection, cursor.CurrentDirection, cursor.LastPosition);
            cursor.LastPosition = Game1.player.Position;
            StartMoving(obstacleDirection);
            cursor.CurrentDirection = obstacleDirection;
            MovePlayerForTick();
            if (Game1.player.TilePoint == next)
            {
                cursor.PathIndex++;
                cursor.StuckTicks = 0;
                reason = string.Empty;
                return true;
            }

            cursor.StuckTicks++;
            if (cursor.StuckTicks > 180)
            {
                reason = "soft_obstacle_timeout";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        if (!IsTileWalkable(location, next) || occupiedByCharacter)
        {
            reason = "dynamic_path_blocked";
            return false;
        }

        var movedSinceLastTick =
            Vector2.DistanceSquared(
                cursor.LastPosition,
                Game1.player.Position) >= 0.01f;
        var direction = DirectionTo(Game1.player.TilePoint, next);
        if (cursor.CurrentDirection.HasValue &&
            cursor.CurrentDirection.Value != direction &&
            movedSinceLastTick &&
            !HasReachedTurnCenter(
                Game1.player.TilePoint,
                cursor.CurrentDirection.Value))
        {
            direction = cursor.CurrentDirection.Value;
        }

        cursor.LastPosition = Game1.player.Position;
        StartMoving(direction);
        cursor.CurrentDirection = direction;
        MovePlayerForTick();

        if (Game1.player.TilePoint == next)
        {
            cursor.PathIndex++;
        }

        cursor.StuckTicks = movedSinceLastTick
            ? 0
            : cursor.StuckTicks + 1;
        // Only callers that already permit a native soft-obstacle wait may sustain
        // contact with a character whose bounds stop just short of the next tile.
        var nativeContact = waitForSoftObstacle && cursor.StuckTicks > 45 &&
            direction == DirectionTo(Game1.player.TilePoint, next) &&
            IsNextNativeStepBlockedByCharacter(location, direction);
        if (cursor.StuckTicks > (nativeContact ? 180 : 45))
        {
            reason = nativeContact ? "soft_obstacle_timeout" : "movement_stuck";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private bool TryCenterExecutorOnCurrentTile(
        ExecutorPathCursor cursor,
        out bool centered,
        out string reason)
    {
        centered = false;
        var tile = Game1.player.TilePoint;
        if (IsFarmerCenteredOnTile(tile))
        {
            StopAllMovement("action_stand_centered");
            ResetExecutorPathCursor(cursor);
            centered = true;
            reason = string.Empty;
            return true;
        }

        var currentPosition = Game1.player.Position;
        var movedSinceLastTick =
            Vector2.DistanceSquared(cursor.LastPosition, currentPosition) >= 0.01f;
        var center = Game1.player.StandingPixel;
        var targetCenter = new Point(
            tile.X * Game1.tileSize + Game1.tileSize / 2,
            tile.Y * Game1.tileSize + Game1.tileSize / 2);
        var direction = DirectionToPixel(
            center,
            targetCenter,
            Game1.player.FacingDirection);

        cursor.LastPosition = currentPosition;
        StartMovingIfNeeded(cursor, direction);
        MovePlayerForTick();
        cursor.StuckTicks = movedSinceLastTick
            ? 0
            : cursor.StuckTicks + 1;
        if (cursor.StuckTicks > 45)
        {
            reason = "movement_action_stand_centering_stuck";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static void ResetExecutorPathCursor(ExecutorPathCursor cursor)
    {
        cursor.PathIndex = 0;
        cursor.StuckTicks = 0;
        cursor.LastPosition = Game1.player.Position;
        cursor.CurrentDirection = null;
    }
}
