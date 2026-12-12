using Microsoft.Xna.Framework;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static string? HaleyBraceletBoundary(Event nativeEvent) =>
        nativeEvent.playerControlSequence && !nativeEvent.isFestival && !nativeEvent.skipped
            ? NativeHaleyBraceletControl.Boundary(nativeEvent.id,
                Game1.currentLocation?.NameOrUniqueName ?? string.Empty, nativeEvent.fromAssetName ?? string.Empty,
                CurrentStoryEventCommand(nativeEvent), nativeEvent.playerControlSequenceID ?? string.Empty,
                nativeEvent.playerControlTargetTile.X, nativeEvent.playerControlTargetTile.Y)
            : null;

    private bool OwnsStoryPlayerControlMove(ActiveTileMove move, Event nativeEvent) =>
        activeStoryEvent is { PlayerControlMove: not null } story &&
        ReferenceEquals(story.NativeEvent, nativeEvent) &&
        ReferenceEquals(story.PlayerControlMove, move.Pending) &&
        HaleyBraceletBoundary(nativeEvent) == story.Pending.Request.StoryEventBoundaryKind;

    private void ReleaseStoryPlayerControlMove(ActiveStoryEvent story)
    {
        if (story.PlayerControlMove is not null && activeTileMove is { } move &&
            ReferenceEquals(story.PlayerControlMove, move.Pending))
            CompleteBlockedMove(move, "story_player_control_movement_released");
        story.PlayerControlMove = null;
    }

    private void TickHaleyBraceletControl(ActiveStoryEvent story, Event nativeEvent)
    {
        var request = story.Pending.Request;
        var boundary = HaleyBraceletBoundary(nativeEvent);
        if (boundary is null || boundary != request.StoryEventBoundaryKind ||
            nativeEvent.CurrentCommand != story.InitialCommandIndex || Game1.activeClickableMenu is not null)
        {
            CompleteStoryEventBlocked(story, "story_player_control_boundary_changed_before_input");
            return;
        }

        if (story.PlayerControlMove is { } movement)
        {
            if (!movement.Completion.Task.IsCompleted)
                return;
            story.PlayerControlMove = null;
            if (movement.Completion.Task.Result is not { Status: "applied", PrimitiveVerificationStatus: "verified" })
            {
                CompleteStoryEventBlocked(story, "story_player_control_movement_unverified");
                return;
            }
        }

        if (Game1.paused || Game1.globalFade || Game1.freezeControls || Game1.isWarping ||
            !Game1.player.CanMove || Game1.player.freezePause > 0)
            return;

        var tile = Game1.player.TilePoint;
        var target = nativeEvent.playerControlTargetTile;
        if (Math.Abs(tile.X - target.X) + Math.Abs(tile.Y - target.Y) == 1)
        {
            // Vanilla Game1 dispatches the action to the current event only
            // after resolving a tile within the player's interaction range.
            nativeEvent.receiveActionPress(target.X, target.Y);
            var advanced = boundary == "player_control:haleyBeach"
                ? HaleyBraceletBoundary(nativeEvent) == "player_control:haleyBeach2"
                : !nativeEvent.playerControlSequence && nativeEvent.CurrentCommand > story.InitialCommandIndex;
            if (!advanced)
            {
                CompleteStoryEventBlocked(story, "story_player_control_native_action_unverified");
                return;
            }
            story.ProgressObserved = true;
            CompleteStoryEventApplied(story, "event_player_control_native_action_verified");
            return;
        }

        if (activeTileMove is not null)
        {
            CompleteStoryEventBlocked(story, "story_player_control_movement_busy");
            return;
        }
        var walk = new TrainingExecutionRequest
        {
            RunId = request.RunId, QueueId = request.QueueId, QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash, OptionId = "executor.move_to_tile",
            LocationId = request.StoryEventLocationId
        };
        var location = Game1.currentLocation;
        var warpTiles = OrdinaryMoveWarpTiles(walk, location);
        var approach = Neighbors(target)
            .Select(stand => (Stand: stand, Path: TryBuildTilePath(location, tile, stand, 96, out _,
                avoidSoftObstacles: true, allowRemovableObstacles: false, ordinaryMoveWarpTiles: warpTiles)))
            .Where(choice => choice.Path is { Count: > 0 })
            .OrderBy(choice => choice.Path!.Count)
            .FirstOrDefault();
        if (approach.Path is null)
        {
            CompleteStoryEventBlocked(story, "story_player_control_no_safe_interaction_stand");
            return;
        }
        walk.TargetTileX = approach.Stand.X;
        walk.TargetTileY = approach.Stand.Y;
        var pending = new PendingExecution(walk);
        story.PlayerControlMove = pending;
        activeTileMove = new ActiveTileMove(pending, tile, approach.Stand, approach.Path);
    }
}
