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
    private void StartWaterCrop(PendingExecution pending, Point target)
    {
        var request = pending.Request;
        var started = DateTimeOffset.UtcNow.ToString("O");
        var location = Game1.currentLocation;
        var staminaBefore = Game1.player.Stamina;
        var can = FindTool<WateringCan>();
        var waterBefore = can?.WaterLeft;
        var estimatedTicks = EstimateRuntimeToolTicks(target);
        var requested = WaterCropRequestedEffect(target);

        if (!string.IsNullOrWhiteSpace(request.LocationId) &&
            !string.Equals(request.LocationId, location.NameOrUniqueName, StringComparison.OrdinalIgnoreCase))
        {
            pending.Completion.SetResult(NativeToolBlocked(request, "water_crop", target, can, waterBefore, staminaBefore, started, estimatedTicks, "wrong_location", requested, WaterCropObservedEffect(location, target)));
            return;
        }

        var precheck = ValidateWaterCropTarget(location, target, can);
        var nonWaterPrecheck = precheck
            .Where(reason => !string.Equals(reason, "no_water", StringComparison.Ordinal))
            .ToArray();
        if (nonWaterPrecheck.Length > 0)
        {
            pending.Completion.SetResult(NativeToolBlocked(request, "water_crop", target, can, waterBefore, staminaBefore, started, estimatedTicks, nonWaterPrecheck[0], requested, WaterCropObservedEffect(location, target), nonWaterPrecheck));
            return;
        }

        if (precheck.Contains("no_water", StringComparer.Ordinal))
        {
            if (!TryBuildWateringCanRefillPath(
                    location,
                    request.MaxMovementTiles ?? 512,
                    out var refillTarget,
                    out var refillPath,
                    out var refillReason))
            {
                pending.Completion.SetResult(NativeToolBlocked(request, "water_crop", target, can, waterBefore, staminaBefore, started, estimatedTicks, refillReason, requested, WaterCropObservedEffect(location, target), new[] { refillReason }));
                return;
            }

            activeNativeTool = ActiveNativeTool.WaterAfterRefill(
                pending,
                location.NameOrUniqueName,
                target,
                refillTarget,
                refillPath,
                can!,
                staminaBefore,
                waterBefore,
                started,
                EstimateWateringLegTicks(refillPath, refillTarget),
                requested,
                IsCropWatered(location, target));
            return;
        }

        var path = BuildAdjacentToolPath(
            location,
            target,
            request.MaxMovementTiles ?? 512,
            out var moveReason,
            avoidSoftObstacles: true,
            allowRemovableObstacles: false);
        if (path is null)
        {
            pending.Completion.SetResult(NativeToolBlocked(request, "water_crop", target, can, waterBefore, staminaBefore, started, estimatedTicks, moveReason, requested, WaterCropObservedEffect(location, target)));
            return;
        }

        activeNativeTool = ActiveNativeTool.Water(pending, location.NameOrUniqueName, target, path, can!, staminaBefore, waterBefore, started, EstimateWateringLegTicks(path, target), requested, IsCropWatered(location, target));
    }

    private static bool TryBuildWateringCanRefillPath(
        GameLocation location,
        int maxTiles,
        out Point refillTarget,
        out List<Point> refillPath,
        out string blockReason)
    {
        refillTarget = default;
        refillPath = new List<Point>();
        blockReason = "no_reachable_water_source";
        var layer = location.Map?.Layers.FirstOrDefault();
        if (layer is null)
        {
            return false;
        }

        var start = Game1.player.TilePoint;
        var candidates = new List<Point>();
        for (var y = 0; y < layer.LayerHeight; y++)
        {
            for (var x = 0; x < layer.LayerWidth; x++)
            {
                if (location.CanRefillWateringCanOnTile(x, y))
                {
                    candidates.Add(new Point(x, y));
                }
            }
        }

        foreach (var candidate in candidates.OrderBy(tile => ManhattanDistance(start, tile)))
        {
            var path = BuildAdjacentToolPath(
                location,
                candidate,
                maxTiles,
                out _,
                allowRemovableObstacles: false);
            if (path is null)
            {
                continue;
            }

            refillTarget = candidate;
            refillPath = path;
            blockReason = string.Empty;
            return true;
        }

        return false;
    }

    private void StartTillSoil(PendingExecution pending)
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
            pending.Completion.SetResult(BlockedWithPrimitive(request, "till_soil", "current_location.terrain_features[target].type=HoeDirt", TillSoilObservedEffect(Game1.currentLocation, null), "target_tile_required"));
            return;
        }

        var started = DateTimeOffset.UtcNow.ToString("O");
        var location = Game1.currentLocation;
        var target = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var staminaBefore = Game1.player.Stamina;
        var hoe = FindTool<Hoe>();
        var estimatedTicks = EstimateRuntimeToolTicks(target);
        var requested = TillSoilRequestedEffect(location, target);

        if (location is not Farm && location is not MineShaft && location is not IslandLocation)
        {
            pending.Completion.SetResult(NativeToolBlocked(request, "till_soil", target, hoe, null, staminaBefore, started, estimatedTicks, "unsupported_location", requested, TillSoilObservedEffect(location, target)));
            return;
        }

        var precheck = ValidateTillSoilTarget(location, target, hoe);
        if (precheck.Length > 0)
        {
            pending.Completion.SetResult(NativeToolBlocked(request, "till_soil", target, hoe, null, staminaBefore, started, estimatedTicks, precheck[0], requested, TillSoilObservedEffect(location, target), precheck));
            return;
        }

        var path = BuildAdjacentToolPath(
            location,
            target,
            request.MaxMovementTiles ?? 512,
            out var moveReason,
            avoidSoftObstacles: true,
            allowRemovableObstacles: false);
        if (path is null)
        {
            pending.Completion.SetResult(NativeToolBlocked(request, "till_soil", target, hoe, null, staminaBefore, started, estimatedTicks, moveReason, requested, TillSoilObservedEffect(location, target)));
            return;
        }

        var tile = new Vector2(target.X, target.Y);
        var hadHoeDirt = location.terrainFeatures.TryGetValue(tile, out var beforeFeature) && beforeFeature is HoeDirt;
        activeNativeTool = ActiveNativeTool.Till(pending, location.NameOrUniqueName, target, path, hoe!, staminaBefore, started, estimatedTicks, requested, hadHoeDirt);
    }

    private static string[] ValidateWaterCropTarget(GameLocation location, Point target, WateringCan? can)
    {
        var reasons = new List<string>();
        var tile = new Vector2(target.X, target.Y);
        if (!IsTileOnMap(location, target))
        {
            reasons.Add("invalid_tile");
        }
        if (can is null)
        {
            reasons.Add("missing_tool");
        }
        else if (can.WaterLeft <= 0 && !Game1.player.hasWateringCanEnchantment)
        {
            reasons.Add("no_water");
        }
        if (Game1.player.Stamina <= 0f)
        {
            reasons.Add("insufficient_stamina");
        }
        var dirt = location.GetHoeDirtAtTile(tile);
        if (dirt?.crop is null)
        {
            reasons.Add("invalid_tile");
        }
        else if (!dirt.needsWatering())
        {
            reasons.Add("already_satisfied_runtime_drift");
        }

        return reasons.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string[] ValidateTillSoilTarget(GameLocation location, Point target, Hoe? hoe)
    {
        var reasons = new List<string>();
        var tile = new Vector2(target.X, target.Y);
        if (!IsTileOnMap(location, target) || location.doesTileHaveProperty(target.X, target.Y, "Diggable", "Back") is null)
        {
            reasons.Add("invalid_tile");
        }
        if (hoe is null)
        {
            reasons.Add("missing_tool");
        }
        if (Game1.player.Stamina <= 0f)
        {
            reasons.Add("insufficient_stamina");
        }
        if (location.terrainFeatures.TryGetValue(tile, out var feature) && feature is HoeDirt)
        {
            reasons.Add("already_satisfied_runtime_drift");
        }
        else if (location.terrainFeatures.ContainsKey(tile) ||
                 location.objects.ContainsKey(tile) ||
                 location.IsTileBlockedBy(
                     tile,
                     ~(CollisionMask.Characters | CollisionMask.Farmers)) ||
                 (location is MineShaft
                     ? location.IsTileOccupiedBy(
                         tile,
                         CollisionMask.All,
                         CollisionMask.None,
                         useFarmerTile: true)
                     : !location.isTilePassable(
                         new TileLocation(target.X, target.Y),
                         Game1.viewport)))
        {
            reasons.Add("occupied_tile");
        }

        return reasons.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static List<Point>? BuildAdjacentToolPath(GameLocation location, Point target, int maxTiles, out string blockReason, bool avoidSoftObstacles = false, bool allowRemovableObstacles = false)
    {
        blockReason = string.Empty;
        if (AreAdjacent(Game1.player.TilePoint, target))
        {
            return new List<Point>();
        }

        var start = Game1.player.TilePoint;
        var standTiles = Neighbors(target)
            .Where(tile => IsTileOnMap(location, tile) && IsTileWalkable(location, tile) &&
                (!avoidSoftObstacles || !IsTileOccupiedByCharacter(location, tile)))
            .OrderBy(tile => ManhattanDistance(start, tile))
            .ToArray();
        foreach (var standTile in standTiles)
        {
            var path = TryBuildTilePath(location, start, standTile, Math.Clamp(maxTiles, 1, 512), out blockReason, avoidSoftObstacles, allowRemovableObstacles);
            if (path is null)
            {
                continue;
            }

            return path;
        }

        blockReason = "unreachable_target";
        return null;
    }

    private void TickNativeTool()
    {
        if (activeNativeTool is null)
        {
            return;
        }

        var tool = activeNativeTool;
        try
        {
            TickNativeToolCore(tool);
        }
        catch (Exception ex)
        {
            CleanupBlockedNativeToolLifecycle(tool);
            activeNativeTool = null;
            Monitor.Log($"Native tool execution failed: {ex}", LogLevel.Error);
            tool.Pending.Completion.SetResult(NativeToolBlocked(tool.Pending.Request, tool.PrimitiveKind, tool.Target, tool.Tool, tool.WaterBefore, tool.StaminaBefore, tool.StartedAt, tool.EstimatedTicks, "execution_exception:" + ex.GetType().Name, tool.RequestedEffect, NativeToolObservedEffect(tool), actualTicks: tool.ElapsedTicks));
        }
    }

    private void TickNativeToolCore(ActiveNativeTool tool)
    {
        tool.ElapsedTicks++;
        if (!Context.IsWorldReady || Game1.currentLocation is null)
        {
            CompleteNativeToolBlocked(tool, "world_not_ready_during_tool_use");
            return;
        }

        if (!string.Equals(Game1.currentLocation.NameOrUniqueName, tool.LocationId, StringComparison.Ordinal))
        {
            CompleteNativeToolBlocked(tool, "location_changed_during_tool_use");
            return;
        }

        if (tool.ElapsedTicks > tool.MaxTicks)
        {
            var reason = tool.ToolCycleCompleted &&
                tool.PrimitiveKind == "harvest_ginger"
                    ? "harvest_ginger_output_pickup_timeout"
                : tool.Lifecycle.Phase == NativeToolActionPhase.Ready
                ? "movement_timeout"
                : "tool_timeout";
            WriteExecutorDiagnosticDump(reason);
            CompleteNativeToolBlocked(tool, reason);
            return;
        }

        if (tool.ToolCycleCompleted &&
            tool.PrimitiveKind == "harvest_ginger")
        {
            TickGingerOutputCollection(tool);
            return;
        }

        if (tool.Lifecycle.Phase == NativeToolActionPhase.Ready &&
            !AreAdjacent(Game1.player.TilePoint, tool.Target))
        {
            if (!TryAdvanceExecutorPath(
                    Game1.currentLocation,
                    tool.Path,
                    tool.ActionPathCursor,
                    out var movementReason,
                    waitForSoftObstacle: false))
            {
                CompleteNativeToolBlocked(tool, movementReason);
            }

            return;
        }

        if (tool.Lifecycle.Phase == NativeToolActionPhase.Ready &&
            tool.NeedsActionCentering)
        {
            // Character.GetToolLocation ignores lastClick in background operation.
            // Centering makes the requested adjacent tile deterministic from facing.
            if (!TryCenterExecutorOnCurrentTile(
                    tool.ActionPathCursor,
                    out var centered,
                    out var centeringReason))
            {
                CompleteNativeToolBlocked(tool, centeringReason);
                return;
            }
            if (!centered)
            {
                return;
            }

            tool.NeedsActionCentering = false;
            return;
        }

        StopAllMovement();
        if (tool.Lifecycle.Phase == NativeToolActionPhase.Ready)
        {
            var recheck = tool.RefillingWateringCan
                ? ValidateWateringCanRefillTarget(
                    Game1.currentLocation,
                    tool.Target,
                    tool.Tool as WateringCan)
                : tool.PrimitiveKind switch
            {
                "water_crop" => ValidateWaterCropTarget(Game1.currentLocation, tool.Target, tool.Tool as WateringCan),
                "fill_pet_bowl" => ValidatePetBowlTarget(Game1.currentLocation, tool.Target, tool.Tool as WateringCan),
                "harvest_ginger" => ValidateGingerHarvestTarget(Game1.currentLocation, tool.Target, tool.Tool as Hoe, tool.Pending.Request),
                _ => ValidateTillSoilTarget(Game1.currentLocation, tool.Target, tool.Tool as Hoe)
            };
            if (recheck.Length > 0)
            {
                CompleteNativeToolBlocked(tool, recheck[0], recheck);
                return;
            }

        }

        var decision = tool.Lifecycle.Advance(ObserveNativeToolAction());
        switch (decision.Command)
        {
            case NativeToolActionCommand.Press:
                SelectTool(tool.Tool);
                Game1.player.faceDirection(
                    DirectionTo(Game1.player.TilePoint, tool.Target));
                Game1.player.lastClick = new Vector2(
                    tool.Target.X * Game1.tileSize,
                    tool.Target.Y * Game1.tileSize);
                Game1.player.BeginUsingTool();
                return;

            case NativeToolActionCommand.Release:
                Game1.player.EndUsingTool();
                return;

            case NativeToolActionCommand.CycleCompleted:
                if (tool.RefillingWateringCan)
                {
                    ContinueWaterCropAfterRefill(tool);
                    return;
                }
                if (tool.PrimitiveKind == "harvest_ginger" &&
                    GingerNativePostconditionsMet(tool))
                {
                    tool.ToolCycleCompleted = true;
                    tool.MovementTiles = tool.Path.Count;
                    tool.Path.Clear();
                    tool.PathIndex = 0;
                    tool.LastObservedTile = Game1.player.TilePoint;
                    tool.StuckTicks = 0;
                    TickGingerOutputCollection(tool);
                    return;
                }
                CompleteNativeTool(tool);
                return;

            case NativeToolActionCommand.Block:
                WriteExecutorDiagnosticDump(decision.Reason);
                CompleteNativeToolBlocked(tool, decision.Reason);
                return;
        }
    }

    private static string[] ValidateWateringCanRefillTarget(
        GameLocation location,
        Point target,
        WateringCan? can)
    {
        var reasons = new List<string>();
        if (!IsTileOnMap(location, target) ||
            !location.CanRefillWateringCanOnTile(target.X, target.Y))
        {
            reasons.Add("water_source_runtime_drift");
        }
        if (can is null)
        {
            reasons.Add("missing_tool");
        }
        else if (can.WaterLeft > 0 || Game1.player.hasWateringCanEnchantment)
        {
            reasons.Add("refill_already_satisfied_runtime_drift");
        }

        return reasons.ToArray();
    }

    private void ContinueWaterCropAfterRefill(ActiveNativeTool tool)
    {
        if (tool.Tool is not WateringCan can || can.WaterLeft <= 0)
        {
            CompleteNativeToolBlocked(tool, "refill_unchanged_postcondition");
            return;
        }
        if (!tool.CropTargetAfterRefill.HasValue)
        {
            CompleteNativeToolBlocked(tool, "refill_crop_target_missing");
            return;
        }

        var cropTarget = tool.CropTargetAfterRefill.Value;
        var path = BuildAdjacentToolPath(
            Game1.currentLocation,
            cropTarget,
            tool.MaxMovementTiles,
            out var moveReason,
            allowRemovableObstacles: false);
        if (path is null)
        {
            CompleteNativeToolBlocked(tool, moveReason);
            return;
        }

        tool.ContinueAfterWateringCanRefill(cropTarget, path);
    }

    private void CompleteNativeToolBlocked(ActiveNativeTool tool, string reason, string[]? reasons = null)
    {
        CleanupBlockedNativeToolLifecycle(tool);
        activeNativeTool = null;
        tool.Pending.Completion.SetResult(NativeToolBlocked(tool.Pending.Request, tool.PrimitiveKind, tool.Target, tool.Tool, tool.WaterBefore, tool.StaminaBefore, tool.StartedAt, tool.EstimatedTicks, reason, tool.RequestedEffect, NativeToolObservedEffect(tool), reasons, tool.ElapsedTicks));
    }

    private void CleanupBlockedNativeToolLifecycle(ActiveNativeTool tool)
    {
        StopAllMovement();
        if (tool.Lifecycle.Phase == NativeToolActionPhase.Ready ||
            !ReferenceEquals(Game1.player.CurrentTool, tool.Tool))
        {
            return;
        }

        Game1.player.completelyStopAnimatingOrDoingAction();
    }

    private void CompleteNativeTool(ActiveNativeTool tool)
    {
        StopAllMovement();

        if (tool.PrimitiveKind == "harvest_ginger")
        {
            activeNativeTool = null;
            CompleteHarvestGingerNativeTool(tool);
            return;
        }
        activeNativeTool = null;
        if (tool.PrimitiveKind == "fill_pet_bowl")
        {
            CompleteFillPetBowlNativeTool(tool);
            return;
        }

        var location = Game1.currentLocation;
        var verified = tool.PrimitiveKind == "water_crop"
            ? !tool.BeforeWatered.GetValueOrDefault() && IsCropWatered(location, tool.Target)
            : !tool.BeforeHadHoeDirt.GetValueOrDefault() && location.terrainFeatures.TryGetValue(new Vector2(tool.Target.X, tool.Target.Y), out var feature) && feature is HoeDirt;
        var failureCategory = verified ? string.Empty : "unchanged_postcondition";
        var waterAfter = tool.Tool is WateringCan can ? can.WaterLeft : (int?)null;
        var afterWatered = tool.PrimitiveKind == "water_crop" ? IsCropWatered(location, tool.Target) : (bool?)null;
        var afterHoeDirt = tool.PrimitiveKind == "till_soil" ? location.terrainFeatures.TryGetValue(new Vector2(tool.Target.X, tool.Target.Y), out var afterFeature) && afterFeature is HoeDirt : (bool?)null;

        tool.Pending.Completion.SetResult(new TrainingExecutionResult
        {
            RunId = tool.Pending.Request.RunId,
            QueueId = tool.Pending.Request.QueueId,
            QueueItemId = tool.Pending.Request.QueueItemId,
            BeforeStateHash = tool.Pending.Request.BeforeStateHash,
            OptionId = tool.Pending.Request.OptionId,
            Status = verified ? "applied" : "blocked",
            FeedbackAvailable = true,
            WateredCount = tool.PrimitiveKind == "water_crop" && verified ? 1 : 0,
            EnergyBefore = tool.StaminaBefore,
            EnergyAfter = Game1.player.Stamina,
            TargetLocation = tool.LocationId,
            TargetTileX = tool.Target.X,
            TargetTileY = tool.Target.Y,
            ToolQualifiedItemId = tool.Tool.QualifiedItemId,
            ToolUpgradeLevel = tool.Tool.UpgradeLevel,
            ToolPower = Game1.player.toolPower.Value,
            WaterBefore = tool.WaterBefore,
            WaterAfter = waterAfter,
            EstimatedTicks = tool.EstimatedTicks,
            ActualTicks = tool.ElapsedTicks,
            FailureCategory = failureCategory,
            TrainingImpactScope = "executor_calibration",
            StartedAt = tool.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = tool.PrimitiveKind,
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = verified ? NativeToolVerifiedReasons(tool) : NativeToolMismatchReasons(tool),
            RequestedEffect = tool.RequestedEffect,
            ObservedEffect = NativeToolObservedEffect(tool) + ";move_ticks=" + Math.Min(tool.ElapsedTicks, tool.MaxMovementTicks),
            BlockReasons = verified ? Array.Empty<string>() : new[] { failureCategory },
            ChangedFacts = NativeToolChangedFacts(tool, afterWatered, afterHoeDirt, waterAfter)
        });
    }

    private static TrainingExecutionResult NativeToolBlocked(TrainingExecutionRequest request, string primitiveKind, Point target, Tool? tool, int? waterBefore, double staminaBefore, string started, int estimatedTicks, string failureCategory, string requestedEffect, string observedEffect, string[]? reasons = null, int actualTicks = 0)
    {
        var blockReasons = reasons is { Length: > 0 } ? reasons : new[] { failureCategory };
        return new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "blocked",
            FeedbackAvailable = true,
            EnergyBefore = staminaBefore,
            EnergyAfter = Game1.player.Stamina,
            TargetLocation = Game1.currentLocation?.NameOrUniqueName ?? string.Empty,
            TargetTileX = target.X,
            TargetTileY = target.Y,
            ToolQualifiedItemId = tool?.QualifiedItemId ?? string.Empty,
            ToolUpgradeLevel = tool?.UpgradeLevel,
            ToolPower = Game1.player.toolPower.Value,
            WaterBefore = waterBefore,
            WaterAfter = tool is WateringCan can ? can.WaterLeft : null,
            EstimatedTicks = estimatedTicks,
            ActualTicks = actualTicks,
            FailureCategory = failureCategory,
            TrainingImpactScope = "executor_calibration",
            StartedAt = started,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = primitiveKind,
            PrimitiveVerificationStatus = "blocked",
            PrimitiveVerificationReasons = blockReasons,
            RequestedEffect = requestedEffect,
            ObservedEffect = observedEffect,
            BlockReasons = blockReasons
        };
    }

    private static string NativeToolObservedEffect(ActiveNativeTool tool)
    {
        if (tool.PrimitiveKind == "harvest_ginger")
        {
            return GingerHarvestObservedEffect(Game1.currentLocation, tool.Target);
        }
        if (tool.PrimitiveKind == "fill_pet_bowl")
        {
            return PetBowlObservedEffect(Game1.currentLocation, tool.Target);
        }

        return tool.PrimitiveKind == "water_crop"
            ? WaterCropObservedEffect(Game1.currentLocation, tool.Target)
            : TillSoilObservedEffect(Game1.currentLocation, tool.Target);
    }

    private static string[] NativeToolVerifiedReasons(ActiveNativeTool tool)
    {
        return tool.PrimitiveKind switch
        {
            "water_crop" => new[] { "native_watering_can_lifecycle_watered_target_crop" },
            "fill_pet_bowl" => new[] { "native_watering_can_lifecycle_filled_pet_bowl", "pet_friendship_remains_pending_until_Pet.dayUpdate" },
            "harvest_ginger" => new[] { "native_hoe_lifecycle_removed_ginger_crop", "native_ginger_debris_created", "native_foraging_experience_delta_seven" },
            _ => Game1.currentLocation is MineShaft
                ? new[] { "native_hoe_lifecycle_created_hoe_dirt", "native_mineshaft_buried_item_hook_invoked_without_outcome_prediction" }
                : new[] { "native_hoe_lifecycle_created_hoe_dirt" }
        };
    }

    private static string[] NativeToolMismatchReasons(ActiveNativeTool tool)
    {
        return tool.PrimitiveKind switch
        {
            "water_crop" => new[] { "target_crop_water_state_unchanged_after_native_tool_lifecycle" },
            "fill_pet_bowl" => new[] { "pet_bowl_water_state_unchanged_after_native_tool_lifecycle" },
            "harvest_ginger" => new[] { "ginger_native_postcondition_mismatch" },
            _ => new[] { "target_tile_unchanged_after_native_hoe_lifecycle" }
        };
    }

    private static SimulatedFactChange[] NativeToolChangedFacts(ActiveNativeTool tool, bool? afterWatered, bool? afterHoeDirt, int? waterAfter)
    {
        var changes = new List<SimulatedFactChange>
        {
            new() { Path = "player.energy", Before = tool.StaminaBefore.ToString("0.###"), After = Game1.player.Stamina.ToString("0.###") }
        };

        if (tool.PrimitiveKind == "water_crop")
        {
            changes.Insert(0, new SimulatedFactChange { Path = "current_location.crops[" + tool.Target.X + "," + tool.Target.Y + "].watered", Before = tool.BeforeWatered.GetValueOrDefault().ToString().ToLowerInvariant(), After = afterWatered.GetValueOrDefault().ToString().ToLowerInvariant() });
            changes.Add(new SimulatedFactChange { Path = "player.watering_can.water_left", Before = tool.WaterBefore?.ToString() ?? "missing", After = waterAfter?.ToString() ?? "missing" });
        }
        else
        {
            changes.Insert(0, new SimulatedFactChange { Path = "current_location.terrain_features[" + tool.Target.X + "," + tool.Target.Y + "].type", Before = tool.BeforeHadHoeDirt.GetValueOrDefault() ? "HoeDirt" : "none", After = afterHoeDirt.GetValueOrDefault() ? "HoeDirt" : "none" });
        }

        return changes.ToArray();
    }

    private static void SelectTool(Tool tool)
    {
        for (var index = 0; index < Game1.player.Items.Count; index++)
        {
            if (ReferenceEquals(Game1.player.Items[index], tool))
            {
                Game1.player.CurrentToolIndex = index;
                return;
            }
        }
    }

    private static bool IsCropWatered(GameLocation location, Point target)
    {
        return location.GetHoeDirtAtTile(new Vector2(target.X, target.Y))?.isWatered() == true;
    }

    private static int EstimateRuntimeToolTicks(Point target)
    {
        return EstimateToolLegTicks(Math.Max(0, ManhattanDistance(Game1.player.TilePoint, target) - 1));
    }

    private static int EstimateToolLegTicks(int tiles) => tiles * 30 + 85;

    // TickNativeToolCore stops at first adjacency, even before the end of the path.
    private static int EstimateWateringLegTicks(List<Point> path, Point target)
    {
        var first = path.FindIndex(tile => AreAdjacent(tile, target));
        return EstimateToolLegTicks(first >= 0 ? first + 1 : path.Count);
    }

    private static string WaterCropRequestedEffect(Point target)
    {
        return "current_location.crops[" + target.X + "," + target.Y + "].needs_watering=false;native_tool=WateringCan";
    }

    private static string WaterCropObservedEffect(GameLocation location, Point target)
    {
        var tile = new Vector2(target.X, target.Y);
        var water = FindTool<WateringCan>();
        var dirt = location.GetHoeDirtAtTile(tile);
        var cropState = dirt is not null
            ? "has_hoe_dirt=true;has_crop=" + (dirt.crop is not null).ToString().ToLowerInvariant() +
                ";" + CropWateringEffect.Fields(dirt.needsWatering(), dirt.isWatered())
            : "has_hoe_dirt=false";
        return "location=" + (Game1.currentLocation?.NameOrUniqueName ?? "none") + ";player.tile=" + Game1.player.TilePoint.X + "," + Game1.player.TilePoint.Y + ";target=" + target.X + "," + target.Y + ";" + cropState + ";water_left=" + (water?.WaterLeft.ToString() ?? "missing");
    }

    private static string TillSoilRequestedEffect(GameLocation location, Point target)
    {
        return "location=" + location.NameOrUniqueName + ";current_location.terrain_features[" + target.X + "," + target.Y + "].type=HoeDirt;native_tool=Hoe" +
            (location is MineShaft ? ";MineShaft.checkForBuriedItem_invoked=true;outcome_not_guaranteed=true" : string.Empty);
    }

    private static string TillSoilObservedEffect(GameLocation location, Point? target)
    {
        if (!target.HasValue)
        {
            return "location=" + (Game1.currentLocation?.NameOrUniqueName ?? "none") + ";target=missing";
        }

        var tile = new Vector2(target.Value.X, target.Value.Y);
        var feature = location.terrainFeatures.TryGetValue(tile, out var existing) ? existing.GetType().Name : "none";
        var obj = location.objects.ContainsKey(tile).ToString().ToLowerInvariant();
        return "location=" + (Game1.currentLocation?.NameOrUniqueName ?? "none") + ";player.tile=" + Game1.player.TilePoint.X + "," + Game1.player.TilePoint.Y + ";target=" + target.Value.X + "," + target.Value.Y + ";terrain_feature=" + feature + ";object_present=" + obj;
    }

    private TrainingExecutionResult ExecuteFaceDirection(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            return BlockedWithPrimitive(request, "face_direction", "player.facing_direction=" + (request.Direction?.ToString() ?? "missing"), "player.facing_direction=" + Game1.player.FacingDirection, reasons.ToArray());
        }

        if (!request.Direction.HasValue || request.Direction.Value < 0 || request.Direction.Value > 3)
        {
            return BlockedWithPrimitive(request, "face_direction", "player.facing_direction=" + (request.Direction?.ToString() ?? "missing"), "player.facing_direction=" + Game1.player.FacingDirection, "direction_0_3_required");
        }

        var started = DateTimeOffset.UtcNow.ToString("O");
        var before = Game1.player.FacingDirection;
        Game1.player.faceDirection(request.Direction.Value);
        var observed = Game1.player.FacingDirection;
        var verified = observed == request.Direction.Value;
        return new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = verified ? "applied" : "blocked",
            FeedbackAvailable = true,
            StartedAt = started,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = "face_direction",
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = verified ? new[] { "facing_direction_matches_request" } : new[] { "facing_direction_mismatch" },
            RequestedEffect = "player.facing_direction=" + request.Direction.Value,
            ObservedEffect = "player.facing_direction=" + observed,
            BlockReasons = verified ? Array.Empty<string>() : new[] { "facing_direction_mismatch" },
            ChangedFacts = new[]
            {
                new SimulatedFactChange
                {
                    Path = "player.facing_direction",
                    Before = before.ToString(),
                    After = observed.ToString()
                }
            }
        };
    }

    private TrainingExecutionResult ExecuteSelectSafeItemSlot(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        var requested = request.SafeSlotIndex?.ToString() ?? "missing";
        if (reasons.Count > 0)
        {
            return BlockedWithPrimitive(request, "select_safe_item_slot", "player.current_tool_index=" + requested, SafeSlotObservedEffect(), reasons.ToArray());
        }

        if (!request.SafeSlotIndex.HasValue || request.SafeSlotIndex.Value < 0 || request.SafeSlotIndex.Value > 11)
        {
            return BlockedWithPrimitive(request, "select_safe_item_slot", "player.current_tool_index=" + requested, SafeSlotObservedEffect(), "safe_slot_index_0_11_required");
        }

        var started = DateTimeOffset.UtcNow.ToString("O");
        var beforeIndex = Game1.player.CurrentToolIndex;
        var beforeActiveObject = Game1.player.ActiveObject?.QualifiedItemId ?? string.Empty;
        Game1.player.CurrentToolIndex = request.SafeSlotIndex.Value;
        var observedIndex = Game1.player.CurrentToolIndex;
        var observedActiveObject = Game1.player.ActiveObject?.QualifiedItemId ?? string.Empty;
        var verified = observedIndex == request.SafeSlotIndex.Value && string.IsNullOrEmpty(observedActiveObject);

        return new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = verified ? "applied" : "blocked",
            FeedbackAvailable = true,
            StartedAt = started,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = "select_safe_item_slot",
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = verified ? new[] { "current_tool_index_matches_safe_slot", "active_object_cleared" } : new[] { "safe_slot_selection_mismatch" },
            RequestedEffect = "player.current_tool_index=" + request.SafeSlotIndex.Value + ";player.active_object_qualified_id=null",
            ObservedEffect = SafeSlotObservedEffect(),
            BlockReasons = verified ? Array.Empty<string>() : new[] { "safe_slot_selection_mismatch" },
            ChangedFacts = new[]
            {
                new SimulatedFactChange
                {
                    Path = "player.current_tool_index",
                    Before = beforeIndex.ToString(),
                    After = observedIndex.ToString()
                },
                new SimulatedFactChange
                {
                    Path = "player.active_object_qualified_id",
                    Before = beforeActiveObject,
                    After = observedActiveObject
                }
            }
        };
    }

    private static string SafeSlotObservedEffect()
    {
        return "player.current_tool_index=" + Game1.player.CurrentToolIndex + ";player.active_object_qualified_id=" + (Game1.player.ActiveObject?.QualifiedItemId ?? "null");
    }

    private bool IsSafeNativeMenuClose(IClickableMenu menu) =>
        menu is Billboard board
            ? StardewAI.Contracts.Execution.NativeMenuClosePolicy.IsAcceptedDailyBoard(
                Helper.Reflection.GetField<bool>(board, "dailyQuestBoard", required: false)?.GetValue(),
                Game1.player?.acceptedDailyQuest.Value)
            : StardewAI.Contracts.Execution.NativeMenuClosePolicy.IsSafeCloseMenuType(menu.GetType().Name);

    private TrainingExecutionResult ExecuteCloseMenu(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        var menu = Game1.activeClickableMenu;
        var beforeOpen = menu is not null;
        var beforeType = menu?.GetType().Name ?? "none";
        if (reasons.Count > 0)
        {
            return BlockedWithPrimitive(request, "close_menu", "menus.active_menu.is_open=false", CloseMenuObservedEffect(), reasons.ToArray());
        }

        if (menu is null)
        {
            return CompletedCloseMenu(request, beforeOpen, beforeType, "no_op", "verified_no_active_menu", new[] { "active_menu_already_closed" });
        }

        if (menu is ShippingMenu)
        {
            return BlockedWithPrimitive(
                request,
                "close_menu",
                "menus.active_menu.is_open=false",
                CloseMenuObservedEffect(),
                "shipping_summary_native_async_executor_required");
        }

        if (menu is LevelUpMenu levelUpMenu)
        {
            return ExecuteLevelUpMenu(request, levelUpMenu, beforeOpen, beforeType);
        }

        if (beforeType == "DialogueBox" && menu is DialogueBox unsafeBox &&
            !CanAdvanceOrdinaryDialogue(unsafeBox, request.SocialContinuationDialogueRecovery))
        {
            var unsafeReasons = new List<string>();
            if (unsafeBox.isQuestion) unsafeReasons.Add("dialogue_is_question_true");
            if (unsafeBox.characterDialogue?.isCurrentDialogueAQuestion() == true) unsafeReasons.Add("dialogue_native_character_question_true");
            if (unsafeBox.characterDialogue?.answerQuestionBehavior is not null) unsafeReasons.Add("dialogue_character_answer_callback_present");
            if (unsafeBox.responses is { Length: > 0 }) unsafeReasons.Add("dialogue_responses_present:" + unsafeBox.responses.Length);
            if (Game1.eventUp) unsafeReasons.Add("dialogue_event_up_true");
            if (unsafeBox.characterDialogue is null) unsafeReasons.Add("dialogue_character_missing");
            else if (string.IsNullOrWhiteSpace(unsafeBox.characterDialogue.speaker?.Name)) unsafeReasons.Add("dialogue_speaker_name_missing_or_empty");
            if (!string.IsNullOrWhiteSpace(Game1.currentLocation?.lastQuestionKey)) unsafeReasons.Add("dialogue_last_question_key_present:" + Game1.currentLocation.lastQuestionKey);
            if (unsafeBox.transitioning) unsafeReasons.Add("dialogue_transitioning_true");
            var beforeSpeakerName = unsafeBox.characterDialogue?.speaker?.Name ?? string.Empty;
            return new TrainingExecutionResult
            {
                RunId = request.RunId,
                QueueId = request.QueueId,
                QueueItemId = request.QueueItemId,
                BeforeStateHash = request.BeforeStateHash,
                OptionId = request.OptionId,
                Status = "blocked",
                FeedbackAvailable = true,
                StartedAt = DateTimeOffset.UtcNow.ToString("O"),
                CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
                PrimitiveKind = "close_menu",
                PrimitiveVerificationStatus = "blocked",
                PrimitiveVerificationReasons = unsafeReasons.ToArray(),
                RequestedEffect = "menus.active_menu.is_open=false",
                ObservedEffect = CloseMenuObservedEffect(),
                BlockReasons = unsafeReasons.ToArray(),
                DialogueNativeHandled = false,
                DialoguePressAttempts = 0,
                DialogueAdvanceTicks = 0,
                DialogueMenuTypeBefore = "DialogueBox",
                DialogueMenuTypeAfter = "DialogueBox",
                DialogueIsQuestionBefore = unsafeBox.isQuestion,
                DialogueIsQuestionAfter = unsafeBox.isQuestion,
                DialogueResponseCountBefore = unsafeBox.responses?.Length ?? 0,
                DialogueResponseCountAfter = unsafeBox.responses?.Length ?? 0,
                DialogueSpeakerNameBefore = beforeSpeakerName,
                DialogueSpeakerNameAfter = beforeSpeakerName,
                DialogueEventUpBefore = Game1.eventUp,
                DialogueEventUpAfter = Game1.eventUp,
                ChangedFacts = new[]
                {
                    new SimulatedFactChange { Path = "menus.active_menu.is_open", Before = "true", After = "true" },
                    new SimulatedFactChange { Path = "menus.active_menu.type", Before = "DialogueBox", After = "DialogueBox" }
                }
            };
        }

        if (!IsSafeNativeMenuClose(menu))
        {
            return BlockedWithPrimitive(request, "close_menu", "menus.active_menu.is_open=false", CloseMenuObservedEffect(), "close_menu_type_not_whitelisted");
        }

        if (!menu.readyToClose())
        {
            return BlockedWithPrimitive(request, "close_menu", "menus.active_menu.is_open=false", CloseMenuObservedEffect(), "menu_not_ready_to_close");
        }

        menu.exitThisMenu();
        var controlReady = RestorePlayerControlAfterSafeMenuClose();
        var verified = Game1.activeClickableMenu is null && controlReady;
        return CompletedCloseMenu(
            request,
            beforeOpen,
            beforeType,
            verified ? "applied" : "blocked",
            verified ? "verified" : "observed_mismatch",
            verified
                ? new[] { "active_menu_closed", "player_control_ready" }
                : Game1.activeClickableMenu is not null
                    ? new[] { "active_menu_still_open" }
                    : new[] { "player_control_not_restored_after_menu_close" });
    }

    private static bool RestorePlayerControlAfterSafeMenuClose()
    {
        if (Game1.activeClickableMenu is not null ||
            Game1.dialogueUp ||
            Game1.eventUp ||
            Game1.freezeControls ||
            Game1.isWarping ||
            Game1.currentMinigame is not null ||
            Game1.player.UsingTool)
        {
            return false;
        }

        // DialogueBox.closeDialogue restores this same terminal invariant.
        Game1.player.forceCanMove();
        return Game1.player.CanMove;
    }

    private TrainingExecutionResult ExecuteLevelUpMenu(
        TrainingExecutionRequest request,
        LevelUpMenu menu,
        bool beforeOpen,
        string beforeType)
    {
        if (!menu.isActive)
        {
            return BlockedWithPrimitive(request, "complete_level_up_menu", "menus.active_menu.is_open=false",
                CloseMenuObservedEffect(), "level_up_menu_not_active");
        }
        if (!menu.CanReceiveInput())
        {
            return BlockedWithPrimitive(request, "complete_level_up_menu", "menus.active_menu.is_open=false",
                CloseMenuObservedEffect(), "level_up_menu_input_not_ready");
        }

        var professionsBefore = Game1.player.professions.ToHashSet();
        var newLevelsBefore = Game1.player.newLevels.ToArray();
        var maxHealthBefore = Game1.player.maxHealth;
        var healthBefore = Game1.player.health;
        var staminaBefore = Game1.player.stamina;
        if (menu.isProfessionChooser)
        {
            var choices = ReadLevelUpProfessionChoices(menu);
            if (!request.ProfessionChoiceId.HasValue)
            {
                return BlockedWithPrimitive(request, "complete_level_up_menu", "menus.active_menu.is_open=false",
                    CloseMenuObservedEffect(), "profession_choice_id_required");
            }
            if (!choices.Contains(request.ProfessionChoiceId.Value))
            {
                return BlockedWithPrimitive(request, "complete_level_up_menu", "menus.active_menu.is_open=false",
                    CloseMenuObservedEffect(), "profession_choice_id_not_offered");
            }

            Game1.player.professions.Add(request.ProfessionChoiceId.Value);
            menu.getImmediateProfessionPerk(request.ProfessionChoiceId.Value);
            menu.isActive = false;
            menu.informationUp = false;
            menu.isProfessionChooser = false;
            menu.RemoveLevelFromLevelList();
        }
        else
        {
            menu.okButtonClicked();
        }

        Game1.exitActiveMenu();
        var choiceApplied = !request.ProfessionChoiceId.HasValue ||
            (!professionsBefore.Contains(request.ProfessionChoiceId.Value) &&
             Game1.player.professions.Contains(request.ProfessionChoiceId.Value));
        var verified = Game1.activeClickableMenu is null && choiceApplied;
        var result = CompletedCloseMenu(
            request,
            beforeOpen,
            beforeType,
            verified ? "applied" : "blocked",
            verified ? "verified" : "observed_mismatch",
            verified
                ? new[] { "level_up_menu_completed_with_native_perks" }
                : new[] { "level_up_menu_completion_not_observed" });
        if (request.ProfessionChoiceId.HasValue)
        {
            var choiceId = request.ProfessionChoiceId.Value;
            result.RequestedEffect += ";player.professions_contains=" + choiceId + ";pending_level_removed=true";
            result.ObservedEffect += ";player.professions_contains=" + Game1.player.professions.Contains(choiceId).ToString().ToLowerInvariant() +
                ";pending_levels=" + Game1.player.newLevels.Count +
                ";max_health=" + Game1.player.maxHealth +
                ";health=" + Game1.player.health +
                ";stamina=" + Game1.player.stamina;
            result.ChangedFacts = result.ChangedFacts.Concat(new[]
            {
                new SimulatedFactChange
                {
                    Path = "player.professions[" + choiceId + "]",
                    Before = professionsBefore.Contains(choiceId).ToString().ToLowerInvariant(),
                    After = Game1.player.professions.Contains(choiceId).ToString().ToLowerInvariant()
                },
                new SimulatedFactChange
                {
                    Path = "player.new_levels",
                    Before = string.Join(";", newLevelsBefore.Select(level => level.X + ":" + level.Y)),
                    After = string.Join(";", Game1.player.newLevels.Select(level => level.X + ":" + level.Y))
                },
                new SimulatedFactChange { Path = "player.max_health", Before = maxHealthBefore.ToString(), After = Game1.player.maxHealth.ToString() },
                new SimulatedFactChange { Path = "player.health", Before = healthBefore.ToString(), After = Game1.player.health.ToString() },
                new SimulatedFactChange { Path = "player.stamina", Before = staminaBefore.ToString(), After = Game1.player.stamina.ToString() }
            }).ToArray();
        }
        return result;
    }

    private static int[] ReadLevelUpProfessionChoices(LevelUpMenu menu)
    {
        return typeof(LevelUpMenu)
            .GetField("professionsToChoose", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(menu) is IEnumerable<int> choices
                ? choices.ToArray()
                : Array.Empty<int>();
    }

    private static bool CanAdvanceOrdinaryDialogue(
        DialogueBox dialogueBox,
        bool allowSpeakerlessSocialContinuation = false,
        bool allowEventDialogue = false)
    {
        var characterDialogue = dialogueBox.characterDialogue;
        var nativeCharacterQuestion = characterDialogue?.isCurrentDialogueAQuestion();
        // A reply to an NPC question leaves responses populated; only a proven
        // ordinary character line makes those entries irrelevant to native input.
        var provenOrdinaryCharacterDialogue = !Game1.eventUp &&
            !dialogueBox.isQuestion &&
            characterDialogue is not null &&
            nativeCharacterQuestion == false &&
            characterDialogue.answerQuestionBehavior is null &&
            !string.IsNullOrWhiteSpace(characterDialogue.speaker?.Name);
        return !dialogueBox.isQuestion &&
            nativeCharacterQuestion != true &&
            (characterDialogue is null || characterDialogue.answerQuestionBehavior is null) &&
            (dialogueBox.responses is null || dialogueBox.responses.Length == 0 || provenOrdinaryCharacterDialogue) &&
            ((!string.Equals(Game1.currentLocation?.lastQuestionKey, "Sleep", StringComparison.Ordinal) &&
                !string.Equals(Game1.currentLocation?.lastQuestionKey, "SleepTent", StringComparison.Ordinal)) ||
                provenOrdinaryCharacterDialogue) &&
            (!Game1.eventUp || allowEventDialogue) &&
            (dialogueBox.characterDialogue is null ||
                (dialogueBox.characterDialogue is not null &&
                !string.IsNullOrWhiteSpace(dialogueBox.characterDialogue.speaker?.Name)) ||
                allowSpeakerlessSocialContinuation);
    }
}
