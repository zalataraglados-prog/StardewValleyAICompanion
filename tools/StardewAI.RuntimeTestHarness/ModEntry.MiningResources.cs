using HarmonyLib;
using Microsoft.Xna.Framework;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.Contracts.Execution;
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
    private void StartSetupMineFishingFloor(PendingExecution pending)
    {
        var request = pending.Request;
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            pending.Completion.SetResult(Blocked(request, reasons.ToArray()));
            return;
        }

        if (!request.MineLevel.HasValue || request.MineLevel.Value < 80 || request.MineLevel.Value > 120)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "debug_setup_mine_fishing_floor", "current_location.mine_area=80;can_fish_here=true", "mine_level=" + request.MineLevel, "mine_fishing_fixture_level_not_in_lava_area"));
            return;
        }

        var beforeLocation = Game1.currentLocation?.NameOrUniqueName ?? string.Empty;
        var prerequisiteFacts = EnsureMineFishingFixtureEquipment();
        activeMineFishingSetup = new ActiveMineFishingSetup(pending, request.MineLevel.Value, beforeLocation, prerequisiteFacts);
        Game1.enterMine(request.MineLevel.Value);
    }

    private void StartMineStone(PendingExecution pending)
    {
        var request = pending.Request;
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            pending.Completion.SetResult(Blocked(request, reasons.ToArray()));
            return;
        }

        if (!request.TargetTileX.HasValue || !request.TargetTileY.HasValue)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "mine_stone", "mining.objects[target].is_breakable_stone=false", "target=missing", "mine_stone_target_tile_required"));
            return;
        }

        var target = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var mine = Game1.currentLocation as MineShaft;
        var pickaxe = FindTool<Pickaxe>();
        var requested = "mining.objects[" + target.X + "," + target.Y + "].is_breakable_stone=false;native_tool=Pickaxe";
        if (mine is null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "mine_stone", requested, MineStoneObservedEffect(target), "mine_stone_requires_loaded_mineshaft"));
            return;
        }

        var tile = new Vector2(target.X, target.Y);
        if (!mine.objects.TryGetValue(tile, out var stone) || !stone.IsBreakableStone())
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "mine_stone", requested, MineStoneObservedEffect(target), "mine_stone_target_not_breakable_stone"));
            return;
        }

        if (pickaxe is null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "mine_stone", requested, MineStoneObservedEffect(target), "mine_stone_pickaxe_unavailable"));
            return;
        }

        if (Game1.player.Stamina <= 0f)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "mine_stone", requested, MineStoneObservedEffect(target), "mine_stone_energy_exhausted"));
            return;
        }

        var maxMovementTiles = Math.Clamp(request.MaxMovementTiles ?? 512, 1, 512);
        var requestedStand = request.StandTileX.HasValue && request.StandTileY.HasValue
            ? new Point(request.StandTileX.Value, request.StandTileY.Value)
            : (Point?)null;
        var path = BuildCompilerAdjacentPath(mine, target, requestedStand, maxMovementTiles, out var moveReason);

        activeMineStone = new ActiveMineStone(
            pending,
            mine.NameOrUniqueName,
            target,
            path ?? new List<Point>(),
            pickaxe,
            stone.QualifiedItemId,
            stone.MinutesUntilReady,
            Game1.player.Stamina,
            Math.Clamp(request.MaxCrops, 1, 64),
            maxMovementTiles,
            requestedStand,
            requested);
    }

    private static List<Point>? BuildCompilerAdjacentPath(
        MineShaft mine,
        Point target,
        Point? requestedStand,
        int maxMovementTiles,
        out string blockReason)
    {
        blockReason = string.Empty;
        if (requestedStand.HasValue &&
            AreAdjacent(requestedStand.Value, target) &&
            IsTileOnMap(mine, requestedStand.Value) &&
            IsTileWalkable(mine, requestedStand.Value) &&
            !IsTileOccupiedByCharacter(mine, requestedStand.Value))
        {
            var requestedPath = TryBuildTilePath(
                mine,
                Game1.player.TilePoint,
                requestedStand.Value,
                maxMovementTiles,
                out blockReason,
                avoidSoftObstacles: true,
                allowRemovableObstacles: false);
            if (requestedPath is not null)
            {
                return requestedPath;
            }
        }

        return BuildAdjacentToolPath(
            mine,
            target,
            maxMovementTiles,
            out blockReason,
            avoidSoftObstacles: true,
            allowRemovableObstacles: false);
    }

    private static List<Point>? BuildCompilerMineExitPath(
        MineShaft mine,
        Point target,
        Point? requestedStand,
        int maxMovementTiles,
        out string blockReason)
    {
        blockReason = string.Empty;
        var stands = new List<Point>();
        if (requestedStand.HasValue && ManhattanDistance(requestedStand.Value, target) is >= 1 and <= 2)
        {
            stands.Add(requestedStand.Value);
        }
        for (var offsetX = -2; offsetX <= 2; offsetX++)
        {
            for (var offsetY = -2; offsetY <= 2; offsetY++)
            {
                var distance = Math.Abs(offsetX) + Math.Abs(offsetY);
                if (distance is >= 1 and <= 2)
                {
                    stands.Add(new Point(target.X + offsetX, target.Y + offsetY));
                }
            }
        }

        foreach (var stand in stands.Distinct().OrderBy(point => ManhattanDistance(Game1.player.TilePoint, point)))
        {
            if (!IsTileOnMap(mine, stand) || !IsTileWalkable(mine, stand) || IsTileOccupiedByCharacter(mine, stand))
            {
                continue;
            }
            var path = TryBuildTilePath(
                mine,
                Game1.player.TilePoint,
                stand,
                maxMovementTiles,
                out blockReason,
                avoidSoftObstacles: true,
                allowRemovableObstacles: false);
            if (path is not null)
            {
                return path;
            }
        }

        blockReason = string.IsNullOrWhiteSpace(blockReason) ? "mine_exit_interaction_stand_unreachable" : blockReason;
        return null;
    }

    private void TickMineStone()
    {
        if (activeMineStone is null)
        {
            return;
        }

        var active = activeMineStone;
        try
        {
            TickMineStoneCore(active);
        }
        catch (Exception ex)
        {
            CompleteMineStoneBlocked(active, "mine_stone_execution_exception:" + ex.GetType().Name);
        }
    }

    private void TickMineStoneCore(ActiveMineStone active)
    {
        active.ElapsedTicks++;
        if (!Context.IsWorldReady || Game1.currentLocation is not MineShaft mine ||
            !string.Equals(mine.NameOrUniqueName, active.LocationId, StringComparison.Ordinal))
        {
            CompleteMineStoneBlocked(active, "mine_stone_location_changed_or_world_unavailable");
            return;
        }

        if (NativeCombatBudget.ParentTimedOut(active.ElapsedTicks, active.CombatInterruptedTicks, active.MaxTicks))
        {
            CompleteMineStoneBlocked(active, "mine_stone_timeout");
            return;
        }

        var currentPlayerTile = Game1.player.TilePoint;
        active.LastObservedTile = currentPlayerTile;

        var targetVector = new Vector2(active.Target.X, active.Target.Y);
        if (!mine.objects.TryGetValue(targetVector, out var current))
        {
            TickRemovedMineStone(active);
            return;
        }

        if (!current.IsBreakableStone() || !string.Equals(current.QualifiedItemId, active.QualifiedItemId, StringComparison.Ordinal))
        {
            CompleteMineStoneBlocked(active, "mine_stone_runtime_target_drift");
            return;
        }

        if (active.Lifecycle.Phase == NativeToolActionPhase.Ready &&
            ImmediateMiningThreat(mine))
        {
            StopAllMovement();
            if (!HasReactiveMineWeapon())
            {
                CompleteMineStoneBlocked(active, "mine_stone_unarmed_threat_replan");
                return;
            }
            active.CombatInterrupted = true;
            active.CombatInterruptedTicks++;
            return;
        }
        active.CombatInterrupted = false;

        if (active.Lifecycle.Phase == NativeToolActionPhase.Ready &&
            !AreAdjacent(Game1.player.TilePoint, active.Target))
        {
            if (active.PathIndex >= active.Path.Count)
            {
                if (!TryReplanMineStone(active, mine, out var exhaustedReason))
                {
                    DelayOrBlockMineStoneReplan(active, "mine_stone_dynamic_path_unavailable:" + exhaustedReason);
                }
                return;
            }

            var next = active.Path[active.PathIndex];
            if (Game1.player.TilePoint == next)
            {
                if (!AdvanceMineStonePath(active))
                {
                    return;
                }
                active.StuckTicks = 0;
                return;
            }

            if (!IsTileWalkable(mine, next) || IsTileOccupiedByCharacter(mine, next))
            {
                StopAllMovement();
                if (!TryReplanMineStone(active, mine, out var changedReason))
                {
                    DelayOrBlockMineStoneReplan(active, "mine_stone_dynamic_path_unavailable:" + changedReason);
                }
                return;
            }

            active.PathFailureTicks = 0;
            var movedSinceLastTick = Vector2.DistanceSquared(active.LastPosition, Game1.player.Position) >= 0.01f;
            active.LastPosition = Game1.player.Position;
            StartMoving(DirectionTo(Game1.player.TilePoint, next));
            MovePlayerForTick();
            if (Game1.player.TilePoint == next)
            {
                if (!AdvanceMineStonePath(active))
                {
                    return;
                }
            }

            if (!movedSinceLastTick)
            {
                active.StuckTicks++;
                if (active.StuckTicks > 45)
                {
                    StopAllMovement();
                    if (!TryReplanMineStone(active, mine, out var stuckReason))
                    {
                        DelayOrBlockMineStoneReplan(active, "mine_stone_movement_stuck:" + stuckReason);
                    }
                }
            }
            else
            {
                active.StuckTicks = 0;
            }
            return;
        }

        StopAllMovement();
        if (active.Lifecycle.Phase == NativeToolActionPhase.Ready &&
            active.SwingCount >= active.MaxSwings)
        {
            CompleteMineStoneBlocked(active, "mine_stone_max_swings_exceeded");
            return;
        }

        // Never abandon an already issued swing before its release and native receipt.
        if (active.Lifecycle.Phase == NativeToolActionPhase.Ready &&
            Game1.player.Stamina <= PickaxeEnergyPolicy.WholeEnergy(Game1.player.MiningLevel, active.Pickaxe.isEfficient.Value, 1))
        {
            CompleteMineStoneBlocked(active, "mine_stone_energy_exhausted");
            return;
        }

        var decision = active.Lifecycle.Advance(ObserveNativeToolAction());
        switch (decision.Command)
        {
            case NativeToolActionCommand.Press:
                SelectTool(active.Pickaxe);
                Game1.player.faceDirection(DirectionTo(Game1.player.TilePoint, active.Target));
                Game1.player.lastClick = new Vector2(active.Target.X * Game1.tileSize, active.Target.Y * Game1.tileSize);
                Game1.player.BeginUsingTool();
                return;

            case NativeToolActionCommand.Release:
                Game1.player.EndUsingTool();
                return;

            case NativeToolActionCommand.CycleCompleted:
                RecordMineStoneCompletedSwing(active, current.MinutesUntilReady);
                return;

            case NativeToolActionCommand.Block:
                WriteExecutorDiagnosticDump(decision.Reason);
                CompleteMineStoneBlocked(active, "mine_stone_" + decision.Reason);
                return;
        }
    }

    private void TickRemovedMineStone(ActiveMineStone active)
    {
        if (active.Lifecycle.Phase == NativeToolActionPhase.Ready)
        {
            if (active.SwingCount > 0)
            {
                CompleteMineStone(active);
            }
            else
            {
                CompleteMineStoneBlocked(active, "mine_stone_target_removed_before_native_action");
            }
            return;
        }

        var decision = active.Lifecycle.Advance(ObserveNativeToolAction());
        switch (decision.Command)
        {
            case NativeToolActionCommand.Release:
                Game1.player.EndUsingTool();
                return;

            case NativeToolActionCommand.CycleCompleted:
                active.SwingCount++;
                if (active.ObservedHealth.Count == 0 || active.ObservedHealth[^1] != 0)
                {
                    active.ObservedHealth.Add(0);
                }
                CompleteMineStone(active);
                return;

            case NativeToolActionCommand.Block:
                WriteExecutorDiagnosticDump(decision.Reason);
                CompleteMineStoneBlocked(active, "mine_stone_" + decision.Reason);
                return;
        }
    }

    private bool AdvanceMineStonePath(ActiveMineStone active)
    {
        active.PathIndex++;
        active.MovementTiles++;
        if (active.MovementTiles <= active.MaxMovementTiles ||
            AreAdjacent(Game1.player.TilePoint, active.Target))
        {
            return true;
        }

        CompleteMineStoneBlocked(
            active,
            "mine_stone_movement_budget_exceeded");
        return false;
    }

    private static bool TryReplanMineStone(ActiveMineStone active, MineShaft mine, out string blockReason)
    {
        var remainingMovementTiles = active.MaxMovementTiles - active.MovementTiles;
        if (remainingMovementTiles <= 0)
        {
            blockReason = "movement_budget_exhausted";
            return false;
        }

        var path = BuildCompilerAdjacentPath(
            mine,
            active.Target,
            active.RequestedStand,
            remainingMovementTiles,
            out blockReason);
        if (path is null)
        {
            return false;
        }

        active.Path = path;
        active.PathIndex = 0;
        active.StuckTicks = 0;
        active.PathFailureTicks = 0;
        active.LastPosition = Game1.player.Position;
        return true;
    }

    private void DelayOrBlockMineStoneReplan(ActiveMineStone active, string reason)
    {
        active.PathFailureTicks++;
        if (active.PathFailureTicks > 180)
        {
            CompleteMineStoneBlocked(active, reason);
        }
    }

    private static void RecordMineStoneCompletedSwing(ActiveMineStone active, int remainingHealth)
    {
        active.SwingCount++;
        active.ObservedHealth.Add(remainingHealth);
        active.Lifecycle.Reset();
    }

    private void CompleteMineStone(ActiveMineStone active)
    {
        StopAllMovement();
        activeMineStone = null;
        var request = active.Pending.Request;
        active.Pending.Completion.SetResult(new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "applied",
            FeedbackAvailable = true,
            EnergyBefore = active.StaminaBefore,
            EnergyAfter = Game1.player.Stamina,
            TargetLocation = active.LocationId,
            TargetTileX = active.Target.X,
            TargetTileY = active.Target.Y,
            ToolQualifiedItemId = active.Pickaxe.QualifiedItemId,
            ToolUpgradeLevel = active.Pickaxe.UpgradeLevel,
            ActualTicks = active.ElapsedTicks,
            TrainingImpactScope = "executor_calibration",
            StartedAt = active.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = "mine_stone",
            PrimitiveVerificationStatus = "verified",
            PrimitiveVerificationReasons = new[] { "native_pickaxe_lifecycle_removed_breakable_stone", "native_swing_count=" + active.SwingCount },
            RequestedEffect = active.RequestedEffect,
            ObservedEffect = MineStoneObservedEffect(active.Target) + ";health_sequence=" + string.Join(",", active.ObservedHealth) + ";native_swings=" + active.SwingCount,
            ChangedFacts = new[]
            {
                new SimulatedFactChange { Path = "mining.objects[" + active.Target.X + "," + active.Target.Y + "]", Before = active.QualifiedItemId + ":health=" + active.HealthBefore, After = "removed" },
                new SimulatedFactChange { Path = "player.energy", Before = active.StaminaBefore.ToString("0.###"), After = Game1.player.Stamina.ToString("0.###") }
            }
        });
    }

    private void CompleteMineStoneBlocked(ActiveMineStone active, string reason)
    {
        StopAllMovement();
        if (active.Lifecycle.Phase != NativeToolActionPhase.Ready &&
            ReferenceEquals(Game1.player.CurrentTool, active.Pickaxe))
        {
            Game1.player.completelyStopAnimatingOrDoingAction();
        }
        activeMineStone = null;
        active.Pending.Completion.SetResult(BlockedWithPrimitive(active.Pending.Request, "mine_stone", active.RequestedEffect, MineStoneObservedEffect(active.Target) + ";native_swings=" + active.SwingCount, reason));
    }

    private static string MineStoneObservedEffect(Point target)
    {
        var location = Game1.currentLocation as MineShaft;
        var tile = new Vector2(target.X, target.Y);
        var state = location?.objects.TryGetValue(tile, out var obj) == true
            ? obj.QualifiedItemId + ":breakable=" + obj.IsBreakableStone().ToString().ToLowerInvariant() + ":health=" + obj.MinutesUntilReady
            : "removed_or_missing";
        return "location=" + (location?.NameOrUniqueName ?? "none") + ";player.tile=" + Game1.player.TilePoint.X + "," + Game1.player.TilePoint.Y + ";target=" + target.X + "," + target.Y + ";stone=" + state;
    }

    private void StartResourceClump(PendingExecution pending)
    {
        var request = pending.Request;
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            pending.Completion.SetResult(Blocked(request, reasons.ToArray()));
            return;
        }

        var farmRequest = request.OptionId == "executor.break_farm_resource_clump";
        var currentLocationRequest = request.OptionId == "executor.break_current_location_resource_clump";
        if (!request.TargetTileX.HasValue || !request.TargetTileY.HasValue ||
            !request.StandTileX.HasValue || !request.StandTileY.HasValue ||
            !request.ResourceClumpTileX.HasValue || !request.ResourceClumpTileY.HasValue ||
            !request.ResourceClumpWidth.HasValue || !request.ResourceClumpHeight.HasValue ||
            !request.ResourceClumpParentSheetIndex.HasValue || !request.ToolSlotIndex.HasValue)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                request,
                "break_resource_clump",
                (farmRequest ? "farm" : "mining") + ".resource_clumps[anchor].present=false",
                "request=missing_typed_clump_fields",
                "resource_clump_typed_target_fields_required"));
            return;
        }

        GameLocation location;
        if (farmRequest)
        {
            if (Game1.currentLocation is not Farm farm)
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "break_resource_clump",
                    "farm.resource_clumps[anchor].present=false",
                    "location=not_loaded_farm",
                    "farm_resource_clump_requires_loaded_farm"));
                return;
            }
            location = farm;
        }
        else if (currentLocationRequest)
        {
            location = Game1.currentLocation;
        }
        else if (Game1.currentLocation is MineShaft mine)
        {
            location = mine;
        }
        else
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                request,
                "break_resource_clump",
                "mining.resource_clumps[anchor].present=false",
                "location=not_loaded_mineshaft",
                "resource_clump_requires_loaded_mineshaft"));
            return;
        }

        var anchor = new Point(request.ResourceClumpTileX.Value, request.ResourceClumpTileY.Value);
        var hitTile = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var stand = new Point(request.StandTileX.Value, request.StandTileY.Value);
        var clump = location.resourceClumps.FirstOrDefault(candidate =>
            (int)candidate.Tile.X == anchor.X &&
            (int)candidate.Tile.Y == anchor.Y &&
            candidate.width.Value == request.ResourceClumpWidth.Value &&
            candidate.height.Value == request.ResourceClumpHeight.Value &&
            candidate.parentSheetIndex.Value == request.ResourceClumpParentSheetIndex.Value);
        var factPathPrefix = farmRequest
            ? "farm.resource_clumps"
            : currentLocationRequest
                ? "current_location.resource_clumps"
                : "mining.resource_clumps";
        var requested = factPathPrefix + "[" + anchor.X + "," + anchor.Y + "].present=false;native_tool=" + request.RequiredToolKind;
        if (clump is null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "resource_clump_target_not_found_or_drifted"));
            return;
        }
        if (!ResourceClumpContainsTile(clump, hitTile) ||
            !AreAdjacent(stand, hitTile) ||
            ResourceClumpContainsTile(clump, stand))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "resource_clump_hit_or_stand_geometry_invalid"));
            return;
        }
        if (!TryResourceClumpRequirement(clump.parentSheetIndex.Value, out var requiredToolKind, out var minimumUpgradeLevel) ||
            !string.Equals(requiredToolKind, request.RequiredToolKind, StringComparison.Ordinal) ||
            (farmRequest && clump.parentSheetIndex.Value is not ResourceClump.stumpIndex and not ResourceClump.hollowLogIndex) ||
            (!farmRequest && !currentLocationRequest &&
                (!IsSupportedMiningResourceClumpIndex(
                        clump.parentSheetIndex.Value) ||
                    clump.GetType() != typeof(ResourceClump) ||
                    !string.Equals(
                        request.TargetRuntimeType,
                        typeof(ResourceClump).FullName,
                        StringComparison.Ordinal))) ||
            (currentLocationRequest && (clump.GetType() != typeof(ResourceClump) || !clump.IsGreenRainBush() ||
                !string.Equals(request.TargetRuntimeType, typeof(ResourceClump).FullName, StringComparison.Ordinal))))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "resource_clump_type_unsupported_or_requirement_mismatch"));
            return;
        }
        if (request.ToolSlotIndex.Value < 0 ||
            request.ToolSlotIndex.Value >= Game1.player.Items.Count ||
            Game1.player.Items[request.ToolSlotIndex.Value] is not Tool tool ||
            !ResourceClumpToolMatches(tool, requiredToolKind) ||
            ResourceClumpEffectiveUpgradeLevel(tool) < minimumUpgradeLevel)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "resource_clump_required_tool_or_upgrade_unavailable"));
            return;
        }
        if (!IsTileOnMap(location, stand) || !IsTileWalkable(location, stand) || IsTileOccupiedByCharacter(location, stand))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "resource_clump_compiler_stand_tile_invalid"));
            return;
        }
        if (Game1.player.Stamina <= 0f)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "resource_clump_energy_exhausted"));
            return;
        }
        if (farmRequest &&
            request.ExpectedForagingExperienceDelta != 25)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                request,
                "break_resource_clump",
                requested,
                ResourceClumpObservedEffect(location, anchor),
                "farm_resource_clump_foraging_experience_projection_drifted"));
            return;
        }

        var expectedOutputs = Array.Empty<ClearanceOutputItemExpectation>();
        var outputCountsBefore = Array.Empty<int>();
        var possibleSecretNoteQualifiedItemId = string.Empty;
        var secretNoteCountBefore = 0;
        if (farmRequest &&
            !string.IsNullOrWhiteSpace(request.ExpectedOutputItemsJson))
        {
            if (!TryParseClearanceOutputItems(
                    request.ExpectedOutputItemsJson,
                    out expectedOutputs) ||
                !FarmResourceClumpMinimumProjectionMatches(
                    clump,
                    expectedOutputs))
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "break_resource_clump",
                    requested,
                    ResourceClumpObservedEffect(location, anchor),
                    "farm_resource_clump_output_projection_drifted"));
                return;
            }
            outputCountsBefore = expectedOutputs
                .Select(output => CountResourceClumpOutput(location, output))
                .ToArray();
        }
        else if (currentLocationRequest)
        {
            if (request.ExpectedForagingExperienceDelta != 15 ||
                !TryParseClearanceOutputItems(request.ExpectedOutputItemsJson, out expectedOutputs) ||
                expectedOutputs.Length is < 2 or > 3 ||
                !GreenRainCoreProjectionMatches(clump, expectedOutputs))
            {
                pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "green_rain_resource_clump_output_projection_drifted"));
                return;
            }
            outputCountsBefore = expectedOutputs
                .Select(output => CountResourceClumpOutput(location, output))
                .ToArray();
            var outputItemIds = expectedOutputs
                .Select(output => output.QualifiedItemId)
                .ToArray();
            var resourceQuestReason = ValidateQuestResourceSourceTarget(request, outputItemIds);
            if (!string.IsNullOrWhiteSpace(resourceQuestReason))
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "break_resource_clump",
                    requested,
                    ResourceClumpObservedEffect(location, anchor),
                    resourceQuestReason));
                return;
            }
            if (!ValidateSpecialOrderCollectSourceTarget(
                    request,
                    outputItemIds,
                    out var specialOrderReason))
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "break_resource_clump",
                    requested,
                    ResourceClumpObservedEffect(location, anchor),
                    specialOrderReason));
                return;
            }
            possibleSecretNoteQualifiedItemId = location.InIslandContext() ? "(O)842" : "(O)79";
            secretNoteCountBefore = CountBushOutput(location, possibleSecretNoteQualifiedItemId, 0);
        }
        else if (!farmRequest)
        {
            if (!TryParseClearanceOutputItems(
                    request.ExpectedOutputItemsJson,
                    out expectedOutputs) ||
                expectedOutputs.Length == 0 ||
                !MiningResourceClumpCoreProjectionMatches(
                    clump,
                    expectedOutputs))
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "break_resource_clump",
                    requested,
                    ResourceClumpObservedEffect(location, anchor),
                    "mining_resource_clump_output_projection_drifted"));
                return;
            }
            outputCountsBefore = expectedOutputs
                .Select(output =>
                    CountResourceClumpOutput(location, output))
                .ToArray();
            if (location.HasUnlockedAreaSecretNotes(Game1.player))
            {
                possibleSecretNoteQualifiedItemId =
                    location.InIslandContext() ? "(O)842" : "(O)79";
                secretNoteCountBefore = CountBushOutput(
                    location,
                    possibleSecretNoteQualifiedItemId,
                    0);
            }
        }

        var maxMovementTiles = Math.Clamp(request.MaxMovementTiles ?? 512, 1, 512);
        var path = TryBuildTilePath(
            location,
            Game1.player.TilePoint,
            stand,
            maxMovementTiles,
            out var pathReason,
            avoidSoftObstacles: true,
            allowRemovableObstacles: false);
        if (path is null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "break_resource_clump", requested, ResourceClumpObservedEffect(location, anchor), "resource_clump_path_unavailable:" + pathReason));
            return;
        }

        ResourceClumpToolTracePatch.Begin(clump);
        activeResourceClump = new ActiveResourceClump(
            pending,
            location,
            clump,
            anchor,
            hitTile,
            stand,
            path,
            tool,
            requiredToolKind,
            minimumUpgradeLevel,
            clump.health.Value,
            Math.Clamp(request.MaxCrops, 1, 64),
            maxMovementTiles,
            request.RestoreSlotIndex ?? Game1.player.CurrentToolIndex,
            factPathPrefix,
            farmRequest || currentLocationRequest,
            expectedOutputs,
            outputCountsBefore,
            farmRequest ? 25 : currentLocationRequest ? 15 : null,
            possibleSecretNoteQualifiedItemId,
            secretNoteCountBefore,
            requested);
    }

    private void TickResourceClump()
    {
        if (activeResourceClump is null)
        {
            return;
        }

        var active = activeResourceClump;
        try
        {
            TickResourceClumpCore(active);
        }
        catch (Exception ex)
        {
            CompleteResourceClumpBlocked(active, "resource_clump_execution_exception:" + ex.GetType().Name);
        }
    }

    private void TickResourceClumpCore(ActiveResourceClump active)
    {
        active.ElapsedTicks++;
        if (!Context.IsWorldReady || !ReferenceEquals(Game1.currentLocation, active.Location))
        {
            CompleteResourceClumpBlocked(active, "resource_clump_location_changed_or_world_unavailable");
            return;
        }
        if (NativeCombatBudget.ParentTimedOut(active.ElapsedTicks, active.CombatInterruptedTicks, active.MaxTicks))
        {
            CompleteResourceClumpBlocked(active, "resource_clump_timeout");
            return;
        }

        var currentPlayerTile = Game1.player.TilePoint;
        active.LastObservedTile = currentPlayerTile;

        var targetPresent = active.Location.resourceClumps.Any(clump => ReferenceEquals(clump, active.Clump));
        if (!targetPresent)
        {
            if (active.BeginIssued &&
                !active.ReleaseIssued &&
                Game1.player.UsingTool)
            {
                if (Game1.player.canReleaseTool)
                {
                    Game1.player.EndUsingTool();
                    active.ReleaseIssued = true;
                }
                active.PostRemovalSettleTicks++;
                if (active.PostRemovalSettleTicks > 180)
                {
                    CompleteResourceClumpBlocked(
                        active,
                        "resource_clump_post_removal_tool_release_timeout");
                }
                return;
            }
            if (Game1.player.UsingTool ||
                !Game1.player.CanMove ||
                Game1.player.FarmerSprite.PauseForSingleAnimation)
            {
                active.PostRemovalSettleTicks++;
                if (active.PostRemovalSettleTicks > 180)
                {
                    CompleteResourceClumpBlocked(
                        active,
                        "resource_clump_post_removal_animation_timeout");
                }
                return;
            }
            if (active.BeginIssued)
            {
                RecordResourceClumpSwing(active, 0f);
            }
            CompleteResourceClump(active);
            return;
        }
        if ((int)active.Clump.Tile.X != active.Anchor.X ||
            (int)active.Clump.Tile.Y != active.Anchor.Y ||
            active.Clump.parentSheetIndex.Value != active.ParentSheetIndex ||
            active.Clump.width.Value != active.Width ||
            active.Clump.height.Value != active.Height)
        {
            CompleteResourceClumpBlocked(active, "resource_clump_runtime_target_drift");
            return;
        }

        if (!active.BeginIssued && active.Location is MineShaft mine && ImmediateMiningThreat(mine))
        {
            StopAllMovement();
            active.CombatInterrupted = true;
            active.CombatInterruptedTicks++;
            return;
        }
        active.CombatInterrupted = false;

        if (!active.BeginIssued &&
            (Game1.player.UsingTool ||
             !Game1.player.CanMove ||
             Game1.player.FarmerSprite.PauseForSingleAnimation))
        {
            StopAllMovement();
            active.TransientBusyTicks++;
            if (active.TransientBusyTicks > 180)
            {
                CompleteResourceClumpBlocked(
                    active,
                    "resource_clump_pre_move_animation_timeout");
            }
            return;
        }
        active.TransientBusyTicks = 0;

        if (!active.BeginIssued && Game1.player.TilePoint != active.Stand)
        {
            if (active.PathIndex >= active.Path.Count ||
                active.Path[active.PathIndex] != Game1.player.TilePoint &&
                !AreAdjacent(
                    Game1.player.TilePoint,
                    active.Path[active.PathIndex]))
            {
                if (!TryReplanResourceClump(
                        active,
                        out var exhaustedReason))
                {
                    DelayOrBlockResourceClumpReplan(
                        active,
                        "resource_clump_dynamic_path_unavailable:" +
                            exhaustedReason);
                }
                return;
            }

            var next = active.Path[active.PathIndex];
            if (Game1.player.TilePoint == next)
            {
                if (!AdvanceResourceClumpPath(active))
                {
                    return;
                }
                active.StuckTicks = 0;
                return;
            }
            if (!IsTileWalkable(active.Location, next) || IsTileOccupiedByCharacter(active.Location, next))
            {
                StopAllMovement();
                if (!TryReplanResourceClump(
                        active,
                        out var changedReason))
                {
                    DelayOrBlockResourceClumpReplan(
                        active,
                        "resource_clump_dynamic_path_unavailable:" +
                            changedReason);
                }
                return;
            }

            active.PathFailureTicks = 0;
            var movedSinceLastTick = Vector2.DistanceSquared(active.LastPosition, Game1.player.Position) >= 0.01f;
            active.LastPosition = Game1.player.Position;
            StartMoving(DirectionTo(Game1.player.TilePoint, next));
            MovePlayerForTick();
            if (Game1.player.TilePoint == next)
            {
                if (!AdvanceResourceClumpPath(active))
                {
                    return;
                }
            }
            if (!movedSinceLastTick)
            {
                active.StuckTicks++;
                if (active.StuckTicks > 45)
                {
                    StopAllMovement();
                    if (!TryReplanResourceClump(
                            active,
                            out var stuckReason))
                    {
                        DelayOrBlockResourceClumpReplan(
                            active,
                            "resource_clump_movement_stuck:" +
                                stuckReason);
                    }
                }
            }
            else
            {
                active.StuckTicks = 0;
            }
            return;
        }

        StopAllMovement();
        if (active.SwingCount >= active.MaxSwings)
        {
            CompleteResourceClumpBlocked(active, "resource_clump_swing_budget_exceeded");
            return;
        }
        if (Game1.player.Stamina <= 0f)
        {
            CompleteResourceClumpBlocked(active, "resource_clump_energy_exhausted");
            return;
        }
        if (!active.BeginIssued)
        {
            SelectTool(active.Tool);
            Game1.player.faceDirection(DirectionTo(Game1.player.TilePoint, active.HitTile));
            Game1.player.lastClick = new Vector2(active.HitTile.X * Game1.tileSize, active.HitTile.Y * Game1.tileSize);
            Game1.player.BeginUsingTool();
            active.BeginIssued = true;
            return;
        }
        if (!active.ReleaseIssued && Game1.player.UsingTool && Game1.player.canReleaseTool)
        {
            Game1.player.EndUsingTool();
            active.ReleaseIssued = true;
            return;
        }
        if (Game1.player.UsingTool || !Game1.player.CanMove || Game1.player.FarmerSprite.PauseForSingleAnimation)
        {
            return;
        }

        RecordResourceClumpSwing(active, active.Clump.health.Value);
    }

    private bool AdvanceResourceClumpPath(ActiveResourceClump active)
    {
        active.PathIndex++;
        active.MovementTiles++;
        if (active.MovementTiles <= active.MaxMovementTiles ||
            Game1.player.TilePoint == active.Stand)
        {
            return true;
        }

        CompleteResourceClumpBlocked(
            active,
            "resource_clump_movement_budget_exceeded");
        return false;
    }

    private static bool TryReplanResourceClump(
        ActiveResourceClump active,
        out string blockReason)
    {
        var remainingMovementTiles =
            active.MaxMovementTiles - active.MovementTiles;
        if (remainingMovementTiles <= 0)
        {
            blockReason = "movement_budget_exhausted";
            return false;
        }

        var path = TryBuildTilePath(
            active.Location,
            Game1.player.TilePoint,
            active.Stand,
            remainingMovementTiles,
            out blockReason,
            avoidSoftObstacles: true,
            allowRemovableObstacles: false);
        if (path is null)
        {
            return false;
        }

        active.Path = path;
        active.PathIndex = 0;
        active.StuckTicks = 0;
        active.PathFailureTicks = 0;
        active.LastPosition = Game1.player.Position;
        return true;
    }

    private void DelayOrBlockResourceClumpReplan(
        ActiveResourceClump active,
        string reason)
    {
        active.PathFailureTicks++;
        if (active.PathFailureTicks > 180)
        {
            CompleteResourceClumpBlocked(active, reason);
        }
    }

    private static void RecordResourceClumpSwing(ActiveResourceClump active, float health)
    {
        active.SwingCount++;
        active.ObservedHealth.Add(health);
        active.BeginIssued = false;
        active.ReleaseIssued = false;
    }

    private void CompleteResourceClump(ActiveResourceClump active)
    {
        var nativeToolTrace =
            ResourceClumpToolTracePatch.Complete(active.Clump);
        if (active.IsGiantCrop)
        {
            CompleteGiantCrop(active, nativeToolTrace);
            return;
        }
        if (!ResourceClumpProjectedOutputsMatch(active))
        {
            CompleteResourceClumpBlocked(
                active,
                "resource_clump_output_or_experience_mismatch");
            return;
        }
        StopAllMovement();
        RestoreSlot(active.RestoreSlotIndex);
        activeResourceClump = null;
        var request = active.Pending.Request;
        var changedFacts = new List<SimulatedFactChange>
        {
            new SimulatedFactChange
            {
                Path = active.FactPathPrefix + "[" + active.Anchor.X + "," + active.Anchor.Y + "]",
                Before = "parent_sheet_index=" + active.ParentSheetIndex + ":health=" + active.HealthBefore.ToString("0.###", CultureInfo.InvariantCulture),
                After = "removed"
            },
            new SimulatedFactChange
            {
                Path = "player.energy",
                Before = active.StaminaBefore.ToString("0.###", CultureInfo.InvariantCulture),
                After = Game1.player.Stamina.ToString("0.###", CultureInfo.InvariantCulture)
            }
        };
        if (active.TrackForagingExperience)
        {
            changedFacts.Add(new SimulatedFactChange
            {
                Path = "player.skills.foraging.experience",
                Before = active.ForagingExperienceBefore.ToString(CultureInfo.InvariantCulture),
                After = Game1.player.experiencePoints[Farmer.foragingSkill].ToString(CultureInfo.InvariantCulture)
            });
        }
        for (var index = 0; index < active.ExpectedOutputs.Length; index++)
        {
            var output = active.ExpectedOutputs[index];
            changedFacts.Add(new SimulatedFactChange
            {
                Path = active.FactPathPrefix +
                    ".output.item_multiset[" +
                    output.QualifiedItemId + ",quality=" +
                    output.Quality + "," +
                    output.UnitStateSha256 + "]",
                Before = active.OutputCountsBefore[index].ToString(CultureInfo.InvariantCulture),
                After = CountResourceClumpOutput(active.Location, output).ToString(CultureInfo.InvariantCulture)
            });
        }
        if (!string.IsNullOrWhiteSpace(active.PossibleSecretNoteQualifiedItemId))
        {
            changedFacts.Add(new SimulatedFactChange
            {
                Path = "current_location.output.count[" + active.PossibleSecretNoteQualifiedItemId + ",quality=0]",
                Before = active.SecretNoteCountBefore.ToString(CultureInfo.InvariantCulture),
                After = CountBushOutput(active.Location, active.PossibleSecretNoteQualifiedItemId, 0).ToString(CultureInfo.InvariantCulture)
            });
        }
        var result = new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "applied",
            FeedbackAvailable = true,
            EnergyBefore = active.StaminaBefore,
            EnergyAfter = Game1.player.Stamina,
            TargetLocation = active.Location.NameOrUniqueName,
            TargetTileX = active.Anchor.X,
            TargetTileY = active.Anchor.Y,
            ToolQualifiedItemId = active.Tool.QualifiedItemId,
            ToolUpgradeLevel = active.Tool.UpgradeLevel,
            ToolUseCount = active.SwingCount,
            ActualTicks = active.ElapsedTicks,
            TrainingImpactScope = "executor_calibration",
            StartedAt = active.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = "break_resource_clump",
            PrimitiveVerificationStatus = "verified",
            PrimitiveVerificationReasons = new[]
            {
                "native_" + active.RequiredToolKind + "_lifecycle_removed_resource_clump",
                "multi_tile_clump_identity_verified",
                "natural_resource_clump_drops_left_as_game_debris",
                active.ExpectedForagingExperienceDelta.HasValue
                    ? "projected_foraging_experience_verified"
                    : "generic_resource_clump_contract_verified",
                "native_swing_count=" + active.SwingCount
            },
            RequestedEffect = active.RequestedEffect,
            ObservedEffect = ResourceClumpObservedEffect(active.Location, active.Anchor) +
                ";parent_sheet_index=" + active.ParentSheetIndex +
                ";size=" + active.Width + "x" + active.Height +
                ";health_sequence=" + string.Join(",", active.ObservedHealth.Select(value => value.ToString("0.###", CultureInfo.InvariantCulture))) +
                ";native_swings=" + active.SwingCount +
                ";native_tool_callbacks=" +
                string.Join("|", nativeToolTrace) +
                ResourceClumpOutputObservation(active),
            ChangedFacts = changedFacts.ToArray()
        };
        ApplyQuestResourceSourceFeedback(result, request);
        ApplySpecialOrderCollectSourceFeedback(result, request);
        active.Pending.Completion.SetResult(result);
    }

    private void CompleteGiantCrop(
        ActiveResourceClump active,
        IReadOnlyList<string> nativeToolTrace)
    {
        StopAllMovement();
        RestoreSlot(active.RestoreSlotIndex);
        activeResourceClump = null;

        var request = active.Pending.Request;
        var debrisCountAfter = active.Location.debris.Count;
        var removed = !active.Location.resourceClumps.Any(clump =>
            ReferenceEquals(clump, active.Clump));
        var debrisCreated = debrisCountAfter > active.DebrisCountBefore;
        if (!removed || !debrisCreated)
        {
            var reason = !removed
                ? "harvest_giant_crop_still_present"
                : "harvest_giant_crop_debris_not_created";
            var blocked = BlockedWithPrimitive(
                request,
                "harvest_giant_crop",
                active.RequestedEffect,
                GiantCropObservedEffect(active.Location, active.Anchor) +
                    ";native_swings=" + active.SwingCount +
                    ";native_tool_callbacks=" + string.Join("|", nativeToolTrace),
                reason);
            blocked.ToolQualifiedItemId = active.Tool.QualifiedItemId;
            blocked.ToolUpgradeLevel = active.Tool.UpgradeLevel;
            blocked.ToolUseCount = active.SwingCount;
            blocked.ActualTicks = active.ElapsedTicks;
            blocked.EnergyBefore = active.StaminaBefore;
            blocked.EnergyAfter = Game1.player.Stamina;
            active.Pending.Completion.SetResult(blocked);
            return;
        }

        var result = new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "applied",
            FeedbackAvailable = true,
            EnergyBefore = active.StaminaBefore,
            EnergyAfter = Game1.player.Stamina,
            TargetLocation = active.Location.NameOrUniqueName,
            TargetTileX = active.Anchor.X,
            TargetTileY = active.Anchor.Y,
            ToolQualifiedItemId = active.Tool.QualifiedItemId,
            ToolUpgradeLevel = active.Tool.UpgradeLevel,
            ToolUseCount = active.SwingCount,
            ActualTicks = active.ElapsedTicks,
            TrainingImpactScope = "executor_calibration",
            StartedAt = active.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = "harvest_giant_crop",
            PrimitiveVerificationStatus = "verified",
            PrimitiveVerificationReasons = new[]
            {
                "native_axe_lifecycle_removed_giant_crop",
                "target_giant_crop_debris_created",
                "multi_tile_clump_identity_verified",
                "native_swing_count=" + active.SwingCount
            },
            RequestedEffect = active.RequestedEffect,
            ObservedEffect = GiantCropObservedEffect(active.Location, active.Anchor) +
                ";debris_delta=" + (debrisCountAfter - active.DebrisCountBefore) +
                ";luck_xp_delta=" +
                (Game1.player.experiencePoints[Farmer.luckSkill] - active.LuckExperienceBefore) +
                ";native_swings=" + active.SwingCount +
                ";native_tool_callbacks=" + string.Join("|", nativeToolTrace),
            ChangedFacts = new[]
            {
                new SimulatedFactChange
                {
                    Path = active.FactPathPrefix + "[" + active.Anchor.X + "," + active.Anchor.Y + "]",
                    Before = "is_giant_crop=true;health=" + active.HealthBefore.ToString("0.###", CultureInfo.InvariantCulture),
                    After = "removed"
                },
                new SimulatedFactChange
                {
                    Path = "current_location.debris.count",
                    Before = active.DebrisCountBefore.ToString(CultureInfo.InvariantCulture),
                    After = debrisCountAfter.ToString(CultureInfo.InvariantCulture)
                },
                new SimulatedFactChange
                {
                    Path = "player.skills.luck.experience",
                    Before = active.LuckExperienceBefore.ToString(CultureInfo.InvariantCulture),
                    After = Game1.player.experiencePoints[Farmer.luckSkill].ToString(CultureInfo.InvariantCulture)
                }
            }
        };
        ApplyQuestResourceSourceFeedback(result, request);
        ApplySpecialOrderCollectSourceFeedback(result, request);
        active.Pending.Completion.SetResult(result);
    }

    private void CompleteResourceClumpBlocked(ActiveResourceClump active, string reason)
    {
        var nativeToolTrace =
            ResourceClumpToolTracePatch.Complete(active.Clump);
        StopAllMovement();
        if (active.BeginIssued && ReferenceEquals(Game1.player.CurrentTool, active.Tool))
        {
            Game1.player.completelyStopAnimatingOrDoingAction();
        }
        RestoreSlot(active.RestoreSlotIndex);
        activeResourceClump = null;
        var result = BlockedWithPrimitive(
            active.Pending.Request,
            active.IsGiantCrop ? "harvest_giant_crop" : "break_resource_clump",
            active.RequestedEffect,
            ResourceClumpObservedEffect(active.Location, active.Anchor) +
                ";native_swings=" + active.SwingCount +
                ";native_tool_callbacks=" +
                string.Join("|", nativeToolTrace),
            reason);
        result.ToolQualifiedItemId = active.Tool.QualifiedItemId;
        result.ToolUpgradeLevel = active.Tool.UpgradeLevel;
        result.ToolUseCount = active.SwingCount;
        result.ActualTicks = active.ElapsedTicks;
        result.EnergyBefore = active.StaminaBefore;
        result.EnergyAfter = Game1.player.Stamina;
        active.Pending.Completion.SetResult(result);
    }

    private static bool ResourceClumpContainsTile(ResourceClump clump, Point tile)
    {
        var x = (int)clump.Tile.X;
        var y = (int)clump.Tile.Y;
        return tile.X >= x && tile.X < x + clump.width.Value &&
            tile.Y >= y && tile.Y < y + clump.height.Value;
    }

    private static bool TryResourceClumpRequirement(int parentSheetIndex, out string requiredToolKind, out int minimumUpgradeLevel)
    {
        (requiredToolKind, minimumUpgradeLevel) = parentSheetIndex switch
        {
            ResourceClump.stumpIndex => ("axe", 1),
            ResourceClump.hollowLogIndex => ("axe", 2),
            ResourceClump.quarryBoulderIndex or ResourceClump.meteoriteIndex => ("pickaxe", 3),
            ResourceClump.boulderIndex => ("pickaxe", 2),
            ResourceClump.mineRock1Index or ResourceClump.mineRock2Index or ResourceClump.mineRock3Index or ResourceClump.mineRock4Index => ("pickaxe", 0),
            ResourceClump.greenRainBush1Index or ResourceClump.greenRainBush2Index => ("axe", 0),
            _ => (string.Empty, 0)
        };
        return !string.IsNullOrWhiteSpace(requiredToolKind);
    }

    private static bool IsSupportedMiningResourceClumpIndex(int index)
    {
        return index is
            ResourceClump.quarryBoulderIndex or
            ResourceClump.meteoriteIndex or
            ResourceClump.boulderIndex or
            ResourceClump.mineRock1Index or
            ResourceClump.mineRock2Index or
            ResourceClump.mineRock3Index or
            ResourceClump.mineRock4Index;
    }

    private static bool ResourceClumpToolMatches(Tool tool, string requiredToolKind)
    {
        return requiredToolKind == "axe" && tool is Axe ||
            requiredToolKind == "pickaxe" && tool is Pickaxe;
    }

    private static int ResourceClumpEffectiveUpgradeLevel(Tool tool)
    {
        var additionalPower = tool switch
        {
            Axe axe => axe.additionalPower.Value,
            Pickaxe pickaxe => pickaxe.additionalPower.Value,
            _ => 0
        };
        return tool.UpgradeLevel + additionalPower;
    }

    private static bool GreenRainCoreProjectionMatches(ResourceClump clump, IReadOnlyList<ClearanceOutputItemExpectation> expected)
    {
        var random = Utility.CreateRandom(
            Game1.uniqueIDForThisGame,
            Game1.stats.DaysPlayed,
            clump.Tile.X * 7.0,
            clump.Tile.Y * 11.0);
        var projected = new Dictionary<ClearanceOutputItemKey, int>
        {
            [ResourceClumpOutputKey(ItemRegistry.Create("(O)Moss"))] = random.Next(2, 4),
            [ResourceClumpOutputKey(ItemRegistry.Create("(O)771"))] = random.Next(2, 4)
        };
        if (random.NextDouble() < 0.05)
        {
            projected[ResourceClumpOutputKey(ItemRegistry.Create("(O)MossySeed"))] = 1;
        }
        if (expected.Any(output => output.Quality != 0) || expected.Count != projected.Count)
        {
            return false;
        }
        foreach (var output in expected)
        {
            if (!projected.TryGetValue(output.Key, out var quantity) || quantity != output.Quantity)
            {
                return false;
            }
        }
        return true;
    }

    private static bool FarmResourceClumpMinimumProjectionMatches(
        ResourceClump clump,
        IReadOnlyList<ClearanceOutputItemExpectation> expected)
    {
        var minimum = clump.parentSheetIndex.Value switch
        {
            ResourceClump.stumpIndex => 2,
            ResourceClump.hollowLogIndex => 8,
            _ => 0
        };
        if (minimum == 0 || expected.Count != 1)
        {
            return false;
        }

        var hardwood = expected[0];
        var hardwoodKey = ResourceClumpOutputKey(
            ItemRegistry.Create("(O)709"));
        return hardwood.Key == hardwoodKey &&
            hardwood.Quality == 0 &&
            hardwood.Quantity == minimum;
    }

    private static bool MiningResourceClumpCoreProjectionMatches(
        ResourceClump clump,
        IReadOnlyList<ClearanceOutputItemExpectation> expected)
    {
        var projected =
            new Dictionary<ClearanceOutputItemKey, int>();
        void Add(string qualifiedItemId, int quantity)
        {
            projected[ResourceClumpOutputKey(
                ItemRegistry.Create(qualifiedItemId))] = quantity;
        }

        switch (clump.parentSheetIndex.Value)
        {
            case ResourceClump.boulderIndex:
                Add("(O)390", 15);
                break;
            case ResourceClump.quarryBoulderIndex:
            case ResourceClump.mineRock1Index:
            case ResourceClump.mineRock2Index:
            case ResourceClump.mineRock3Index:
            case ResourceClump.mineRock4Index:
                Add("(O)390", 10);
                break;
            case ResourceClump.meteoriteIndex:
                Add("(O)386", 10);
                Add("(O)390", 8);
                Add("(O)749", 2);
                var random = Utility.CreateRandom(
                    Game1.uniqueIDForThisGame,
                    clump.Tile.X,
                    clump.Tile.Y * 983728f);
                if (random.NextDouble() < 0.25)
                {
                    Add("(O)74", 1);
                }
                break;
            default:
                return false;
        }

        return expected.Count == projected.Count &&
            expected.All(output =>
                output.Quality == 0 &&
                projected.TryGetValue(
                    output.Key,
                    out var quantity) &&
                quantity == output.Quantity);
    }

    private static bool ResourceClumpProjectedOutputsMatch(ActiveResourceClump active)
    {
        if (active.ExpectedForagingExperienceDelta.HasValue &&
            Game1.player.experiencePoints[Farmer.foragingSkill] - active.ForagingExperienceBefore != active.ExpectedForagingExperienceDelta.Value)
        {
            return false;
        }
        if (active.ExpectedOutputs.Length == 0)
        {
            return true;
        }
        for (var index = 0; index < active.ExpectedOutputs.Length; index++)
        {
            var output = active.ExpectedOutputs[index];
            if (CountResourceClumpOutput(active.Location, output) -
                active.OutputCountsBefore[index] <
                output.Quantity)
            {
                return false;
            }
        }
        return true;
    }

    private static string ResourceClumpOutputObservation(ActiveResourceClump active)
    {
        if (active.ExpectedOutputs.Length == 0)
        {
            return string.Empty;
        }
        var core = string.Join(",", active.ExpectedOutputs.Select((output, index) =>
            output.QualifiedItemId + "@" + output.UnitStateSha256[..8] + ":" +
            (CountResourceClumpOutput(active.Location, output) - active.OutputCountsBefore[index])));
        var secretNoteDelta = string.IsNullOrWhiteSpace(active.PossibleSecretNoteQualifiedItemId)
            ? 0
            : CountBushOutput(active.Location, active.PossibleSecretNoteQualifiedItemId, 0) - active.SecretNoteCountBefore;
        return ";core_output_delta=" + core +
            ";possible_secret_note_id=" + active.PossibleSecretNoteQualifiedItemId +
            ";possible_secret_note_delta=" + secretNoteDelta +
            ";foraging_xp_delta=" + (Game1.player.experiencePoints[Farmer.foragingSkill] - active.ForagingExperienceBefore);
    }

    private static int CountResourceClumpOutput(GameLocation location, ClearanceOutputItemExpectation expected)
    {
        var debris = location.debris
            .Where(row =>
                ResourceClumpDebrisOutputKey(row) == expected.Key)
            .Sum(row => row.item?.Stack ??
                Math.Max(1, row.Chunks.Count));
        var inventory = Game1.player.Items
            .Where(item => item is not null && ResourceClumpOutputKey(item) == expected.Key)
            .Sum(item => item!.Stack);
        return debris + inventory;
    }

    private static ClearanceOutputItemKey?
        ResourceClumpDebrisOutputKey(Debris debris)
    {
        if (debris.item is Item item)
        {
            return ResourceClumpOutputKey(item);
        }
        var qualifiedItemId =
            ItemRegistry.QualifyItemId(debris.itemId.Value) ??
            debris.itemId.Value;
        if (string.IsNullOrWhiteSpace(qualifiedItemId))
        {
            return null;
        }
        try
        {
            return ResourceClumpOutputKey(
                ItemRegistry.Create(
                    qualifiedItemId,
                    1,
                    debris.itemQuality));
        }
        catch
        {
            return null;
        }
    }

    private static ClearanceOutputItemKey ResourceClumpOutputKey(Item item)
    {
        var unit = item.getOne();
        unit.Stack = 1;
        unit.HasBeenInInventory = false;
        return ClearanceOutputItemKey.From(unit);
    }

    private static string ResourceClumpObservedEffect(GameLocation location, Point anchor)
    {
        var clump = location.resourceClumps.FirstOrDefault(candidate =>
            (int)candidate.Tile.X == anchor.X && (int)candidate.Tile.Y == anchor.Y);
        return clump is null
            ? "location=" + location.NameOrUniqueName + ";anchor=" + anchor.X + "," + anchor.Y + ";resource_clump=removed_or_missing"
            : "location=" + location.NameOrUniqueName +
                ";anchor=" + anchor.X + "," + anchor.Y +
                ";resource_clump=present" +
                ";parent_sheet_index=" + clump.parentSheetIndex.Value +
                ";size=" + clump.width.Value + "x" + clump.height.Value +
                ";health=" + clump.health.Value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
