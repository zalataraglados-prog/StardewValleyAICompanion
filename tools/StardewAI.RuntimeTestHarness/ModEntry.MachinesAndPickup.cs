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
    private void StartPickupDebris(PendingExecution pending)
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
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", "location.debris[target].chunk_count_decreases_or_removed=true", "target_tile=missing", "target_tile_required"));
            return;
        }
        if (activePickupDebris is not null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), "executor=busy", "pickup_debris_executor_busy"));
            return;
        }
        if (Game1.activeClickableMenu is not null || Game1.dialogueUp)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), "player=menu_open", "pickup_debris_menu_conflict"));
            return;
        }

        var location = Game1.currentLocation;
        var target = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var beforeObserved = DebrisObservedEffect(location, target, request.DebrisIndex);
        var deferredNativeDrop = request.DeferredPickupSourceKind is
            "native_wild_tree_chop_drop" or
            "native_radioactive_ore_node" or
            "native_monster_drop_table" or
            "native_location_artifact_spot" or
            "native_tree_moss_harvest";
        if (string.IsNullOrWhiteSpace(request.QualifiedItemId))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), beforeObserved, "pickup_debris_item_identity_required"));
            return;
        }
        ActionOriginOutputResolution? actionOrigin = null;
        var minimumQuality = 0;
        long? requiredItemCountAfter = null;
        if (deferredNativeDrop)
        {
            if (!request.DeferredPickupMinimumQuality.HasValue ||
                request.DeferredPickupMinimumQuality.Value < 0)
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "pickup_debris",
                    DebrisRequestedEffect(request),
                    beforeObserved,
                    "deferred_pickup_minimum_quality_required"));
                return;
            }
            minimumQuality = request.DeferredPickupMinimumQuality.Value;
            var inventoryNow = CountInventoryItemAtOrAboveQuality(
                request.QualifiedItemId,
                minimumQuality);
            var debrisNow = CountLocationDebrisChunks(
                location,
                request.QualifiedItemId,
                minimumQuality);
            if (!request.InventoryItemTotalBefore.HasValue ||
                !request.DeferredPickupDebrisItemTotalBefore.HasValue ||
                !request.DeferredPickupGuaranteedMinimumQuantity.HasValue ||
                request.DeferredPickupGuaranteedMinimumQuantity.Value <= 0)
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "pickup_debris",
                    DebrisRequestedEffect(request),
                    beforeObserved,
                    "deferred_pickup_native_output_conservation_mismatch"));
                return;
            }
            if (!request.AcquisitionRequiredAmount.HasValue ||
                request.AcquisitionRequiredAmount.Value <= 0 ||
                request.AcquisitionRequiredAmount.Value >
                    request.DeferredPickupGuaranteedMinimumQuantity.Value)
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "pickup_debris",
                    DebrisRequestedEffect(request),
                    beforeObserved,
                    "deferred_pickup_required_quantity_invalid"));
                return;
            }
            if (
                Math.Max(
                    0,
                    inventoryNow - request.InventoryItemTotalBefore.Value) +
                Math.Max(
                    0,
                    debrisNow -
                    request.DeferredPickupDebrisItemTotalBefore.Value) <
                request.DeferredPickupGuaranteedMinimumQuantity.Value)
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "pickup_debris",
                    DebrisRequestedEffect(request),
                    beforeObserved,
                    "deferred_pickup_native_output_conservation_mismatch"));
                return;
            }
            if (!TryResolveActionOriginOutput(
                    request,
                    location,
                    request.QualifiedItemId,
                    minimumQuality,
                    request.DeferredPickupGuaranteedMinimumQuantity.Value,
                    out actionOrigin,
                    out var actionOriginReason))
            {
                pending.Completion.SetResult(BlockedWithPrimitive(
                    request,
                    "pickup_debris",
                    DebrisRequestedEffect(request),
                    beforeObserved,
                    actionOriginReason));
                return;
            }
            var requiredQuantity = request.AcquisitionRequiredAmount.Value;
            requiredItemCountAfter = ActionOriginInventoryCredit.RequiredInventoryThreshold(
                InventoryQuantity(actionOrigin.Record.InventoryBefore, request.QualifiedItemId, minimumQuality), requiredQuantity);
            if (ActionOriginInventoryCredit.MeetsRequirement(actionOrigin.DirectInventoryQuantity, requiredQuantity))
            {
                pending.Completion.SetResult(
                    CompletePickupDebrisAlreadyCollected(
                        request,
                        location,
                        target,
                        beforeObserved,
                        inventoryNow,
                        actionOrigin));
                ConsumeActionOriginOutput(request);
                return;
            }
        }
        Debris debris;
        Chunk chunk;
        var rebound = deferredNativeDrop
            ? TryRebindDeferredPickupDebris(
                location,
                target,
                request.QualifiedItemId,
                minimumQuality,
                actionOrigin!,
                out debris,
                out chunk)
            : TryRebindPickupDebris(
                location,
                target,
                request.DebrisIndex,
                request.QualifiedItemId,
                out debris,
                out chunk);
        if (!rebound)
        {
            var itemCountAfterNativeCollection = deferredNativeDrop
                ? CountInventoryItemAtOrAboveQuality(
                    request.QualifiedItemId,
                    minimumQuality)
                : CountInventoryItem(request.QualifiedItemId);
            if (request.InventoryItemTotalBefore.HasValue &&
                itemCountAfterNativeCollection >
                    request.InventoryItemTotalBefore.Value &&
                !deferredNativeDrop &&
                ManhattanDistance(Game1.player.TilePoint, target) <= 3)
            {
                pending.Completion.SetResult(
                    CompletePickupDebrisAlreadyCollected(
                        request,
                        location,
                        target,
                        beforeObserved,
                        itemCountAfterNativeCollection,
                        null));
                return;
            }
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), beforeObserved, "pickup_debris_target_not_found"));
            return;
        }

        var itemId = DebrisQualifiedItemId(debris);
        if (!string.Equals(itemId, request.QualifiedItemId, StringComparison.OrdinalIgnoreCase))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), beforeObserved, "pickup_debris_item_mismatch"));
            return;
        }
        var questReceiptReason = ValidateQuestResourceReceiptTarget(request, itemId);
        if (questReceiptReason is not null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), beforeObserved, questReceiptReason));
            return;
        }
        var debrisItem = debris.item ?? ItemRegistry.Create(itemId, 1, debris.itemQuality);
        if (!ValidateSpecialOrderCollectItemTarget(
            request,
            debrisItem,
            out _,
            out var specialOrderCollectReason))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), beforeObserved, specialOrderCollectReason));
            return;
        }
        if (!Game1.player.couldInventoryAcceptThisItem(debrisItem))
        {
            pending.Completion.SetResult(BlockedWithPrimitive(request, "pickup_debris", DebrisRequestedEffect(request), beforeObserved, "pickup_debris_inventory_cannot_accept_item"));
            return;
        }
        activePickupDebris = new ActivePickupDebris(
            pending,
            location,
            debris,
            chunk,
            target,
            itemId,
            location.debris.Count,
            debris.Chunks.Count,
            deferredNativeDrop
                ? CountInventoryItemAtOrAboveQuality(
                    itemId,
                    minimumQuality)
                : CountInventoryItem(itemId),
            InventoryStackSignature(),
            DebrisRequestedEffect(request),
            minimumQuality,
            requiredItemCountAfter,
            actionOrigin?.Record);
    }

    private void TickPickupDebris()
    {
        if (activePickupDebris is null)
        {
            return;
        }

        var active = activePickupDebris;
        active.ElapsedTicks++;
        if (!Context.IsWorldReady || !ReferenceEquals(Game1.currentLocation, active.Location))
        {
            CompletePickupDebrisBlocked(active, "pickup_debris_location_changed");
            return;
        }
        if (NativeCombatBudget.ParentTimedOut(active.ElapsedTicks, active.CombatInterruptedTicks, active.MaxTicks))
        {
            CompletePickupDebrisBlocked(active, "pickup_debris_natural_collection_timeout");
            return;
        }

        var debrisStillPresent = active.Location.debris.Contains(active.Debris);
        var chunkStillPresent = debrisStillPresent && active.Debris.Chunks.Contains(active.Chunk);
        var itemCountAfter = active.ActionOriginRecord is null
            ? CountInventoryItem(active.QualifiedItemId)
            : CountInventoryItemAtOrAboveQuality(
                active.QualifiedItemId,
                active.MinimumQuality);
        var originInventoryChanged = itemCountAfter != active.LastActionOriginInventoryCount;
        active.LastActionOriginInventoryCount = itemCountAfter;
        if (active.RequiredItemCountAfter.HasValue &&
            itemCountAfter >= active.RequiredItemCountAfter.Value && originInventoryChanged &&
            HasCollectedRequiredActionOriginOutput(active) ||
            !active.RequiredItemCountAfter.HasValue &&
            (!debrisStillPresent || !chunkStillPresent) &&
            itemCountAfter > active.ItemCountBefore)
        {
            // A partial native collection can leave another chunk of the same
            // group flying into the player. Keep it on this receipt, not the next walk.
            if (active.Location is Farm && active.ActionOriginRecord is null &&
                !active.RequiredItemCountAfter.HasValue && string.IsNullOrEmpty(active.Pending.Request.QuestFamily) &&
                Game1.activeClickableMenu is null && !Game1.dialogueUp && Game1.timeOfDay < 2550 &&
                debrisStillPresent && active.Debris.chunksMoveTowardPlayer &&
                ReferenceEquals(active.Debris.player.Value, Game1.player) &&
                NativePickupSettlement.ShouldWait(active.PickupSettlementTicks, active.ElapsedTicks, active.MaxTicks,
                    active.Debris.Chunks.Any(chunk => chunk.xVelocity.Value != 0 || chunk.yVelocity.Value != 0)))
            {
                StopAllMovement();
                active.PickupSettlementTicks++;
                return;
            }
            CompletePickupDebris(active, itemCountAfter);
            return;
        }

        if (active.Location is MineShaft mine && ImmediateMiningThreat(mine))
        {
            StopAllMovement();
            active.CombatInterrupted = true;
            active.CombatInterruptedTicks++;
            return;
        }
        active.CombatInterrupted = false;

        if (!chunkStillPresent)
        {
            if (active.ActionOriginRecord is not null &&
                TryRebindDeferredPickupDebris(
                    active.Location,
                    active.PathTarget,
                    active.QualifiedItemId,
                    active.MinimumQuality,
                    active.ActionOriginRecord,
                    out var nextDebris,
                    out var nextChunk))
            {
                active.Debris = nextDebris;
                active.Chunk = nextChunk;
                active.Path.Clear();
                active.PathIndex = 0;
                active.WaitAtTargetTicks = 0;
                return;
            }
            CompletePickupDebrisBlocked(active, "pickup_debris_removed_without_inventory_gain");
            return;
        }
        if (Game1.activeClickableMenu is not null || Game1.dialogueUp)
        {
            CompletePickupDebrisBlocked(
                active,
                "pickup_debris_menu_conflict_during_move");
            return;
        }
        if (Game1.player.UsingTool || !Game1.player.CanMove)
        {
            StopAllMovement();
            active.TransientBusyTicks++;
            if (active.TransientBusyTicks > 180)
            {
                CompletePickupDebrisBlocked(
                    active,
                    "pickup_debris_transient_tool_state_timeout");
            }
            return;
        }
        active.TransientBusyTicks = 0;

        var target = DebrisChunkTile(active.Chunk);
        var targetWalkable = IsTileWalkable(active.Location, target) &&
            !IsTileOccupiedByCharacter(active.Location, target);
        if (Game1.player.TilePoint == target)
        {
            StopAllMovement();
            active.WaitAtTargetTicks++;
            if (active.WaitAtTargetTicks > 120)
            {
                active.Path.Clear();
                active.PathIndex = 0;
                active.WaitAtTargetTicks = 0;
            }
            return;
        }
        if (!targetWalkable &&
            ManhattanDistance(Game1.player.TilePoint, target) <= 1)
        {
            StartMoving(DirectionTo(Game1.player.TilePoint, target));
            MovePlayerForTick();
            active.WaitAtTargetTicks++;
            if (active.WaitAtTargetTicks > 120)
            {
                active.Path.Clear();
                active.PathIndex = 0;
                active.WaitAtTargetTicks = 0;
            }
            return;
        }

        if (active.PathIndex >= active.Path.Count || active.PathTarget != target)
        {
            var path = targetWalkable
                ? TryBuildTilePath(
                    active.Location,
                    Game1.player.TilePoint,
                    target,
                    512,
                    out var pathReason,
                    avoidSoftObstacles: true,
                    allowRemovableObstacles: false)
                : BuildAdjacentToolPath(
                    active.Location,
                    target,
                    512,
                    out pathReason,
                    avoidSoftObstacles: true,
                    allowRemovableObstacles: false);
            if (path is null)
            {
                active.PathFailures++;
                if (active.PathFailures > 90)
                {
                    CompletePickupDebrisBlocked(active, "pickup_debris_dynamic_path_unavailable:" + pathReason);
                }
                return;
            }
            active.Path = path;
            active.PathIndex = 0;
            active.PathTarget = target;
            active.PathFailures = 0;
        }

        if (active.PathIndex >= active.Path.Count)
        {
            return;
        }
        var next = active.Path[active.PathIndex];
        if (Game1.player.TilePoint == next)
        {
            active.PathIndex++;
            return;
        }
        if (!IsTileWalkable(active.Location, next) || IsTileOccupiedByCharacter(active.Location, next))
        {
            active.Path.Clear();
            active.PathIndex = 0;
            return;
        }

        var movedSinceLastTick = Vector2.DistanceSquared(active.LastPosition, Game1.player.Position) >= 0.01f;
        active.LastPosition = Game1.player.Position;
        StartMoving(DirectionTo(Game1.player.TilePoint, next));
        MovePlayerForTick();
        if (Game1.player.TilePoint == next)
        {
            active.PathIndex++;
        }
        if (!movedSinceLastTick)
        {
            active.StuckTicks++;
            if (active.StuckTicks > 45)
            {
                active.Path.Clear();
                active.PathIndex = 0;
                active.StuckTicks = 0;
            }
        }
        else
        {
            active.StuckTicks = 0;
        }
    }

    private void CompletePickupDebris(ActivePickupDebris active, int itemCountAfter)
    {
        StopAllMovement();
        activePickupDebris = null;
        var request = active.Pending.Request;
        var inventoryAfter = InventoryStackSignature();
        var result = new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "applied",
            FeedbackAvailable = true,
            ActualTicks = active.ElapsedTicks,
            StartedAt = active.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            TrainingImpactScope = "executor_calibration",
            PrimitiveKind = "pickup_debris",
            PrimitiveVerificationStatus = "verified",
            PrimitiveVerificationReasons = active.ActionOriginRecord is null
                ? new[] { "bfs_reached_live_debris", "game_update_naturally_collected_chunk", "inventory_item_count_increased", "no_direct_debris_collect_call" }
                : new[] { "exact_action_origin_debris_identity_bound", "bfs_reached_live_action_origin_debris", "game_update_naturally_collected_chunk", "required_inventory_quantity_reached", "no_direct_debris_collect_call" },
            RequestedEffect = active.RequestedEffect,
            ObservedEffect = "debris_present=" + active.Location.debris.Contains(active.Debris).ToString().ToLowerInvariant() + ";item_count=" + itemCountAfter + ";player.tile=" + Game1.player.TilePoint.X + "," + Game1.player.TilePoint.Y,
            ChangedFacts = new[]
            {
                new SimulatedFactChange { Path = "locations[" + active.LocationId + "].debris.count", Before = active.DebrisCountBefore.ToString(), After = active.Location.debris.Count.ToString() },
                new SimulatedFactChange { Path = "player.inventory.stack_signature", Before = active.InventoryBefore, After = inventoryAfter },
                new SimulatedFactChange { Path = "player.inventory.count[" + active.QualifiedItemId + "]", Before = active.ItemCountBefore.ToString(), After = itemCountAfter.ToString() }
            }
        };
        ApplyQuestResourceReceiptFeedback(result, request);
        if (string.Equals(request.QuestFamily, "special_order", StringComparison.Ordinal))
        {
            ApplySpecialOrderCollectFeedback(result, request, request.QuestExpectedCurrentCount);
        }
        if (active.ActionOriginRecord is not null)
        {
            ConsumeActionOriginOutput(request);
        }
        active.Pending.Completion.SetResult(result);
    }

    private TrainingExecutionResult CompletePickupDebrisAlreadyCollected(
        TrainingExecutionRequest request,
        GameLocation location,
        Point target,
        string beforeObserved,
        int itemCountAfter,
        ActionOriginOutputResolution? actionOrigin)
    {
        StopAllMovement();
        return new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "applied",
            FeedbackAvailable = true,
            ActualTicks = 0,
            StartedAt = DateTimeOffset.UtcNow.ToString("O"),
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            TrainingImpactScope = "executor_calibration",
            PrimitiveKind = "pickup_debris",
            PrimitiveVerificationStatus = "verified",
            PrimitiveVerificationReasons = actionOrigin is null
                ? new[]
                {
                    "target_chunk_absent_after_native_proximity_collection",
                    "inventory_item_count_increased_since_snapshot",
                    "player_remained_within_three_tiles_of_snapshot_target",
                    "no_direct_debris_collect_call"
                }
                : new[]
                {
                    "exact_action_origin_direct_inventory_delta_bound",
                    "required_inventory_quantity_reached",
                    "no_direct_debris_collect_call"
                },
            RequestedEffect = DebrisRequestedEffect(request),
            ObservedEffect =
                beforeObserved +
                (actionOrigin is null ? ";debris_present=false" : ";action_origin_collected_quantity_lower_bound=" + actionOrigin.DirectInventoryQuantity) + ";item_count=" +
                itemCountAfter +
                ";player.tile=" +
                Game1.player.TilePoint.X +
                "," +
                Game1.player.TilePoint.Y,
            ChangedFacts = AlreadyCollectedPickupFacts(request, location, target, itemCountAfter, actionOrigin)
        };
    }

    private void CompletePickupDebrisBlocked(ActivePickupDebris active, string reason)
    {
        StopAllMovement();
        activePickupDebris = null;
        active.Pending.Completion.SetResult(BlockedWithPrimitive(
            active.Pending.Request,
            "pickup_debris",
            active.RequestedEffect,
            "debris_present=" + active.Location.debris.Contains(active.Debris).ToString().ToLowerInvariant() + ";item_count=" + CountInventoryItem(active.QualifiedItemId),
            reason));
    }

    private static Point DebrisChunkTile(Chunk chunk)
    {
        return new Point(
            (int)((chunk.position.X + 32f) / Game1.tileSize),
            (int)((chunk.position.Y + 32f) / Game1.tileSize));
    }

    private static Debris? DebrisAt(GameLocation location, Point target, int? debrisIndex, string qualifiedItemId = "")
    {
        var indexes = Enumerable.Range(0, location.debris.Count);
        if (debrisIndex.HasValue && debrisIndex.Value >= 0 && debrisIndex.Value < location.debris.Count)
        {
            indexes = new[] { debrisIndex.Value }
                .Concat(indexes.Where(index => index != debrisIndex.Value));
        }

        foreach (var index in indexes)
        {
            var debris = location.debris[index];
            if (DebrisChunkAt(debris, target) is not null &&
                (string.IsNullOrWhiteSpace(qualifiedItemId) ||
                 string.Equals(DebrisQualifiedItemId(debris), qualifiedItemId, StringComparison.OrdinalIgnoreCase)))
            {
                return debris;
            }
        }

        return null;
    }

    private static bool TryRebindPickupDebris(
        GameLocation location,
        Point snapshotTarget,
        int? debrisIndex,
        string qualifiedItemId,
        out Debris debris,
        out Chunk chunk)
    {
        const int maximumNaturalChunkDriftTiles = 3;
        if (debrisIndex.HasValue &&
            debrisIndex.Value >= 0 &&
            debrisIndex.Value < location.debris.Count)
        {
            var indexed = location.debris[debrisIndex.Value];
            var indexedChunk = NearestDebrisChunk(
                indexed,
                snapshotTarget,
                maximumNaturalChunkDriftTiles);
            if (indexedChunk is not null &&
                string.Equals(
                    DebrisQualifiedItemId(indexed),
                    qualifiedItemId,
                    StringComparison.OrdinalIgnoreCase))
            {
                debris = indexed;
                chunk = indexedChunk;
                return true;
            }
        }

        var candidates = location.debris
            .Where(value => string.Equals(
                DebrisQualifiedItemId(value),
                qualifiedItemId,
                StringComparison.OrdinalIgnoreCase))
            .Select(value => new
            {
                Debris = value,
                Chunk = NearestDebrisChunk(
                    value,
                    snapshotTarget,
                    maximumNaturalChunkDriftTiles)
            })
            .Where(value => value.Chunk is not null)
            .Select(value => new
            {
                value.Debris,
                Chunk = value.Chunk!,
                Distance = ManhattanDistance(
                    snapshotTarget,
                    DebrisChunkTile(value.Chunk!))
            })
            .OrderBy(value => value.Distance)
            .ToArray();
        if (candidates.Length == 0 ||
            candidates.Length > 1 &&
            candidates[0].Distance == candidates[1].Distance)
        {
            debris = null!;
            chunk = null!;
            return false;
        }

        debris = candidates[0].Debris;
        chunk = candidates[0].Chunk;
        return true;
    }

    private static bool TryRebindDeferredPickupDebris(
        GameLocation location,
        Point sourceTile,
        string qualifiedItemId,
        int minimumQuality,
        ActionOriginOutputResolution actionOrigin,
        out Debris debris,
        out Chunk chunk)
    {
        return TryRebindDeferredPickupDebris(
            location,
            sourceTile,
            qualifiedItemId,
            minimumQuality,
            actionOrigin.Record,
            out debris,
            out chunk);
    }

    private static bool TryRebindDeferredPickupDebris(
        GameLocation location,
        Point sourceTile,
        string qualifiedItemId,
        int minimumQuality,
        ActionOriginOutputRecord actionOrigin,
        out Debris debris,
        out Chunk chunk)
    {
        const int maximumNativeDropDistanceTiles = 12;
        var candidate = location.debris
            .Select((value, debrisIndex) => new
            {
                Debris = value,
                DebrisIndex = debrisIndex
            })
            .Where(value => string.Equals(
                DebrisQualifiedItemId(value.Debris),
                qualifiedItemId,
                StringComparison.OrdinalIgnoreCase) &&
                (value.Debris.item?.Quality ??
                    value.Debris.itemQuality) >= minimumQuality &&
                (actionOrigin.ProducedDebris.Contains(value.Debris) ||
                 value.Debris.Chunks.Any(
                     actionOrigin.ProducedChunks.Contains)))
            .SelectMany(value => value.Debris.Chunks.Select(
                (candidateChunk, chunkIndex) => new
                {
                    value.Debris,
                    value.DebrisIndex,
                    Chunk = candidateChunk,
                    ChunkIndex = chunkIndex,
                    Tile = DebrisChunkTile(candidateChunk),
                    Distance = ManhattanDistance(
                        sourceTile,
                        DebrisChunkTile(candidateChunk))
                }))
            .Where(value => actionOrigin.ProducedChunks.Contains(value.Chunk))
            .Where(value => value.Distance <=
                maximumNativeDropDistanceTiles)
            .OrderBy(value => value.Distance)
            .ThenBy(value => value.Tile.Y)
            .ThenBy(value => value.Tile.X)
            .ThenBy(value => value.DebrisIndex)
            .ThenBy(value => value.ChunkIndex)
            .FirstOrDefault();
        if (candidate is null)
        {
            debris = null!;
            chunk = null!;
            return false;
        }
        debris = candidate.Debris;
        chunk = candidate.Chunk;
        return true;
    }

    private static int CountLocationDebrisChunks(
        GameLocation location,
        string qualifiedItemId,
        int minimumQuality) => location.debris
        .Where(value => string.Equals(
            DebrisQualifiedItemId(value),
            qualifiedItemId,
            StringComparison.OrdinalIgnoreCase) &&
            (value.item?.Quality ?? value.itemQuality) >= minimumQuality)
        .Sum(value => value.Chunks.Count);

    private static Chunk? NearestDebrisChunk(
        Debris debris,
        Point target,
        int maximumDistance)
    {
        return debris.Chunks
            .Select(value => new
            {
                Chunk = value,
                Distance = ManhattanDistance(
                    target,
                    DebrisChunkTile(value))
            })
            .Where(value => value.Distance <= maximumDistance)
            .OrderBy(value => value.Distance)
            .FirstOrDefault()
            ?.Chunk;
    }

    private static string DebrisQualifiedItemId(Debris debris)
    {
        return debris.item?.QualifiedItemId ?? ItemRegistry.QualifyItemId(debris.itemId.Value) ?? debris.itemId.Value;
    }

    private static Chunk? DebrisChunkAt(Debris debris, Point target)
    {
        return debris.Chunks.FirstOrDefault(chunk =>
            (int)((chunk.position.X + 32f) / Game1.tileSize) == target.X &&
            (int)((chunk.position.Y + 32f) / Game1.tileSize) == target.Y);
    }

    private static string DebrisRequestedEffect(TrainingExecutionRequest request)
    {
        return "location.debris[" + (request.DebrisIndex.HasValue ? request.DebrisIndex.Value.ToString() : request.TargetTileX + "," + request.TargetTileY) + "].chunk_count_decreases_or_removed=true;player.inventory.updated;collection=native_proximity" +
            (string.IsNullOrWhiteSpace(request.DeferredPickupSourceKind)
                ? string.Empty
                : ";deferred_source=" + request.DeferredPickupSourceKind);
    }

    private static string DebrisObservedEffect(GameLocation location, Point target, int? debrisIndex)
    {
        var debris = DebrisAt(location, target, debrisIndex);
        if (debris is null)
        {
            return "debris_present=false";
        }

        var index = location.debris.IndexOf(debris);
        return "debris_present=true;debris_index=" + index + ";chunk_count=" + debris.Chunks.Count + ";qualified_item_id=" + (debris.item?.QualifiedItemId ?? debris.itemId.Value);
    }

    private static int CountInventoryItem(string qualifiedItemId)
    {
        if (string.IsNullOrWhiteSpace(qualifiedItemId))
        {
            return 0;
        }

        return Game1.player.Items
            .Where(item => item is not null && string.Equals(item.QualifiedItemId, qualifiedItemId, StringComparison.OrdinalIgnoreCase))
            .Sum(item => item!.Stack);
    }

    private TrainingExecutionResult ExecuteSetupMachineOutputTarget(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            return Blocked(request, reasons.ToArray());
        }

        if (!request.TargetTileX.HasValue || !request.TargetTileY.HasValue)
        {
            return BlockedWithPrimitive(request, "debug_setup_machine_output_target", "farm.machines[target].ready_for_harvest=true", "target_tile=missing", "target_tile_required");
        }

        var started = DateTimeOffset.UtcNow.ToString("O");
        var farm = Game1.getFarm();
        Game1.currentLocation = farm;
        Game1.player.currentLocation = farm;
        var target = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var tile = new Vector2(target.X, target.Y);
        var outputItemId = string.IsNullOrWhiteSpace(request.QualifiedItemId)
            ? QualifyObjectId(string.IsNullOrWhiteSpace(request.ShopItemId) ? "388" : request.ShopItemId)
            : request.QualifiedItemId;
        var beforeMachine = MachineObservedEffect(farm, target);
        ClearReadyMachineOutputsForFixture(farm, tile);
        farm.objects.Remove(tile);
        farm.terrainFeatures.Remove(tile);

        var fixtureTapperTreeType =
            request.FixtureMachineTapperTreeType ?? string.Empty;
        Tree? fixtureTapperTree = null;
        if (!string.IsNullOrWhiteSpace(fixtureTapperTreeType))
        {
            fixtureTapperTree = new Tree(
                fixtureTapperTreeType,
                Tree.treeStage);
            fixtureTapperTree.tapped.Value = true;
            fixtureTapperTree.hasSeed.Value = false;
            fixtureTapperTree.wasShakenToday.Value = false;
            farm.terrainFeatures[tile] = fixtureTapperTree;
        }

        var machineItemId = string.IsNullOrWhiteSpace(request.ExpectedShopId)
            ? "12"
            : request.ExpectedShopId;
        if (request.FixtureMachineHarvestUseNativeConfig)
        {
            var nativeMachine = DataLoader.Machines(Game1.content)
                .Where(pair =>
                    !string.IsNullOrWhiteSpace(
                        pair.Value.ExperienceGainOnHarvest))
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (string.IsNullOrWhiteSpace(nativeMachine.Key))
            {
                return BlockedWithPrimitive(
                    request,
                    "debug_setup_machine_output_target",
                    "machine_harvest_experience=native_configured",
                    "native_machine=unavailable",
                    "native_machine_harvest_experience_fixture_unavailable");
            }
            machineItemId = nativeMachine.Key.StartsWith(
                "(BC)",
                StringComparison.Ordinal)
                ? nativeMachine.Key[4..]
                : nativeMachine.Key;
        }

        MachineHarvestExperienceFixture.ApplySkillProfile(
            request.FixtureMachineHarvestSkillProfile);
        var machine = new StardewValley.Object(tile, machineItemId)
        {
            heldObject =
            {
                Value = ItemRegistry.Create<StardewValley.Object>(outputItemId, Math.Max(1, request.Quantity ?? 1))
            },
            readyForHarvest =
            {
                Value = true
            }
        };
        machine.MinutesUntilReady = 0;
        var machineData = machine.GetMachineData();
        var fixtureOutputRuleId =
            request.FixtureMachineLastOutputRuleId ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(fixtureOutputRuleId) &&
            machineData?.OutputRules?.Count(rule => string.Equals(
                rule.Id,
                fixtureOutputRuleId,
                StringComparison.Ordinal)) != 1)
        {
            return BlockedWithPrimitive(
                request,
                "debug_setup_machine_output_target",
                "machine_last_output_rule_id=" + fixtureOutputRuleId,
                "matching_output_rule_count=" +
                    (machineData?.OutputRules?.Count(rule => string.Equals(
                        rule.Id,
                        fixtureOutputRuleId,
                        StringComparison.Ordinal)) ?? 0),
                "fixture_machine_output_rule_id_unavailable");
        }
        machine.lastOutputRuleId.Value = fixtureOutputRuleId;
        if (request.FixtureMachineHarvestExperienceOverride)
        {
            if (machineData is null)
            {
                return BlockedWithPrimitive(
                    request,
                    "debug_setup_machine_output_target",
                    "machine_harvest_experience=" +
                        request.FixtureMachineHarvestExperienceRaw,
                    "machine_data=unavailable",
                    "machine_harvest_experience_fixture_data_unavailable");
            }
            machineData.ExperienceGainOnHarvest =
                request.FixtureMachineHarvestExperienceRaw;
        }
        farm.objects[tile] = machine;
        MoveFixtureFarmerToFarmAdjacent(target);
        RefreshTransparentMachineProbeCache();

        var verified = MachineAt(farm, target) is
            { readyForHarvest.Value: true, heldObject.Value: not null } &&
            machineData is not null &&
            string.Equals(
                machine.lastOutputRuleId.Value ?? string.Empty,
                fixtureOutputRuleId,
                StringComparison.Ordinal) &&
            (fixtureTapperTree is null ||
             machine.IsTapper() &&
             farm.terrainFeatures.TryGetValue(tile, out var feature) &&
             ReferenceEquals(feature, fixtureTapperTree) &&
             fixtureTapperTree.GetType() == typeof(Tree) &&
             fixtureTapperTree.tapped.Value &&
             string.Equals(
                 fixtureTapperTree.treeType.Value,
                 fixtureTapperTreeType,
                 StringComparison.Ordinal)) &&
            (!request.FixtureMachineHarvestExperienceOverride ||
             string.Equals(
                 machineData.ExperienceGainOnHarvest ?? string.Empty,
                 request.FixtureMachineHarvestExperienceRaw,
                 StringComparison.Ordinal));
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
            PrimitiveKind = "debug_setup_machine_output_target",
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = verified
                ? new[] { "isolated_runtime_fixture_machine_output_ready", "qualified_item_id=" + outputItemId }
                : new[] { "fixture_machine_output_not_ready", "qualified_item_id=" + outputItemId },
            RequestedEffect = "farm.machines[" + target.X + "," + target.Y + "].ready_for_harvest=true;held_item=" + outputItemId,
            ObservedEffect = MachineObservedEffect(farm, target) +
                ";machine_qualified_item_id=" + machine.QualifiedItemId +
                ";harvest_experience_raw=" +
                (machineData?.ExperienceGainOnHarvest ?? string.Empty) +
                ";last_output_rule_id=" +
                (machine.lastOutputRuleId.Value ?? string.Empty) +
                ";tapper_tree_type=" + fixtureTapperTreeType +
                ";skill_profile=" +
                request.FixtureMachineHarvestSkillProfile,
            BlockReasons = verified ? Array.Empty<string>() : new[] { "fixture_machine_output_not_ready" },
            ChangedFacts = verified
                ? new[]
                {
                    new SimulatedFactChange
                    {
                        Path = "farm.machines[" + target.X + "," + target.Y + "]",
                        Before = beforeMachine,
                        After = MachineObservedEffect(farm, target)
                    }
                }
                : Array.Empty<SimulatedFactChange>()
        };
    }

    // Unlike couldInventoryAcceptThisItem, a machine can fill several stacks.
    // An unsuccessful checkForAction can still transfer part of the output.
    private static bool CanReceiveFullMachineOutput(Farmer player, Item output)
    {
        long remaining = output.Stack;
        if (remaining <= 0) return false;
        for (var slot = 0; slot < player.MaxItems; slot++)
        {
            var item = slot < player.Items.Count ? player.Items[slot] : null;
            if (item is null)
                remaining -= Math.Max(0, output.maximumStackSize());
            else if (item.canStackWith(output))
                remaining -= Math.Max(0, item.maximumStackSize() - item.Stack);
            if (remaining <= 0) return true;
        }
        return false;
    }

    private TrainingExecutionResult ExecuteCollectMachineOutput(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            return Blocked(request, reasons.ToArray());
        }

        if (!request.TargetTileX.HasValue || !request.TargetTileY.HasValue)
        {
            return BlockedWithPrimitive(request, "collect_machine_output", "farm.machines[target].held_item=null;player.inventory.updated", "target_tile=missing", "target_tile_required");
        }

        var started = DateTimeOffset.UtcNow.ToString("O");
        var location = Game1.currentLocation;
        if (location is null || string.IsNullOrWhiteSpace(request.LocationId) ||
            !string.Equals(location.NameOrUniqueName, request.LocationId, StringComparison.OrdinalIgnoreCase))
        {
            return BlockedWithPrimitive(request, "collect_machine_output", MachineRequestedEffect(request), "location_id=" + (location?.NameOrUniqueName ?? "unavailable"), "collect_machine_output_location_mismatch");
        }
        var target = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var requested = MachineRequestedEffect(request);
        var beforeObserved = MachineObservedEffect(location, target);
        var machine = MachineAt(location, target);
        if (machine is null)
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, "collect_machine_output_target_not_found");
        }

        if (!machine.readyForHarvest.Value || machine.heldObject.Value is null)
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, "collect_machine_output_not_ready");
        }

        var output = machine.heldObject.Value;
        var outputId = output.QualifiedItemId;
        if (!string.IsNullOrWhiteSpace(request.QualifiedItemId) &&
            !string.Equals(outputId, request.QualifiedItemId, StringComparison.OrdinalIgnoreCase))
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, "collect_machine_output_item_mismatch");
        }
        var resourceQuestReason = ValidateQuestResourceReceiptTarget(request, outputId);
        if (resourceQuestReason is not null)
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, resourceQuestReason);
        }
        if (!ValidateSpecialOrderCollectItemTarget(
            request,
            output,
            out var specialOrderCollectCountBefore,
            out var specialOrderCollectReason))
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, specialOrderCollectReason);
        }

        if (!CanReceiveFullMachineOutput(Game1.player, output))
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, "collect_machine_output_inventory_cannot_accept_item");
        }

        if (!TryReadExpectedSkillExperience(request, out var expectedExperience, out var expectedMasteryDelta) ||
            !TryProjectMachineHarvestExperience(machine, out var projectedExperience, out var projectedMasteryDelta) ||
            !expectedExperience.SequenceEqual(projectedExperience) || expectedMasteryDelta != projectedMasteryDelta)
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, "collect_machine_output_experience_projection_drifted");
        }

        var playerTile = Game1.player.TilePoint;
        if (Math.Abs(playerTile.X - target.X) + Math.Abs(playerTile.Y - target.Y) != 1)
        {
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, "collect_machine_output_player_not_adjacent");
        }

        var beforeInventory = InventoryStackSignature();
        var beforeItemCount = CountInventoryItem(outputId);
        var experienceBefore = Enumerable.Range(0, 6).Select(index => Game1.player.experiencePoints[index]).ToArray();
        var masteryBefore = (int)Game1.stats.Get("MasteryExp");
        if (WouldTriggerObjectTrap(location, target, direct: true))
            return BlockedWithPrimitive(request, "collect_machine_output", requested, beforeObserved, ObjectTrapBlocked);

        var acted = machine.checkForAction(Game1.player);
        var machineRetained = ReferenceEquals(machine, MachineAt(location, target));
        var afterInventory = InventoryStackSignature();
        var afterItemCount = CountInventoryItem(outputId);
        var afterObserved = MachineObservedEffect(location, target);
        var actualExperience = Enumerable.Range(0, 6)
            .Select(index => new SkillExperienceDelta(
                Farmer.getSkillNameFromIndex(index).ToLowerInvariant(),
                index,
                Game1.player.experiencePoints[index] - experienceBefore[index]))
            .Where(delta => delta.Delta != 0 || expectedExperience.Any(expected => expected.SkillIndex == delta.SkillIndex))
            .ToArray();
        var actualMasteryDelta = (int)Game1.stats.Get("MasteryExp") - masteryBefore;
        var experienceVerified = actualExperience.SequenceEqual(expectedExperience) && actualMasteryDelta == expectedMasteryDelta;
        var nativeOutputCycleRescheduled =
            !machine.readyForHarvest.Value &&
            machine.MinutesUntilReady > 0 &&
            machine.heldObject.Value is not null &&
            !ReferenceEquals(machine.heldObject.Value, output);
        var standardMachineCycleRescheduled =
            !machine.IsTapper() &&
            nativeOutputCycleRescheduled;
        var tapperCycleRescheduled =
            machine.IsTapper() &&
            nativeOutputCycleRescheduled &&
            location.terrainFeatures.TryGetValue(new Vector2(target.X, target.Y), out var feature) &&
            feature is Tree tree &&
            tree.GetType() == typeof(Tree) &&
            tree.tapped.Value;
        var outputLifecycleVerified =
            machine.heldObject.Value is null ||
            standardMachineCycleRescheduled ||
            tapperCycleRescheduled;
        var outputLifecycleReason = tapperCycleRescheduled
            ? "tapper_output_cycle_rescheduled"
            : standardMachineCycleRescheduled
                ? "machine_output_cycle_rescheduled"
                : "held_item_cleared";
        var inventoryVerified = afterItemCount > beforeItemCount;
        var verified = acted &&
            machineRetained &&
            outputLifecycleVerified &&
            !machine.readyForHarvest.Value &&
            inventoryVerified &&
            experienceVerified;

        var result = new TrainingExecutionResult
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
            PrimitiveKind = "collect_machine_output",
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = verified
                ? new[] { "machine_output_collected", outputLifecycleReason, "inventory_target_item_count_increased", "machine_harvest_skill_and_mastery_experience_verified", "qualified_item_id=" + outputId }
                : new[]
                {
                    acted ? "checkForAction_returned_true" : "checkForAction_returned_false",
                    !machineRetained ? "machine_missing_or_replaced" :
                        outputLifecycleVerified ? "machine_output_lifecycle_verified" : "held_item_still_present",
                    inventoryVerified ? "inventory_target_item_count_increased" : "inventory_target_item_count_not_increased",
                    experienceVerified ? "machine_harvest_experience_verified" : "machine_harvest_experience_mismatch"
                },
            RequestedEffect = requested,
            ObservedEffect = afterObserved +
                ";skill_experience_deltas_json=" + JsonSerializer.Serialize(actualExperience) +
                ";mastery_experience_delta=" + actualMasteryDelta,
            BlockReasons = verified ? Array.Empty<string>() : new[]
            {
                !machineRetained ? "machine_missing_or_replaced" :
                    acted ? "collect_machine_output_post_state_mismatch" : "collect_machine_output_action_failed"
            },
            ChangedFacts = verified
                ? new[]
                {
                    new SimulatedFactChange
                    {
                        Path = "farm.machines[" + location.NameOrUniqueName + ":" + target.X + "," + target.Y + "]",
                        Before = beforeObserved,
                        After = afterObserved
                    },
                    new SimulatedFactChange
                    {
                        Path = "player.inventory.stack_signature",
                        Before = beforeInventory,
                        After = afterInventory
                    }
                }
                .Concat(actualExperience
                    .Where(delta => delta.Delta != 0)
                    .Select(delta => new SimulatedFactChange
                    {
                        Path = "player.skills." + delta.SkillId + ".experience",
                        Before = experienceBefore[delta.SkillIndex].ToString(CultureInfo.InvariantCulture),
                        After = Game1.player.experiencePoints[delta.SkillIndex].ToString(CultureInfo.InvariantCulture)
                    }))
                .Concat(actualMasteryDelta == 0
                    ? Array.Empty<SimulatedFactChange>()
                    : new[]
                    {
                        new SimulatedFactChange
                        {
                            Path = "stats.MasteryExp",
                            Before = masteryBefore.ToString(CultureInfo.InvariantCulture),
                            After = Game1.stats.Get("MasteryExp").ToString(CultureInfo.InvariantCulture)
                        }
                    })
                .ToArray()
                : Array.Empty<SimulatedFactChange>()
        };
        ApplyQuestResourceReceiptFeedback(result, request);
        if (string.Equals(request.QuestFamily, "special_order", StringComparison.Ordinal))
        {
            ApplySpecialOrderCollectFeedback(result, request, specialOrderCollectCountBefore);
        }
        return result;
    }

    private static bool TryReadExpectedSkillExperience(
        TrainingExecutionRequest request,
        out SkillExperienceDelta[] deltas,
        out int masteryDelta)
    {
        deltas = Array.Empty<SkillExperienceDelta>();
        masteryDelta = 0;
        if (string.IsNullOrWhiteSpace(request.ExpectedSkillExperienceDeltasJson) ||
            !request.ExpectedMasteryExperienceDelta.HasValue)
        {
            return false;
        }
        try
        {
            var parsed = JsonSerializer.Deserialize<SkillExperienceDelta[]>(request.ExpectedSkillExperienceDeltasJson, JsonOptions);
            if (parsed is null || parsed.Any(delta =>
                delta.SkillIndex is < 0 or > 5 ||
                delta.Delta < 0 ||
                !string.Equals(delta.SkillId, Farmer.getSkillNameFromIndex(delta.SkillIndex).ToLowerInvariant(), StringComparison.Ordinal)) ||
                parsed.Select(delta => delta.SkillIndex).Distinct().Count() != parsed.Length)
            {
                return false;
            }
            deltas = parsed.OrderBy(delta => delta.SkillIndex).ToArray();
            masteryDelta = request.ExpectedMasteryExperienceDelta.Value;
            return masteryDelta >= 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryProjectMachineHarvestExperience(
        StardewValley.Object machine,
        out SkillExperienceDelta[] deltas,
        out int masteryDelta)
    {
        deltas = Array.Empty<SkillExperienceDelta>();
        masteryDelta = 0;
        var raw = machine.GetMachineData()?.ExperienceGainOnHarvest ?? string.Empty;
        if (string.IsNullOrEmpty(raw))
        {
            return true;
        }

        var tokens = raw.Split(' ');
        var aggregate = new Dictionary<int, int>();
        var experience = Enumerable.Range(0, 6).Select(index => Game1.player.experiencePoints[index]).ToArray();
        var levels = Enumerable.Range(0, 6).Select(Game1.player.GetUnmodifiedSkillLevel).ToArray();
        try
        {
            for (var index = 0; index < tokens.Length; index += 2)
            {
                var skillIndex = Farmer.getSkillNumberFromName(tokens[index]);
                if (skillIndex == -1 || !ArgUtility.TryGetInt(tokens, index + 1, out var amount, out _, "int amount"))
                {
                    continue;
                }

                var levelBeforeCall = levels.Sum() / 2;
                var effectiveDelta = skillIndex == Farmer.luckSkill || amount <= 0 ? 0 : amount;
                aggregate[skillIndex] = aggregate.TryGetValue(skillIndex, out var current)
                    ? checked(current + effectiveDelta)
                    : effectiveDelta;
                if (effectiveDelta <= 0)
                {
                    continue;
                }
                if (levelBeforeCall >= 25)
                {
                    masteryDelta = checked(masteryDelta + Math.Max(1, skillIndex == Farmer.farmingSkill ? effectiveDelta / 2 : effectiveDelta));
                }

                var oldExperience = experience[skillIndex];
                var newExperience = checked(oldExperience + effectiveDelta);
                var gainedLevel = Farmer.checkForLevelGain(oldExperience, newExperience);
                experience[skillIndex] = newExperience;
                if (gainedLevel != -1)
                {
                    levels[skillIndex] = gainedLevel;
                }
            }
        }
        catch (OverflowException)
        {
            deltas = Array.Empty<SkillExperienceDelta>();
            masteryDelta = 0;
            return false;
        }

        deltas = aggregate
            .OrderBy(pair => pair.Key)
            .Select(pair => new SkillExperienceDelta(
                Farmer.getSkillNameFromIndex(pair.Key).ToLowerInvariant(),
                pair.Key,
                pair.Value))
            .ToArray();
        return true;
    }

    private sealed record SkillExperienceDelta(string SkillId, int SkillIndex, int Delta);

    private TrainingExecutionResult ExecuteSetupMachineInputTarget(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            return Blocked(request, reasons.ToArray());
        }

        if (!request.TargetTileX.HasValue || !request.TargetTileY.HasValue)
        {
            return BlockedWithPrimitive(request, "debug_setup_machine_input_target", "farm.machines[target].loadable_inputs.length>0", "target_tile=missing", "target_tile_required");
        }

        var started = DateTimeOffset.UtcNow.ToString("O");
        var locationId = string.IsNullOrWhiteSpace(request.LocationId)
            ? "Farm"
            : request.LocationId;
        var location = Game1.getLocationFromName(locationId);
        if (location is null)
        {
            return BlockedWithPrimitive(
                request,
                "debug_setup_machine_input_target",
                "location.machines[target].loadable_inputs.length>0",
                "location_id=" + locationId,
                "fixture_location_not_found");
        }
        Game1.currentLocation = location;
        Game1.player.currentLocation = location;
        var target = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var tile = new Vector2(target.X, target.Y);
        var inputItemId = string.IsNullOrWhiteSpace(request.QualifiedItemId)
            ? QualifyObjectId(string.IsNullOrWhiteSpace(request.ShopItemId) ? "262" : request.ShopItemId)
            : request.QualifiedItemId;
        var beforeMachine = MachineObservedEffect(location, target);
        location.objects.Remove(tile);

        var machineItemId = string.IsNullOrWhiteSpace(request.ExpectedShopId)
            ? "(BC)12"
            : request.ExpectedShopId.StartsWith("(", StringComparison.Ordinal)
                ? request.ExpectedShopId
                : "(BC)" + request.ExpectedShopId;
        var machineTemplate = ItemRegistry.Create<StardewValley.Object>(machineItemId);
        long? removedFixtureAnimalId = null;
        if (machineTemplate.GetMachineData()?.IsIncubator == true &&
            location is AnimalHouse animalHouse &&
            animalHouse.isFull() &&
            animalHouse.animalsThatLiveHere.Count > 0)
        {
            removedFixtureAnimalId =
                animalHouse.animalsThatLiveHere[^1];
            animalHouse.animalsThatLiveHere.RemoveAt(
                animalHouse.animalsThatLiveHere.Count - 1);
            animalHouse.animals.Remove(
                removedFixtureAnimalId.Value);
        }
        var placementAccepted = machineTemplate.placementAction(
            location,
            target.X * Game1.tileSize,
            target.Y * Game1.tileSize,
            Game1.player);
        var machine = MachineAt(location, target) ?? machineTemplate;
        if (!location.objects.ContainsKey(tile))
        {
            location.objects[tile] = machine;
        }
        machine.MinutesUntilReady = -1;
        machine.readyForHarvest.Value = false;
        machine.heldObject.Value = null;
        location.objects[tile] = machine;
        var additionalRows = ParseMachineLifecycleAdditionalItems(
            request.ProcessAdditionalItemsJson,
            out var additionalParseReason);
        if (additionalRows is null)
        {
            return BlockedWithPrimitive(
                request,
                "debug_setup_machine_input_target",
                "location.machines[target].loadable_inputs.length>0",
                "additional_items=" + additionalParseReason,
                "fixture_machine_input_additional_items_invalid");
        }
        var inputQuantity = Math.Max(1, request.Quantity ?? 1);
        var inputReserve = additionalRows
            .Where(row => string.Equals(
                row.QualifiedItemId,
                inputItemId,
                StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Quantity);
        var inputSlot = EnsureInventoryItem(
            inputItemId,
            checked(inputQuantity + inputReserve));
        var additionalSlots = new List<string>();
        foreach (var row in additionalRows)
        {
            var slot = EnsureInventoryItem(
                row.QualifiedItemId,
                row.Quantity);
            if (slot < 0)
            {
                return BlockedWithPrimitive(
                    request,
                    "debug_setup_machine_input_target",
                    "location.machines[target].loadable_inputs.length>0",
                    "additional_item=" + row.QualifiedItemId,
                    "fixture_machine_input_inventory_full");
            }
            additionalSlots.Add(
                row.QualifiedItemId + "@" + slot + ":" + row.Quantity);
        }
        MoveFixtureFarmerToLocationAdjacent(
            location,
            target,
            out var stand,
            out var moveReason);

        var input = inputSlot >= 0 ? Game1.player.Items[inputSlot] : null;
        var accepts = input is not null && machine.performObjectDropInAction(input, probe: true, Game1.player);
        var verified = MachineAt(location, target) is not null &&
            placementAccepted &&
            inputSlot >= 0 &&
            accepts &&
            Game1.player.TilePoint == stand;
        RefreshTransparentMachineProbeCache();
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
            PrimitiveKind = "debug_setup_machine_input_target",
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = verified
                ? new[] { "isolated_runtime_fixture_machine_accepts_input_probe", "location_id=" + locationId, "qualified_item_id=" + inputItemId, "input_slot_index=" + inputSlot, "additional_items=" + string.Join(",", additionalSlots), "removed_fixture_animal_id=" + (removedFixtureAnimalId?.ToString() ?? "none") }
                : new[] { "fixture_machine_input_probe_rejected", "location_id=" + locationId, "qualified_item_id=" + inputItemId, "input_slot_index=" + inputSlot, moveReason },
            RequestedEffect = "location.machines[" + locationId + ":" + target.X + "," + target.Y + "].loadable_inputs.length>0;qualified_item_id=" + inputItemId,
            ObservedEffect = MachineObservedEffect(location, target) + ";location_id=" + locationId + ";stand_tile=" + stand.X + "," + stand.Y + ";input_slot_index=" + inputSlot + ";input_probe_accepts=" + accepts.ToString().ToLowerInvariant(),
            BlockReasons = verified ? Array.Empty<string>() : new[] { "fixture_machine_input_probe_rejected" },
            ChangedFacts = verified
                ? new[]
                {
                    new SimulatedFactChange
                    {
                        Path = "locations[" + locationId + "].machines[" + target.X + "," + target.Y + "]",
                        Before = beforeMachine,
                        After = MachineObservedEffect(location, target)
                    },
                    new SimulatedFactChange
                    {
                        Path = "player.inventory.input_slot_index",
                        Before = "unknown",
                        After = inputSlot.ToString()
                    }
                }
                : Array.Empty<SimulatedFactChange>()
        };
    }

    private TrainingExecutionResult ExecuteLoadMachineInput(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            return Blocked(request, reasons.ToArray());
        }

        if (!request.TargetTileX.HasValue || !request.TargetTileY.HasValue)
        {
            return BlockedWithPrimitive(request, "load_machine_input", "farm.machines[target].minutes_until_ready>0_or_ready=true;player.inventory.updated", "target_tile=missing", "target_tile_required");
        }

        if (!request.InputSlotIndex.HasValue)
        {
            return BlockedWithPrimitive(request, "load_machine_input", "farm.machines[target].minutes_until_ready>0_or_ready=true;player.inventory.updated", "input_slot=missing", "input_slot_index_required");
        }

        var started = DateTimeOffset.UtcNow.ToString("O");
        var location = Game1.currentLocation;
        if (location is null || string.IsNullOrWhiteSpace(request.LocationId) ||
            !string.Equals(location.NameOrUniqueName, request.LocationId, StringComparison.OrdinalIgnoreCase))
        {
            return BlockedWithPrimitive(request, "load_machine_input", MachineInputRequestedEffect(request), "location_id=" + (location?.NameOrUniqueName ?? "unavailable"), "load_machine_input_location_mismatch");
        }
        var target = new Point(request.TargetTileX.Value, request.TargetTileY.Value);
        var requested = MachineInputRequestedEffect(request);
        var beforeObserved = MachineObservedEffect(location, target);
        var machine = MachineAt(location, target);
        if (machine is null)
        {
            return BlockedWithPrimitive(request, "load_machine_input", requested, beforeObserved, "load_machine_input_target_not_found");
        }

        if (machine.MinutesUntilReady > 0 || machine.readyForHarvest.Value)
        {
            return BlockedWithPrimitive(request, "load_machine_input", requested, beforeObserved, "load_machine_input_target_busy");
        }

        var inputSlot = request.InputSlotIndex.Value;
        if (inputSlot < 0 || inputSlot >= Game1.player.Items.Count)
        {
            return BlockedWithPrimitive(request, "load_machine_input", requested, beforeObserved, "load_machine_input_slot_out_of_range");
        }

        var input = Game1.player.Items[inputSlot];
        if (input is null)
        {
            return BlockedWithPrimitive(request, "load_machine_input", requested, beforeObserved, "load_machine_input_slot_empty");
        }

        if (!string.IsNullOrWhiteSpace(request.QualifiedItemId) &&
            !string.Equals(input.QualifiedItemId, request.QualifiedItemId, StringComparison.OrdinalIgnoreCase))
        {
            return BlockedWithPrimitive(request, "load_machine_input", requested, beforeObserved, "load_machine_input_item_mismatch");
        }

        if (!string.IsNullOrWhiteSpace(request.QuestCandidateId))
        {
            if (string.IsNullOrWhiteSpace(
                    request.PredictedOutputQualifiedItemId) ||
                request.PredictedOutputAdditionalConsumedItemCount != 0)
            {
                return BlockedWithPrimitive(
                    request,
                    "load_machine_input",
                    requested,
                    beforeObserved,
                    "task_machine_input_prediction_contract_invalid");
            }
            string[] projectedTags;
            string[] nativeTags;
            try
            {
                projectedTags = JsonSerializer.Deserialize<string[]>(
                    request.PredictedOutputContextTagsJson) ??
                    Array.Empty<string>();
                nativeTags = ItemRegistry
                    .Create(request.PredictedOutputQualifiedItemId)
                    .GetContextTags()
                    .OrderBy(tag => tag, StringComparer.Ordinal)
                    .ToArray();
            }
            catch
            {
                return BlockedWithPrimitive(
                    request,
                    "load_machine_input",
                    requested,
                    beforeObserved,
                    "task_machine_input_output_context_tags_invalid");
            }
            if (!projectedTags.SequenceEqual(nativeTags))
            {
                return BlockedWithPrimitive(
                    request,
                    "load_machine_input",
                    requested,
                    beforeObserved,
                    "task_machine_input_output_context_tags_drifted");
            }
            var resourceQuestReason = ValidateQuestResourceSourceTarget(
                request,
                new[] { request.PredictedOutputQualifiedItemId });
            if (resourceQuestReason is not null)
            {
                return BlockedWithPrimitive(
                    request,
                    "load_machine_input",
                    requested,
                    beforeObserved,
                    resourceQuestReason);
            }
            if (!ValidateSpecialOrderCollectSourceTarget(
                    request,
                    request.PredictedOutputQualifiedItemId,
                    out var specialOrderReason))
            {
                return BlockedWithPrimitive(
                    request,
                    "load_machine_input",
                    requested,
                    beforeObserved,
                    specialOrderReason);
            }
        }

        var tracksAnvilDistribution =
            string.Equals(
                request.MachinePredictionTrainingKind,
                "complete_distribution",
                StringComparison.Ordinal);
        var beforeAnvilFeedback = default(
            AnvilReforgeFeedback);
        var beforeAnvilReason = string.Empty;
        if (tracksAnvilDistribution &&
            (!string.Equals(
                machine.QualifiedItemId,
                "(BC)Anvil",
                StringComparison.Ordinal) ||
             string.IsNullOrWhiteSpace(
                 request
                     .MachinePredictionContractFingerprint) ||
             !TryReadAnvilReforgeFeedback(
                 request,
                 input,
                 out beforeAnvilFeedback,
                 out beforeAnvilReason) ||
             !string.Equals(
                 beforeAnvilFeedback.Metric,
                 request.AnvilReforgeUtilityMetric,
                 StringComparison.Ordinal) ||
             !AnvilUtilityMatches(
                 request.AnvilReforgeCurrentUtility,
                 beforeAnvilFeedback.Utility) ||
             !AnvilDistributionRequestIsValid(
                 request)))
        {
            return BlockedWithPrimitive(
                request,
                "load_machine_input",
                requested,
                beforeObserved,
                string.IsNullOrWhiteSpace(
                    beforeAnvilReason)
                        ? "anvil_reforge_distribution_contract_invalid"
                        : beforeAnvilReason);
        }

        if (!machine.performObjectDropInAction(input, probe: true, Game1.player))
        {
            return BlockedWithPrimitive(request, "load_machine_input", requested, beforeObserved, "load_machine_input_probe_rejected");
        }

        var playerTile = Game1.player.TilePoint;
        if (Math.Abs(playerTile.X - target.X) + Math.Abs(playerTile.Y - target.Y) != 1)
        {
            return BlockedWithPrimitive(request, "load_machine_input", requested, beforeObserved, "load_machine_input_player_not_adjacent");
        }

        var beforeInventory = InventoryStackSignature();
        var beforeStack = input.Stack;
        var inputId = input.QualifiedItemId;
        var acted = machine.performObjectDropInAction(input, probe: false, Game1.player);
        var afterInventory = InventoryStackSignature();
        var afterObserved = MachineObservedEffect(location, target);
        var afterSlotItem = inputSlot < Game1.player.Items.Count ? Game1.player.Items[inputSlot] : null;
        var afterStack = afterSlotItem?.Stack ?? 0;
        var machineStarted = machine.MinutesUntilReady > 0 || machine.readyForHarvest.Value || machine.heldObject.Value is not null;
        var inventoryChanged = !string.Equals(beforeInventory, afterInventory, StringComparison.Ordinal) || afterStack < beforeStack;
        var afterAnvilFeedback = default(
            AnvilReforgeFeedback);
        var anvilFeedbackVerified =
            !tracksAnvilDistribution ||
            machine.heldObject.Value is not null &&
            TryReadAnvilReforgeFeedback(
                request,
                machine.heldObject.Value,
                out afterAnvilFeedback,
                out _) &&
            string.Equals(
                afterAnvilFeedback.Metric,
                beforeAnvilFeedback.Metric,
                StringComparison.Ordinal);
        var verified = acted &&
            machineStarted &&
            inventoryChanged &&
            anvilFeedbackVerified &&
            (string.IsNullOrWhiteSpace(request.QuestCandidateId) ||
             string.Equals(
                machine.heldObject.Value?.QualifiedItemId,
                request.PredictedOutputQualifiedItemId,
                StringComparison.OrdinalIgnoreCase));
        var recordedAnvilFeedback =
            tracksAnvilDistribution &&
            anvilFeedbackVerified;
        RefreshTransparentMachineProbeCache();
        var realizedDelta = recordedAnvilFeedback
            ? afterAnvilFeedback.Utility -
              beforeAnvilFeedback.Utility
            : (double?)null;

        var result = new TrainingExecutionResult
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
            PrimitiveKind = "load_machine_input",
            PrimitiveVerificationStatus = verified ? "verified" : "observed_mismatch",
            PrimitiveVerificationReasons = verified
                ? new[] { "machine_input_loaded", "machine_processing_started_or_output_ready", "inventory_updated", tracksAnvilDistribution ? "anvil_reforge_realized_utility_recorded" : "deterministic_or_non_anvil_machine_output", "qualified_item_id=" + inputId }
                : new[] { acted ? "performObjectDropInAction_returned_true" : "performObjectDropInAction_returned_false", machineStarted ? "machine_started" : "machine_not_started", inventoryChanged ? "inventory_changed" : "inventory_not_changed", anvilFeedbackVerified ? "anvil_feedback_verified_or_not_required" : "anvil_feedback_unavailable" },
            RequestedEffect = requested,
            ObservedEffect = afterObserved + ";input_slot_index=" + inputSlot + ";input_stack_before=" + beforeStack + ";input_stack_after=" + afterStack +
                (recordedAnvilFeedback
                    ? ";anvil_reforge_utility_metric=" + afterAnvilFeedback.Metric +
                      ";anvil_reforge_current_utility=" + beforeAnvilFeedback.UtilityText +
                      ";anvil_reforge_realized_utility=" + afterAnvilFeedback.UtilityText +
                      ";anvil_reforge_realized_utility_delta=" +
                      Math.Round(realizedDelta ?? 0, 8).ToString("0.########", CultureInfo.InvariantCulture)
                    : string.Empty),
            BlockReasons = verified ? Array.Empty<string>() : new[] { acted ? "load_machine_input_post_state_mismatch" : "load_machine_input_action_failed" },
            MachineOutputDistributionOutcomeKind =
                tracksAnvilDistribution
                    ? request
                        .MachineOutputDistributionOutcomeKind
                    : string.Empty,
            AnvilReforgeUtilityMetric =
                tracksAnvilDistribution
                    ? afterAnvilFeedback.Metric
                    : string.Empty,
            AnvilReforgeCurrentUtility =
                tracksAnvilDistribution
                    ? beforeAnvilFeedback.Utility
                    : null,
            AnvilReforgeExpectedUtility =
                tracksAnvilDistribution
                    ? request.AnvilReforgeExpectedUtility
                    : null,
            AnvilReforgeRealizedUtility =
                recordedAnvilFeedback
                    ? afterAnvilFeedback.Utility
                    : null,
            AnvilReforgeRealizedUtilityDelta =
                realizedDelta,
            AnvilReforgeRealizedImproved =
                recordedAnvilFeedback
                    ? realizedDelta > 0
                    : null,
            AnvilReforgeRealizedOutcomeJson =
                recordedAnvilFeedback
                    ? afterAnvilFeedback.OutcomeJson
                    : string.Empty,
            ChangedFacts = verified
                ? new[]
                {
                    new SimulatedFactChange
                    {
                        Path = "farm.machines[" + location.NameOrUniqueName + ":" + target.X + "," + target.Y + "]",
                        Before = beforeObserved,
                        After = afterObserved
                    },
                    new SimulatedFactChange
                    {
                        Path = "player.inventory.stack_signature",
                        Before = beforeInventory,
                        After = afterInventory
                    }
                }
                .Concat(
                    tracksAnvilDistribution
                        ? new[]
                        {
                            new SimulatedFactChange
                            {
                                Path =
                                    "machine.anvil.reforge.utility",
                                Before =
                                    beforeAnvilFeedback.UtilityText,
                                After =
                                    afterAnvilFeedback.UtilityText
                            },
                            new SimulatedFactChange
                            {
                                Path =
                                    "machine.anvil.reforge.outcome",
                                Before =
                                    beforeAnvilFeedback.OutcomeJson,
                                After =
                                    afterAnvilFeedback.OutcomeJson
                            }
                        }
                        : Array.Empty<
                            SimulatedFactChange>())
                .ToArray()
                : Array.Empty<SimulatedFactChange>()
        };
        ApplyQuestResourceSourceFeedback(result, request);
        ApplySpecialOrderCollectSourceFeedback(result, request);
        return result;
    }

    private static StardewValley.Object? MachineAt(GameLocation location, Point target)
    {
        return location.objects.TryGetValue(new Vector2(target.X, target.Y), out var obj) &&
            obj.bigCraftable.Value
            ? obj
            : null;
    }
}
