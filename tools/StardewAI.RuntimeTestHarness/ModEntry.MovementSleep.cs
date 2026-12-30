using HarmonyLib;
using Microsoft.Xna.Framework;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.RuntimePrimitives;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.GameData.Crops;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using XnaRectangle = Microsoft.Xna.Framework.Rectangle;
using TileLocation = xTile.Dimensions.Location;
using TileRectangle = xTile.Dimensions.Rectangle;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry : Mod
{
    private static NativeWarpBoundary CurrentWarp =>
        new(Game1.eventOver, Game1.locationRequest is not null, Game1.isWarping);

    private void StartTileMove(PendingExecution pending)
    {
        var reasons = ValidateExecutionRequest(pending.Request);
        if (reasons.Count > 0)
        {
            pending.Completion.SetResult(Blocked(pending.Request, reasons.ToArray()));
            return;
        }

        var primitiveKind = MovementPrimitiveKind(pending.Request);
        if ((pending.Request.OptionId == "executor.move_to_tile" ||
             pending.Request.OptionId == "executor.traverse_connector") &&
            (!pending.Request.TargetTileX.HasValue || !pending.Request.TargetTileY.HasValue))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                pending.Request,
                primitiveKind,
                "player.tile=missing",
                "player.tile=" + Game1.player.TilePoint.X + "," + Game1.player.TilePoint.Y,
                "movement_target_tile_required"));
            return;
        }

        if (pending.Request.OptionId == "executor.traverse_connector" &&
            string.IsNullOrWhiteSpace(pending.Request.ExpectedTargetLocation))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                pending.Request,
                primitiveKind,
                ConnectorRequestedEffect(pending.Request),
                ConnectorObservedEffect(),
                "connector_expected_target_location_required"));
            return;
        }

        if (activeTileMove is not null)
        {
            pending.Completion.SetResult(Blocked(pending.Request, "movement_executor_busy"));
            return;
        }

        // Read again on the game thread. The map may have changed between
        // the planning snapshot, the product preflight and this tick.
        if (Game1.currentLocation is null)
        {
            pending.Completion.SetResult(Blocked(pending.Request, "movement_current_location_unavailable"));
            return;
        }
        if (pending.Request.OptionId is "executor.move_to_tile" or "executor.traverse_connector" &&
            CurrentWarp.MovementBlock(pending.Request.LocationId, Game1.currentLocation.NameOrUniqueName) is { } block)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                pending.Request, primitiveKind, "location=" + pending.Request.LocationId,
                MovementObservedEffect(), block));
            return;
        }

        var startTile = Game1.player.TilePoint;
        var requestedTargetTile = ResolveTargetTile(pending.Request, startTile);
        var connectorTargetBlock = ValidateConnectorTarget(pending.Request, requestedTargetTile);
        if (!string.IsNullOrWhiteSpace(connectorTargetBlock))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                pending.Request,
                primitiveKind,
                ConnectorRequestedEffect(pending.Request),
                ConnectorObservedEffect(),
                connectorTargetBlock));
            return;
        }

        var targetTile = requestedTargetTile;
        var maxTiles = Math.Clamp(pending.Request.MaxMovementTiles ?? 512, 1, 512);
        List<Point>? connectorStandPath = null;
        Point? connectorActionTile = null;
        int? connectorExitDirection = null;
        if (pending.Request.OptionId == "executor.traverse_connector" && IsActionConnectorKind(pending.Request.ConnectorKind))
        {
            connectorActionTile = requestedTargetTile;

            if (string.Equals(pending.Request.ConnectorKind, "building_door", StringComparison.OrdinalIgnoreCase))
            {
                var building = Game1.currentLocation.buildings
                    .FirstOrDefault(b =>
                        b.humanDoor.X >= 0 && b.humanDoor.Y >= 0 &&
                        b.tileX.Value + b.humanDoor.X == requestedTargetTile.X &&
                        b.tileY.Value + b.humanDoor.Y == requestedTargetTile.Y);
                if (building is null)
                {
                    pending.Completion.SetResult(BlockedWithPrimitive(
                        pending.Request,
                        primitiveKind,
                        ConnectorRequestedEffect(pending.Request),
                        ConnectorObservedEffect(),
                        "connector_building_door_building_not_found"));
                    return;
                }

                var standTile = new Point(requestedTargetTile.X, requestedTargetTile.Y + 1);
                if (!IsConnectorStandTerrainWalkable(Game1.currentLocation, standTile))
                {
                    pending.Completion.SetResult(BlockedWithPrimitive(
                        pending.Request,
                        primitiveKind,
                        ConnectorRequestedEffect(pending.Request),
                        ConnectorObservedEffect(),
                        "connector_building_door_stand_tile_blocked"));
                    return;
                }

                targetTile = standTile;
            }
            else
            {
                var standTile = FindConnectorActionStandTile(
                    Game1.currentLocation, startTile, requestedTargetTile, maxTiles, out connectorStandPath);
                if (standTile is null)
                {
                    pending.Completion.SetResult(BlockedWithPrimitive(
                        pending.Request,
                        primitiveKind,
                        ConnectorRequestedEffect(pending.Request),
                        ConnectorObservedEffect(),
                        "connector_action_stand_tile_unavailable"));
                    return;
                }

                targetTile = standTile.Value;
            }
        }
        else if (pending.Request.OptionId == "executor.traverse_connector" &&
            IsStepOntoConnectorKind(pending.Request.ConnectorKind) &&
            IsTileOnMap(Game1.currentLocation, requestedTargetTile))
        {
            connectorActionTile = requestedTargetTile;
            var standTile = FindCurrentWarpStandTile(
                    Game1.currentLocation, pending.Request, startTile, requestedTargetTile)
                ?? FindConnectorActionStandTile(
                    Game1.currentLocation, startTile, requestedTargetTile, maxTiles, out connectorStandPath);
            if (standTile is null)
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    pending.Request,
                    primitiveKind,
                    ConnectorRequestedEffect(pending.Request),
                    ConnectorObservedEffect(),
                    "connector_warp_stand_tile_unavailable"));
                return;
            }

            targetTile = standTile.Value;
        }
        else if (pending.Request.OptionId == "executor.traverse_connector" &&
            string.Equals(pending.Request.ConnectorKind, "warp", StringComparison.OrdinalIgnoreCase) &&
            !IsTileOnMap(Game1.currentLocation, requestedTargetTile))
        {
            if (!TryResolveBoundaryWarpStandTile(Game1.currentLocation, requestedTargetTile, out var boundaryStandTile, out var boundaryDirection))
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    pending.Request,
                    primitiveKind,
                    ConnectorRequestedEffect(pending.Request),
                    ConnectorObservedEffect(),
                    "connector_boundary_warp_stand_unavailable"));
                return;
            }
            targetTile = boundaryStandTile;
            connectorExitDirection = boundaryDirection;
        }

        if (startTile == targetTile)
        {
            if (pending.Request.OptionId == "executor.traverse_connector")
            {
                if (!IsActionConnectorKind(pending.Request.ConnectorKind) &&
                    !IsStepOntoConnectorKind(pending.Request.ConnectorKind))
                {
                    pending.Completion.SetResult(BlockedWithPrimitive(
                        pending.Request,
                        primitiveKind,
                        ConnectorRequestedEffect(pending.Request),
                        ConnectorObservedEffect(),
                        "connector_already_on_target_without_location_change"));
                    return;
                }

                activeTileMove = new ActiveTileMove(pending, startTile, targetTile, new List<Point>(), connectorActionTile, connectorExitDirection);
                return;
            }

            pending.Completion.SetResult(CompletedMove(pending, startTile, startTile, startTile, "verified", new[] { "already_at_target_tile" }));
            return;
        }

        var blockReason = string.Empty;
        var path = connectorStandPath ?? TryBuildTilePath(
            Game1.currentLocation,
            startTile,
            targetTile,
            maxTiles,
            out blockReason,
            allowRemovableObstacles: false,
            ordinaryMoveWarpTiles: OrdinaryMoveWarpTiles(pending.Request, Game1.currentLocation),
            allowInteriorDoors: pending.Request.OptionId is "executor.move_to_tile" or "executor.traverse_connector");
        if (path is null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                pending.Request,
                primitiveKind,
                "player.tile=" + targetTile.X + "," + targetTile.Y,
                "player.tile=" + startTile.X + "," + startTile.Y,
                blockReason));
            return;
        }

        activeTileMove = new ActiveTileMove(pending, startTile, targetTile, path, connectorActionTile, connectorExitDirection);
        Monitor.Log($"Started collision-checked tile move from {startTile.X},{startTile.Y} to {targetTile.X},{targetTile.Y} with {path.Count} path tile(s).", LogLevel.Info);
    }

    private void TickTileMove(UpdateTickedEventArgs e)
    {
        if (activeTileMove is null)
        {
            return;
        }

        var move = activeTileMove;
        if (activeVolcanoCombat is not null &&
            Game1.currentLocation is VolcanoDungeon)
        {
            return;
        }

        if (!Context.IsWorldReady || Game1.currentLocation is null)
        {
            CompleteBlockedMove(move, "world_not_ready_during_movement");
            return;
        }

        if (!string.Equals(Game1.currentLocation.NameOrUniqueName, move.LocationId, StringComparison.Ordinal))
        {
            if (move.AllowsLocationChange)
            {
                CompleteConnectorMoveAfterLocationChange(move);
                return;
            }

            CompleteBlockedMove(move, "location_changed_during_movement");
            return;
        }

        // The map transition above and the connector's terminal action have
        // their own evidence. Never reset the walk allowance on a new path.
        var observedTile = Game1.player.TilePoint;
        move.TileBudget.Observe(observedTile.X, observedTile.Y);
        if (move.Pending.Request.OptionId == "executor.move_to_tile" &&
            (move.TileBudget.Exceeded || (move.TileBudget.Remaining == 0 && observedTile != move.TargetTile)))
        {
            CompleteBlockedMove(move, "movement_tile_budget_exhausted");
            return;
        }

        if (TickNativeBusTransport(move))
        {
            return;
        }

        if (TickMovementIncidentalDialogue(move))
        {
            return;
        }

        if (TickMovementControlGate(move))
        {
            return;
        }

        if (move.OccupiedStartEgressTileToCenter == Game1.player.TilePoint)
        {
            move.OccupiedStartEgressTileToCenter = null;
            move.NeedsPathStartCentering = true;
        }

        if (move.NeedsPathStartCentering)
        {
            var pathStartTile = Game1.player.TilePoint;
            if (!IsFarmerCenteredOnTile(pathStartTile))
            {
                if (TryReleaseOccupiedPathStart(move, pathStartTile))
                {
                    return;
                }

                SettleFarmerOnTile(move, pathStartTile, "path_start");
                return;
            }

            StopAllMovement();
            move.CurrentDirection = null;
            move.NeedsPathStartCentering = false;
            move.StuckTicks = 0;
            move.LastPosition = Game1.player.Position;
            return;
        }

        var connectorCommitReady =
            move.AllowsLocationChange &&
            string.Equals(
                move.Pending.Request.OptionId,
                "executor.traverse_connector",
                StringComparison.Ordinal) &&
            (ManhattanDistance(
                    Game1.player.TilePoint,
                    move.TargetTile) <= 1 ||
                move.ConnectorActionTile.HasValue &&
                ManhattanDistance(
                    Game1.player.TilePoint,
                    move.ConnectorActionTile.Value) <= 1);
        if (!connectorCommitReady &&
            (string.Equals(
                 move.Pending.Request.OptionId,
                 "executor.move_to_tile",
                 StringComparison.Ordinal) ||
             string.Equals(
                 move.Pending.Request.OptionId,
                 "executor.traverse_connector",
                 StringComparison.Ordinal)) &&
            Game1.currentLocation is VolcanoDungeon volcano &&
            ImmediateVolcanoThreat(volcano))
        {
            if (!TryStartReactiveVolcanoCombat(
                    volcano,
                    "movement_immediate_threat"))
            {
                CompleteBlockedMove(
                    move,
                    "volcano_movement_unsafe_monster_window");
            }
            return;
        }

        if (Game1.player.TilePoint == move.TargetTile)
        {
            if (move.AllowsLocationChange)
            {
                move.PathIndex = move.Path.Count;
                move.StuckTicks = 0;
                move.LastPosition = Game1.player.Position;
                if (TryTriggerConnectorAction(move))
                {
                    if (!string.Equals(Game1.currentLocation.NameOrUniqueName, move.LocationId, StringComparison.Ordinal))
                    {
                        CompleteConnectorMoveAfterLocationChange(move);
                    }

                    return;
                }

                if (move.ConnectorExitDirection.HasValue)
                {
                    var beforeLocation = Game1.currentLocation.NameOrUniqueName;
                    StartMoving(move.ConnectorExitDirection.Value);
                    MovePlayerForTick();
                    if (!string.Equals(Game1.currentLocation.NameOrUniqueName, beforeLocation, StringComparison.Ordinal))
                    {
                        CompleteConnectorMoveAfterLocationChange(move);
                    }

                    move.Tick++;
                    if (!config.DisableMovementTimeouts && move.Tick > move.MaxTicks)
                    {
                        CompleteBlockedMove(move, "connector_boundary_warp_timeout");
                    }

                    return;
                }

                if (IsStepOntoConnectorKind(move.Pending.Request.ConnectorKind) &&
                    move.ConnectorActionTile.HasValue)
                {
                    var beforeLocation = Game1.currentLocation.NameOrUniqueName;
                    var warpStepDirection = DirectionTo(Game1.player.TilePoint, move.ConnectorActionTile.Value);
                    StartMoving(warpStepDirection);
                    MovePlayerForTick();
                    if (!string.Equals(Game1.currentLocation.NameOrUniqueName, beforeLocation, StringComparison.Ordinal))
                    {
                        CompleteConnectorMoveAfterLocationChange(move);
                    }

                    move.Tick++;
                    if (!config.DisableMovementTimeouts && move.Tick > move.MaxTicks)
                    {
                        CompleteBlockedMove(move, "connector_warp_step_timeout");
                    }

                    return;
                }

                move.Tick++;
                if (!config.DisableMovementTimeouts && move.Tick > move.MaxTicks)
                {
                    CompleteBlockedMove(move, "connector_target_reached_without_location_change");
                }

                return;
            }

            if (!IsFarmerCenteredOnTile(move.TargetTile))
            {
                SettleFarmerOnTile(move, move.TargetTile, "target_tile");
                return;
            }

            CompleteMove(move, "verified", new[] { "target_tile_reached", "target_tile_centered" });
            return;
        }

        if (move.PathIndex >= move.Path.Count)
        {
            if (move.AllowsLocationChange)
            {
                if (move.ConnectorActionTile.HasValue &&
                    IsStepOntoConnectorKind(
                        move.Pending.Request.ConnectorKind) &&
                    Game1.player.TilePoint ==
                        move.ConnectorActionTile.Value)
                {
                    StopAllMovement();
                    move.CurrentDirection = null;
                    move.Tick++;
                    if (!config.DisableMovementTimeouts &&
                        move.Tick > move.MaxTicks)
                    {
                        CompleteBlockedMove(
                            move,
                            "connector_warp_step_timeout");
                    }
                    return;
                }

                CompleteBlockedMove(move, "connector_path_exhausted_before_location_change");
                return;
            }

            CompleteMove(move, "observed_mismatch", new[] { "path_exhausted_before_target_tile" });
            return;
        }

        var currentTile = Game1.player.TilePoint;
        var nextTile = move.Path[move.PathIndex];
        if (currentTile == nextTile)
        {
            move.PathIndex++;
            move.StuckTicks = 0;
            move.LastPosition = Game1.player.Position;
            return;
        }

        if (TickInteriorDoor(move, currentTile, nextTile))
            return;

        // Native displacement can undo the last tile crossing. Resolve a pending
        // door first, then repair the route before spending any push budget.
        if (!AreAdjacent(currentTile, nextTile))
        {
            if (ReplanTileMove(move, avoidSoftObstacles: true))
            {
                StopAllMovement();
                move.CurrentDirection = null;
                return;
            }
            CompleteBlockedMove(move, "movement_path_desynchronized");
            return;
        }

        if (IsTileOccupiedByCharacter(Game1.currentLocation, nextTile))
        {
            TickTileMoveSoftObstacle(move, currentTile, nextTile);
            return;
        }

        if (!IsTileWalkable(Game1.currentLocation, nextTile))
        {
            if (TryClearRemovableObstacle(Game1.currentLocation, nextTile, move))
            {
                StopAllMovement();
                move.CurrentDirection = null;
                ReplanTileMove(move, avoidSoftObstacles: true);
                return;
            }

            if (ReplanTileMove(move, avoidSoftObstacles: true))
            {
                StopAllMovement();
                move.CurrentDirection = null;
                return;
            }

            CompleteBlockedMove(move, "movement_hard_obstacle_not_clearable");
            return;
        }

        var pathDirection = DirectionTo(currentTile, nextTile);
        var direction = pathDirection;
        var movedSinceLastTick =
            Vector2.DistanceSquared(
                move.LastPosition,
                Game1.player.Position) >= 0.01f;
        if (move.CurrentDirection.HasValue &&
            move.CurrentDirection.Value != direction &&
            movedSinceLastTick &&
            !HasReachedTurnCenter(currentTile, move.CurrentDirection.Value))
        {
            direction = move.CurrentDirection.Value;
        }
        if (direction == pathDirection &&
            (!movedSinceLastTick || move.SoftObstacleTicks > 0) &&
            IsNextNativeStepBlockedByCharacter(Game1.currentLocation, direction))
        {
            // The tile is clear, but the next step clips a character. The tile-only
            // replan would select the same step and restart the native push.
            TickTileMoveSoftObstacle(move, currentTile, nextTile, allowReplan: false);
            return;
        }

        move.SoftObstacleTicks = 0;
        move.LastPosition = Game1.player.Position;
        StartMovingIfNeeded(move, direction);
        MovePlayerForTick();

        if (Game1.player.TilePoint == nextTile)
        {
            move.PathIndex++;
        }

        if (!movedSinceLastTick)
        {
            move.StuckTicks++;
        }
        else
        {
            move.StuckTicks = 0;
            move.LastPosition = Game1.player.Position;
        }

        if (move.StuckTicks > NativeMovementStall.OrdinaryLimit)
        {
            CompleteBlockedMove(
                move,
                "movement_stuck_or_collision_blocked:" +
                "tile=" + currentTile.X + "," + currentTile.Y +
                ";next=" + nextTile.X + "," + nextTile.Y +
                ";direction=" + direction +
                ";can_move=" + Game1.player.CanMove.ToString().ToLowerInvariant() +
                ";using_tool=" + Game1.player.UsingTool.ToString().ToLowerInvariant() +
                ";menu=" + (Game1.activeClickableMenu?.GetType().FullName ?? "none") +
                ";standing_pixel=" + Game1.player.StandingPixel.X + "," + Game1.player.StandingPixel.Y);
            return;
        }

        move.Tick++;
        if (!config.DisableMovementTimeouts && move.Tick > move.MaxTicks)
        {
            CompleteBlockedMove(move, "movement_timeout");
        }
    }

    private bool TickMovementControlGate(ActiveTileMove move)
    {
        if (Game1.eventUp && Game1.CurrentEvent is { } currentEvent &&
            !OwnsStoryPlayerControlMove(move, currentEvent))
        {
            StopAllMovement("movement_story_event_interrupt");
            move.CurrentDirection = null;
            CompleteBlockedMove(
                move,
                "movement_interrupted_by_story_event:" + currentEvent.id);
            return true;
        }

        var gateOpen =
            !Game1.paused &&
            !Game1.globalFade &&
            !Game1.freezeControls &&
            !Game1.isWarping &&
            Game1.player.freezePause <= 0;
        if (gateOpen)
        {
            return false;
        }

        if (move.CurrentDirection.HasValue ||
            executorMovementLease.Direction.HasValue)
        {
            StopAllMovement("movement_native_control_gate_settling");
            move.CurrentDirection = null;
        }
        move.StuckTicks = 0;
        move.LastPosition = Game1.player.Position;
        move.Tick++;
        if (!config.DisableMovementTimeouts && move.Tick > move.MaxTicks)
        {
            CompleteBlockedMove(
                move,
                "movement_native_control_gate_timeout:" +
                "paused=" + Game1.paused.ToString().ToLowerInvariant() +
                ";global_fade=" + Game1.globalFade.ToString().ToLowerInvariant() +
                ";freeze_controls=" + Game1.freezeControls.ToString().ToLowerInvariant() +
                ";is_warping=" + Game1.isWarping.ToString().ToLowerInvariant() +
                ";event_up=" + Game1.eventUp.ToString().ToLowerInvariant() +
                ";freeze_pause=" + Game1.player.freezePause);
        }
        return true;
    }

    private bool TickMovementIncidentalDialogue(ActiveTileMove move)
    {
        if (Game1.activeClickableMenu is null)
        {
            ResetMovementIncidentalDialogue(move);
            ArmNativeSewerUnlockRetry(move);
            return false;
        }
        if (Game1.activeClickableMenu is not DialogueBox dialogue ||
            dialogue.isQuestion ||
            dialogue.characterDialogue is not null ||
            Game1.eventUp)
        {
            CompleteBlockedMove(
                move,
                "movement_interrupted_by_non_incidental_menu");
            return true;
        }

        StopAllMovement();
        move.CurrentDirection = null;
        move.StuckTicks = 0;
        move.LastPosition = Game1.player.Position;
        move.Tick++;

        if (!ReferenceEquals(move.IncidentalDialogueMenu, dialogue))
        {
            ResetMovementIncidentalDialogue(move);
            if (move.Pending.MovementIncidentalDialogues >= 8)
            {
                CompleteBlockedMove(
                    move,
                    "movement_incidental_dialogue_count_exceeded");
                return true;
            }
            move.IncidentalDialogueMenu = dialogue;
            move.Pending.MovementIncidentalDialogues++;
            move.MaxTicks += 600;
        }

        move.IncidentalDialogueTicks++;
        if (move.IncidentalDialogueTicks > 600)
        {
            CompleteBlockedMove(
                move,
                "movement_incidental_dialogue_timeout");
            return true;
        }

        switch (move.IncidentalDialogueStage)
        {
            case DialogueAdvanceStage.WaitTransition:
                if (dialogue.transitioning || dialogue.safetyTimer > 0)
                {
                    return true;
                }
                move.IncidentalDialogueStage = DialogueAdvanceStage.Press;
                return true;

            case DialogueAdvanceStage.Press:
                if (!TryApplySmapiLeftButtonOverride(
                        pressed: true,
                        out var pressReason))
                {
                    CompleteBlockedMove(
                        move,
                        "movement_incidental_dialogue_press_failed:" +
                            pressReason);
                    return true;
                }
                move.IncidentalDialoguePressAttempts++;
                move.IncidentalDialogueFinishedBeforePress =
                    dialogue.dialogueFinished;
                move.IncidentalDialogueTypingBeforePress =
                    dialogue.showTyping;
                move.IncidentalDialogueTransitioningBeforePress =
                    dialogue.transitioning;
                move.IncidentalDialogueButtonHeld = true;
                move.IncidentalDialogueStage =
                    DialogueAdvanceStage.ReleaseAfterAdvance;
                return true;

            case DialogueAdvanceStage.ReleaseAfterAdvance:
                if (!TryApplySmapiLeftButtonOverride(
                        pressed: false,
                        out var releaseReason))
                {
                    CompleteBlockedMove(
                        move,
                        "movement_incidental_dialogue_release_failed:" +
                            releaseReason);
                    return true;
                }
                move.IncidentalDialogueButtonHeld = false;
                move.IncidentalDialogueAdvanceWaitTicks = 0;
                move.IncidentalDialogueStage =
                    DialogueAdvanceStage.WaitAdvanceEffect;
                return true;

            case DialogueAdvanceStage.WaitAdvanceEffect:
                move.IncidentalDialogueAdvanceWaitTicks++;
                var dialogueChanged =
                    dialogue.dialogueFinished !=
                        move.IncidentalDialogueFinishedBeforePress ||
                    dialogue.showTyping !=
                        move.IncidentalDialogueTypingBeforePress ||
                    dialogue.transitioning !=
                        move.IncidentalDialogueTransitioningBeforePress;
                if (dialogueChanged ||
                    move.IncidentalDialogueAdvanceWaitTicks > 30)
                {
                    move.IncidentalDialogueStage =
                        DialogueAdvanceStage.CheckClose;
                }
                return true;

            case DialogueAdvanceStage.CheckClose:
                if (move.IncidentalDialoguePressAttempts >= 60)
                {
                    CompleteBlockedMove(
                        move,
                        "movement_incidental_dialogue_dismiss_budget_exceeded");
                    return true;
                }
                move.IncidentalDialogueStage =
                    dialogue.transitioning || dialogue.safetyTimer > 0
                        ? DialogueAdvanceStage.WaitTransition
                        : DialogueAdvanceStage.Press;
                return true;
        }

        throw new InvalidOperationException(
            "movement_incidental_dialogue_stage_invalid");
    }

    private void ResetMovementIncidentalDialogue(ActiveTileMove move)
    {
        ReleaseMovementIncidentalDialogueButton(move);
        move.IncidentalDialogueMenu = null;
        move.IncidentalDialogueStage = DialogueAdvanceStage.WaitTransition;
        move.IncidentalDialogueTicks = 0;
        move.IncidentalDialoguePressAttempts = 0;
        move.IncidentalDialogueAdvanceWaitTicks = 0;
        move.IncidentalDialogueFinishedBeforePress = false;
        move.IncidentalDialogueTypingBeforePress = false;
        move.IncidentalDialogueTransitioningBeforePress = false;
    }

    private static void ArmNativeSewerUnlockRetry(ActiveTileMove move)
    {
        if (move.SewerOpenedAtStart ||
            move.SewerUnlockObserved ||
            !move.ConnectorActionAttempted ||
            !string.Equals(
                move.Pending.Request.ConnectorKind,
                "action_warp",
                StringComparison.OrdinalIgnoreCase) ||
            Game1.player?.mailReceived.Contains("OpenedSewer") != true)
        {
            return;
        }

        var actionTile = move.ConnectorActionTile ?? move.TargetTile;
        var action = Game1.currentLocation?.doesTileHaveProperty(
            actionTile.X,
            actionTile.Y,
            "Action",
            "Buildings");
        var actionType = action?.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.Equals(actionType, "EnterSewer", StringComparison.OrdinalIgnoreCase))
            return;

        move.SewerUnlockObserved = true;
        move.ConnectorActionAttempted = false;
    }

    private void ReleaseMovementIncidentalDialogueButton(
        ActiveTileMove move)
    {
        if (!move.IncidentalDialogueButtonHeld)
        {
            return;
        }
        TryApplySmapiLeftButtonOverride(pressed: false, out _);
        move.IncidentalDialogueButtonHeld = false;
    }

    private static bool IsFarmerCenteredOnTile(Point tile)
    {
        var center = Game1.player.StandingPixel;
        var targetX = tile.X * Game1.tileSize + Game1.tileSize / 2;
        var targetY = tile.Y * Game1.tileSize + Game1.tileSize / 2;
        var tolerance = Math.Max(
            2,
            (int)Math.Ceiling(Game1.player.getMovementSpeed() / 2f));
        return Math.Abs(center.X - targetX) <= tolerance &&
            Math.Abs(center.Y - targetY) <= tolerance;
    }

    private static bool HasReachedTurnCenter(Point tile, int currentDirection)
    {
        var center = Game1.player.StandingPixel;
        var targetX = tile.X * Game1.tileSize + Game1.tileSize / 2;
        var targetY = tile.Y * Game1.tileSize + Game1.tileSize / 2;
        var tolerance = Math.Max(
            2,
            (int)Math.Ceiling(Game1.player.getMovementSpeed() / 2f));
        return currentDirection switch
        {
            0 => center.Y <= targetY + tolerance,
            1 => center.X >= targetX - tolerance,
            2 => center.Y >= targetY - tolerance,
            3 => center.X <= targetX + tolerance,
            _ => true
        };
    }

    private void SettleFarmerOnTile(
        ActiveTileMove move,
        Point tile,
        string phase)
    {
        var currentPosition = Game1.player.Position;
        var movedSinceLastTick =
            Vector2.DistanceSquared(move.LastPosition, currentPosition) >= 0.01f;
        var center = Game1.player.StandingPixel;
        var targetCenter = new Point(
            tile.X * Game1.tileSize + Game1.tileSize / 2,
            tile.Y * Game1.tileSize + Game1.tileSize / 2);
        var direction = DirectionToPixel(
            center,
            targetCenter,
            Game1.player.FacingDirection);

        move.LastPosition = currentPosition;
        StartMovingIfNeeded(move, direction);
        MovePlayerForTick();

        move.StuckTicks = movedSinceLastTick ? 0 : move.StuckTicks + 1;
        // Entering the tile can precede clearing a character at its center.
        // Keep the same input lease; only actual displacement resets StuckTicks.
        var wasPushing = move.SoftObstacleTicks > 0;
        var nativeContact = move.StuckTicks >= NativeMovementStall.OrdinaryLimit &&
            IsNextNativeStepBlockedByCharacter(Game1.currentLocation, direction);
        move.SoftObstacleTicks = nativeContact ? move.SoftObstacleTicks + 1 : 0;
        if (NativeMovementStall.CenteringTimedOut(move.StuckTicks, nativeContact, wasPushing))
        {
            CompleteBlockedMove(
                move,
                "movement_" + phase + "_centering_stuck_or_collision_blocked");
            return;
        }

        move.Tick++;
        if (!config.DisableMovementTimeouts && move.Tick > move.MaxTicks)
        {
            CompleteBlockedMove(move, "movement_" + phase + "_centering_timeout");
        }
    }

    private bool TryTriggerConnectorAction(ActiveTileMove move)
    {
        if (move.ConnectorActionAttempted)
        {
            return false;
        }

        var kind = move.Pending.Request.ConnectorKind;
        if (!IsActionConnectorKind(kind))
        {
            return false;
        }

        move.ConnectorActionAttempted = true;
        var actionTile = move.ConnectorActionTile ?? move.TargetTile;

        if (string.Equals(
                kind,
                "native_bus_transport",
                StringComparison.OrdinalIgnoreCase))
        {
            TriggerNativeBusTransport(move, actionTile);
            return true;
        }

        if (string.Equals(kind, "building_door", StringComparison.OrdinalIgnoreCase))
        {
            if (!ValidateBuildingDoorConnector(move, actionTile))
            {
                return true;
            }
        }
        else
        {
            var rawAction = Game1.currentLocation.doesTileHaveProperty(actionTile.X, actionTile.Y, "Action", "Buildings");
            if (string.IsNullOrWhiteSpace(rawAction))
            {
                CompleteBlockedMove(move, "connector_action_property_missing");
                return true;
            }

            var actionType = rawAction.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            if (!IsConnectorActionTypeWhitelisted(actionType))
            {
                CompleteBlockedMove(move, "connector_action_type_not_whitelisted");
                return true;
            }

            if (string.Equals(kind, "locked_door_warp", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(actionType, "LockedDoorWarp", StringComparison.OrdinalIgnoreCase))
            {
                CompleteBlockedMove(move, "connector_action_type_mismatch");
                return true;
            }

            if (string.Equals(kind, "action_warp", StringComparison.OrdinalIgnoreCase) &&
                !IsActionWarpConnectorActionType(actionType))
            {
                CompleteBlockedMove(move, "connector_action_type_mismatch");
                return true;
            }
        }

        Game1.player.faceDirection(DirectionTo(Game1.player.TilePoint, actionTile));
        var handled = Game1.currentLocation.checkAction(
            new TileLocation(actionTile.X, actionTile.Y),
            new TileRectangle(Game1.viewport.X, Game1.viewport.Y, Game1.viewport.Width, Game1.viewport.Height),
            Game1.player);
        if (!handled)
        {
            CompleteBlockedMove(move, "connector_action_not_handled");
        }

        return true;
    }

    private static int? ParseIntPart(string[] parts, int index)
    {
        return index >= 0 && index < parts.Length && int.TryParse(parts[index], out var value)
            ? value
            : null;
    }

    private void CompleteConnectorMoveAfterLocationChange(ActiveTileMove move)
    {
        ReleaseMovementIncidentalDialogueButton(move);
        StopAllMovement();
        activeTileMove = null;

        var request = move.Pending.Request;
        var observedLocation = Game1.currentLocation?.NameOrUniqueName ?? string.Empty;
        var observedTile = Game1.player.TilePoint;
        var reasons = new List<string>();

        if (!string.Equals(observedLocation, request.ExpectedTargetLocation, StringComparison.Ordinal))
        {
            reasons.Add("connector_unexpected_target_location");
        }

        if (request.ExpectedArrivalTileX.HasValue && request.ExpectedArrivalTileY.HasValue)
        {
            var expectedArrival = new Point(request.ExpectedArrivalTileX.Value, request.ExpectedArrivalTileY.Value);
            if (observedTile != expectedArrival)
            {
                reasons.Add("connector_native_arrival_tile_adjusted");
            }
        }

        var verified = string.Equals(
            observedLocation,
            request.ExpectedTargetLocation,
            StringComparison.Ordinal);
        if (move.SewerUnlockObserved)
        {
            if (!Game1.player.mailReceived.Contains("OpenedSewer"))
            {
                verified = false;
                reasons.Add("connector_enter_sewer_unlock_receipt_missing");
            }
            else
            {
                reasons.Add("connector_enter_sewer_unlock_then_warp_observed");
            }
        }
        if (string.Equals(
                request.ConnectorKind,
                "native_bus_transport",
                StringComparison.OrdinalIgnoreCase))
        {
            if (!move.NativeBusResponseSelected)
            {
                verified = false;
                reasons.Add("native_bus_yes_response_not_observed");
            }

            if (!NativeBusTicket.MatchesPayment(move.NativeBusFare, move.StartMoney, Game1.player.Money))
            {
                verified = false;
                reasons.Add("native_bus_money_receipt_mismatch");
            }
            else
            {
                reasons.Add(string.Equals(
                        move.LocationId,
                        "BusStop",
                        StringComparison.OrdinalIgnoreCase)
                    ? "native_bus_ticket_price_" + move.NativeBusFare.ToString(CultureInfo.InvariantCulture) + "_observed"
                    : "native_bus_return_preserved_money");
            }
        }
        if (verified && reasons.Count == 0)
        {
            reasons.Add("connector_location_changed_as_expected");
        }

        move.Pending.Completion.SetResult(new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = verified ? "applied" : "blocked",
            FeedbackAvailable = true,
            StartedAt = move.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            ActualTicks = move.Tick,
            PrimitiveKind = "traverse_connector",
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = reasons.ToArray(),
            RequestedEffect = ConnectorRequestedEffect(request),
            ObservedEffect = ConnectorObservedEffect() +
                ";player.money=" + Game1.player.Money +
                MovementCostSuffix(move.Pending),
            BlockReasons = verified ? Array.Empty<string>() : reasons.ToArray(),
            ChangedFacts = ConnectorChangedFacts(
                    move.Pending,
                    move.LocationId,
                    move.StartTile,
                    observedLocation,
                    observedTile)
                .Append(new SimulatedFactChange
                {
                    Path = "player.money",
                    Before = move.StartMoney.ToString(CultureInfo.InvariantCulture),
                    After = Game1.player.Money.ToString(CultureInfo.InvariantCulture)
                })
                .ToArray()
        });
    }

    private static string MovementCostSuffix(PendingExecution pending)
    {
        return pending.MovementExtraTicks > 0 ||
            pending.MovementClearanceActions > 0 ||
            pending.MovementIncidentalDialogues > 0
            ? ";movement_extra_ticks=" + pending.MovementExtraTicks +
                ";clearance_actions=" + pending.MovementClearanceActions +
                ";incidental_dialogues=" +
                pending.MovementIncidentalDialogues
            : string.Empty;
    }

    private static SimulatedFactChange[] MovementChangedFacts(PendingExecution pending, Point startTile, Point observedTile)
    {
        return pending.ChangedFacts
            .Prepend(new SimulatedFactChange
            {
                Path = "player.tile",
                Before = startTile.X + "," + startTile.Y,
                After = observedTile.X + "," + observedTile.Y
            })
            .ToArray();
    }

    private static SimulatedFactChange[] ConnectorChangedFacts(PendingExecution pending, string startLocation, Point startTile, string observedLocation, Point observedTile)
    {
        return pending.ChangedFacts
            .Prepend(new SimulatedFactChange
            {
                Path = "player.tile",
                Before = startTile.X + "," + startTile.Y,
                After = observedTile.X + "," + observedTile.Y
            })
            .Prepend(new SimulatedFactChange
            {
                Path = "player.location_id",
                Before = startLocation,
                After = observedLocation
            })
            .ToArray();
    }

}
