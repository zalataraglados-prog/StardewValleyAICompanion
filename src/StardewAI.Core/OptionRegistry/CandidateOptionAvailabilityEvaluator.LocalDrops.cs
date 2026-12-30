using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    public const string DropReviewState = "drop_review_state";
    internal const string DropReviewHome = "drop_review_home";
    private const int LocalTripMinutes = 10; // One native clock step.

    // A guaranteed output is a filter, not inventory credit. Do not attribute an
    // old pile to this action, or chain another review off a pickup receipt.
    public static EventCandidate? LocalDropAfterWork(SnapshotEnvelope before, SnapshotEnvelope after, ActionQueueItem work)
    {
        var p = work.NormalizedCommand.Parameters;
        var map = ReadOrdinalParameter(p, "target_location");
        if (before.SaveId.Value != after.SaveId.Value || before.PlayerId.Value != after.PlayerId.Value ||
            before.GameTick > after.GameTick || before.StateHash == after.StateHash ||
            map.Length == 0 || ReadStateFieldString(before, "player", "location_id") != map ||
            ReadStateFieldString(after, "player", "location_id") != map ||
            ReadOrdinalParameterInt(p, "target_tile_x") is not int x ||
            ReadOrdinalParameterInt(p, "target_tile_y") is not int y ||
            !ReadableStatus(ReadStateFieldStatus(before, "current_location", "debris")) ||
            ReadStateFieldValue(before, "current_location", "debris") is not { ValueKind: JsonValueKind.Array } old)
            return null;

        var products = WorkProducts(work);
        if (products.Count == 0) return null;
        bool Nearby(int col, int line) => NearWork(x, y, col, line);
        var oldTiles = new Dictionary<DailyPlanCompiler.Product, HashSet<(int, int)>>();
        foreach (var key in products.Keys.ToArray())
        {
            if (!old.EnumerateArray().Any(row => row.ValueKind == JsonValueKind.Object &&
                ReadString(row, "qualified_item_id") == key.Item &&
                (ReadIntOptional(row, "item_quality") is not int quality || quality == key.Quality))) continue;
            var previous = MeasureDrops(before, key, Nearby);
            var current = MeasureDrops(after, key, Nearby);
            if (previous is null || current is null || current.Total <= previous.Total ||
                current.NearbyWithInventory <= previous.NearbyWithInventory)
                products.Remove(key);
            else oldTiles[key] = previous.Tiles;
        }
        if (products.Count == 0) return null;

        // Prefer one walk into a dense group, not a queue of indices that
        // natural attraction can invalidate together during the first walk.
        var local = ReachableDrops(after, (item, col, line) =>
        {
            var key = new DailyPlanCompiler.Product(ReadString(item, "qualified_item_id"), ReadInt(item, "item_quality"));
            return products.ContainsKey(key) && Nearby(col, line) &&
                (!oldTiles.TryGetValue(key, out var occupied) || !occupied.Contains((col, line)));
        }).ToArray();
        return local.OrderByDescending(row => local.Where(other =>
                Math.Abs(row.TileX!.Value - other.TileX!.Value) + Math.Abs(row.TileY!.Value - other.TileY!.Value) <= 1)
            .Sum(other => other.Quantity))
            .ThenBy(row => row.EstimatedTicks).FirstOrDefault();
    }

    private static Dictionary<DailyPlanCompiler.Product, int> WorkProducts(ActionQueueItem work)
    {
        var p = work.NormalizedCommand.Parameters;
        var outputs = work.OptionId switch
        {
            "executor.clear_obstacle" when ReadOrdinalParameter(p, "clear_completion_mode") == "wild_tree_removed" =>
                ReadOrdinalParameter(p, "tree_chop_guaranteed_minimum_outputs_json"),
            "executor.clear_obstacle" when ReadOrdinalParameter(p, "clear_output_projection_status") == "exact" =>
                ReadOrdinalParameter(p, "clear_output_items_json"),
            "executor.harvest_tree_product" or "executor.harvest_fruit_tree" =>
                ReadOrdinalParameter(p, "expected_output_items_json"),
            _ => ""
        };
        return outputs.Length == 0 ? new() : DailyPlanCompiler.ReadMinimumDrops(outputs);
    }

    private static bool NearWork(int x, int y, int col, int line)
    {
        long tiles = Math.Abs((long)col - x) + Math.Abs((long)line - y);
        return tiles <= int.MaxValue / 60 && GameClockBudgetPolicy.TicksToGameMinutes(60 * (int)tiles) <= LocalTripMinutes;
    }

    private static EventCandidate[] RefreshLocalDrop(SnapshotEnvelope snapshot, SmallModelActionParameter[] p)
    {
        if (p.GroupBy(pair => pair.Name).Any(group => group.Count() != 1) ||
            ReadOrdinalParameter(p, DropReviewState) != snapshot.StateHash ||
            ReadOrdinalParameterInt(p, "target_tile_x") is not int targetX ||
            ReadOrdinalParameterInt(p, "target_tile_y") is not int targetY)
            return Array.Empty<EventCandidate>();
        // Recheck the bound chunk tile, not a new nearest tile from the same group.
        return ReachableDrops(snapshot, (_, x, y) => x == targetX && y == targetY,
            ReadOrdinalParameter(p, DropReviewHome)).Where(row =>
            row.Parameters.All(pair => ReadOrdinalParameter(p, pair.Name) == pair.Value)).ToArray();
    }

    // Reviewed pickups own the approach. Reprice the selected member of the group
    // on the compiler's exact snapshot, even if another member is closer.
    internal static int? ReviewedDropTicks(SnapshotEnvelope snapshot, int index, int x, int y, string id, string? home) =>
        ReachableDrops(snapshot, (_, tx, ty) => tx == x && ty == y, home)
            .FirstOrDefault(row => ReadOrdinalParameterInt(row.Parameters, "debris_index") == index &&
                row.QualifiedItemId == id)?.EstimatedTicks;

    private static Func<int, int, int>? DebrisDistances(SnapshotEnvelope snapshot)
    {
        if (PlanTileProjection.RouteOrigin(snapshot, Array.Empty<SmallModelPlanStep>(), "") is not { } origin ||
            PlanTileProjection.RouteGrid(snapshot) is not { } grid ||
            !grid.TryGetProperty("notable_tiles", out var tiles) || tiles.ValueKind != JsonValueKind.Array)
            return null;
        var width = ReadInt(grid, "width");
        var height = ReadInt(grid, "height");
        if (width <= 0 || height <= 0) return null;
        var excluded = RouteGridPathfinder.ReadUnsupportedActionTiles(snapshot);
        RouteGridPathfinder.AddCharacterObstacles(snapshot, width, height, excluded);
        foreach (var tile in tiles.EnumerateArray())
            if (!string.IsNullOrEmpty(ReadString(tile, "warp_target")))
                excluded.Add(RouteGridPathfinder.Key(ReadInt(tile, "tile_x"), ReadInt(tile, "tile_y")));
        var distances = RouteGridPathfinder.DistancesFrom(origin.X, origin.Y, width, height,
            RouteGridPathfinder.ReadBlockedTiles(grid), excluded);
        return (x, y) => distances.Length == width * height && RouteGridPathfinder.InBounds(x, y, width, height)
            ? distances[y * width + x] : -1;
    }

    private static IEnumerable<EventCandidate> ReachableDrops(SnapshotEnvelope snapshot,
        Func<JsonElement, int, int, bool> includeTile, string? home = null, bool beforeDeparture = false)
    {
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "debris")) ||
            ReadStateFieldValue(snapshot, "current_location", "debris") is not { ValueKind: JsonValueKind.Array } drops ||
            ReadStateFieldValue(snapshot, "player", "inventory_capacity") is not { ValueKind: JsonValueKind.Object } capacity ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } inventory)
            yield break;
        // The first hop uses the same on-path check, but not the last leg's
        // longer walk allowance or its direct-door binding.
        var directDoor = !beforeDeparture && !string.IsNullOrEmpty(home);
        // Test each chunk before choosing a representative, including on recompile.
        if (!string.IsNullOrEmpty(home))
        {
            if (DebrisDistances(snapshot) is not { } distance) yield break;
            var onWay = beforeDeparture
                ? ActionQueueCompiler.AdvancesHomeDeparture(snapshot, home, distance)
                : ActionQueueCompiler.AdvancesDirectHomeLeg(snapshot, home, distance);
            if (onWay is null) yield break;
            var matches = includeTile;
            var checkedTiles = new Dictionary<(int, int), bool>();
            includeTile = (item, x, y) =>
            {
                if (!matches(item, x, y) || distance(x, y) <= 0) return false;
                if (!checkedTiles.TryGetValue((x, y), out var direct))
                    checkedTiles[(x, y)] = direct = onWay(x, y);
                return direct;
            };
        }
        foreach (var row in ReadPickupDebris(snapshot, bindIndex: true, includeTile))
        {
            if (!row.Available || row.TileX is not int x || row.TileY is not int y ||
                ReadOrdinalParameterInt(row.Parameters, "debris_index") is not int index ||
                index < 0 || index >= drops.GetArrayLength()) continue;
            var debris = drops[index];
            if (ReadIntOptional(debris, "debris_index") != index || ReadInt(debris, "chunk_count") <= 0 ||
                ReadString(debris, "qualified_item_id") != row.QualifiedItemId || row.QualifiedItemId.Length == 0 ||
                ReadIntOptional(debris, "item_quality") is not >= 0 || ReadNullableBool(debris, "is_sinking") != false ||
                ReadString(debris, "pickup_executor_status") != "covered_by_current_location_debris_pickup" ||
                ReadString(debris, "item_projection_status") is not ("exact_item_registry_projection" or "exact_live_item"))
                continue;
            // Still price the entire walk and respect ActivePickupDebris.MaxTicks.
            if (directDoor ? row.EstimatedTicks > 3600
                : GameClockBudgetPolicy.TicksToGameMinutes(row.EstimatedTicks) > LocalTripMinutes) continue;
            // With no free slot, a same-ID variant is not proof of stack space.
            if (ReadInt(capacity, "empty_slots") <= 0)
            {
                var piles = new List<(int Slot, int Space, string Group)>();
                var stack = new PickupStack(ReadInt(debris, "item_quality"));
                if (stack.ExistingRoom(snapshot, row.QualifiedItemId, piles) is null ||
                    !piles.Any(pile => pile.Group.Length == 0)) continue;
            }
            var total = inventory.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object &&
                ReadString(item, "qualified_item_id") == row.QualifiedItemId).Sum(item => ReadInt(item, "stack"));
            row.Parameters = new[]
            {
                Parameter(DropReviewState, snapshot.StateHash), Parameter("target_location", row.LocationId),
                Parameter("target_tile_x", x.ToString()), Parameter("target_tile_y", y.ToString()),
                Parameter("qualified_item_id", row.QualifiedItemId),
                Parameter("inventory_item_total_before", total.ToString())
            }.Concat(row.Parameters).ToArray();
            if (directDoor)
                row.Parameters = [.. row.Parameters, Parameter(DropReviewHome, home!)];
            yield return row;
        }
    }
}
