using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;
using Product = StardewAI.Core.Training.DailyPlanCompiler.Product;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    // Replay only the uninterrupted, accepted last-leg work. This is a target
    // filter, never credit for a pickup or permission to settle a connector.
    public static EventCandidate? HomewardWorkDrop(SnapshotEnvelope origin,
        IEnumerable<(ActionQueueItem Action, SnapshotEnvelope After)> accepted, string home)
        => ReviewWorkTrail(origin, accepted, home, departing: false);

    public static EventCandidate? BeforeHomeDepartureDrop(SnapshotEnvelope origin,
        IEnumerable<(ActionQueueItem Action, SnapshotEnvelope After)> accepted, string home)
        => ReviewWorkTrail(origin, accepted, home, departing: true);

    private static EventCandidate? ReviewWorkTrail(SnapshotEnvelope origin,
        IEnumerable<(ActionQueueItem Action, SnapshotEnvelope After)> accepted, string home, bool departing)
    {
        var map = ReadStateFieldString(origin, "player", "location_id");
        if (string.IsNullOrWhiteSpace(home) || map.Length == 0 ||
            string.IsNullOrWhiteSpace(origin.SaveId.Value) || string.IsNullOrWhiteSpace(origin.PlayerId.Value) ||
            ReadStateFieldIntOptional(origin, "time", "total_days") is not int day) return null;
        bool SameTrip(SnapshotEnvelope frame) =>
            frame.SaveId.Value == origin.SaveId.Value && frame.PlayerId.Value == origin.PlayerId.Value &&
            ReadableStatus(ReadStateFieldStatus(frame, "time", "total_days")) &&
            ReadableStatus(ReadStateFieldStatus(frame, "player", "location_id")) &&
            ReadStateFieldIntOptional(frame, "time", "total_days") == day &&
            ReadStateFieldString(frame, "player", "location_id") == map;
        if (!SameTrip(origin)) return null;

        var tiles = new Dictionary<Product, HashSet<(int, int)>>();
        var before = origin;
        var hasPickup = false;
        foreach (var (action, after) in accepted)
        {
            var p = action.NormalizedCommand.Parameters;
            if (!SameTrip(after) || before.GameTick >= after.GameTick || before.StateHash == after.StateHash ||
                ReadOrdinalParameter(p, "target_location") != map) return null;
            var products = WorkProducts(action);
            var costs = new Dictionary<Product, int>();
            var storage = action.OptionId is "executor.craft_storage_item" or "executor.place_storage";
            Product? picked = null;
            var x = ReadOrdinalParameterInt(p, "target_tile_x");
            var y = ReadOrdinalParameterInt(p, "target_tile_y");
            if (departing && (before == origin ? products.Count == 0 || x is null || y is null
                    : action.OptionId != "executor.pickup_debris"))
                return null;
            switch (action.OptionId)
            {
                case "executor.pickup_debris":
                    hasPickup = true;
                    var boundHome = ReadOrdinalParameter(p, DropReviewHome);
                    picked = new Product(ReadOrdinalParameter(p, "qualified_item_id"),
                        ReadOrdinalParameterInt(p, "item_quality") ?? -1);
                    if (x is null || y is null || boundHome.Length > 0 && (departing || boundHome != home) ||
                        !tiles.TryGetValue(picked.Value, out var prior) || !prior.Contains((x.Value, y.Value)) ||
                        !ReachableDrops(before, (_, col, line) => col == x && line == y, boundHome)
                            .Any(row => row.Parameters.All(pair => ReadOrdinalParameter(p, pair.Name) == pair.Value)))
                        return null;
                    break;
                case "executor.craft_storage_item":
                    if (!ReadReturnCraftCosts(before, p, costs)) return null;
                    break;
                case "executor.place_storage":
                    if (ReadOrdinalParameter(p, "storage_role") != "ordinary_material" ||
                        ReadOrdinalParameter(p, "native_storage_branch") != "native_object_placement_normal_chest")
                        return null;
                    break;
                default:
                    if (products.Count == 0 || x is null || y is null)
                    {
                        tiles.Clear();
                        before = after;
                        continue;
                    }
                    break;
            }

            foreach (var key in tiles.Keys.Union(products.Keys).ToArray())
            {
                var start = MeasureDrops(before, key, static (_, _) => false);
                var end = MeasureDrops(after, key, static (_, _) => false);
                if (start is null || end is null) return null;
                var made = products.GetValueOrDefault(key);
                var spent = costs.GetValueOrDefault(key);
                // With an empty neighbourhood the second counter is just the bag.
                var gained = end.NearbyWithInventory + spent - start.NearbyWithInventory;
                var growth = end.Total + spent - start.Total;
                if (gained < 0 || (made > 0 ? growth < made : growth != 0) ||
                    picked == key && gained == 0)
                    return null;

                // Crafting and placement can attract drops but cannot create them.
                // After accounting for the recipe, only shrinking piles may survive
                // at their original tiles, regardless of group index compaction.
                if (storage && end.UnitsByTile.Any(pair => pair.Value > start.UnitsByTile.GetValueOrDefault(pair.Key)))
                    return null;

                // Intersect on every step: an old index or a later reappearance
                // on a vacated tile cannot establish a continuous remainder.
                if (!tiles.TryGetValue(key, out var known)) tiles[key] = known = new();
                known.IntersectWith(end.Tiles);
                if (made > 0 && x is int col && y is int line)
                    foreach (var tile in end.Tiles)
                        if (!start.Tiles.Contains(tile) && NearWork(col, line, tile.Item1, tile.Item2))
                            known.Add(tile);
            }
            before = after;
        }

        foreach (var (product, remaining) in tiles)
        {
            if (MeasureDrops(origin, product, static (_, _) => false) is not { } original) return null;
            remaining.ExceptWith(original.Tiles);
        }
        bool Remaining(JsonElement item, int col, int line) =>
            tiles.TryGetValue(new(ReadString(item, "qualified_item_id"), ReadInt(item, "item_quality")), out var known)
                && known.Contains((col, line));

        EventCandidate? direct;
        if (departing)
        {
            // Before the first hop allow only a short, on-path pickup. No
            // long last-leg allowance and no trip back to an earlier pile.
            direct = ReachableDrops(before, Remaining, home, beforeDeparture: true)
                .OrderByDescending(row => row.Quantity).ThenByDescending(row => row.EstimatedTicks).FirstOrDefault();
            if (!hasPickup) return direct;
        }
        else
            direct = ReachableDrops(before, Remaining, home)
                .OrderBy(row => row.EstimatedTicks).ThenByDescending(row => row.Quantity).FirstOrDefault();

        if (direct is not null) return direct;
        var advances = departing ? ActionQueueCompiler.AdvancesHomeDeparture(before, home, null)
            : ActionQueueCompiler.AdvancesDirectHomeLeg(before, home);
        if (advances is null ||
            PlanTileProjection.PlayerTile(before) is not { } startTile ||
            ActionQueueCompiler.HomewardMinutes(before, map, startTile.X, startTile.Y, out _) is null)
            return null;

        // Attraction can end a walk short of the target. Only the ordinary local
        // pickup budget may cover a detour that still shortens the same home leg.
        return ReachableDrops(before, (item, x, y) => Remaining(item, x, y) && advances(x, y))
            .OrderByDescending(row => row.Quantity).ThenByDescending(row => row.EstimatedTicks).FirstOrDefault();
    }

    // The accepted personal recipe spends carried items; never treat a lower
    // inventory as a loss from the ground or infer consumption from a net change.
    private static bool ReadReturnCraftCosts(SnapshotEnvelope before, SmallModelActionParameter[] p,
        Dictionary<Product, int> costs)
    {
        if (ReadOrdinalParameter(p, "storage_role") != "ordinary_material" ||
            ReadOrdinalParameter(p, "crafting_source") != "native_personal_crafting_menu" ||
            ReadOrdinalParameter(p, "native_storage_branch") != "native_object_placement_normal_chest" ||
            !long.TryParse(before.PlayerId.Value, out var player) ||
            ReadStateFieldValue(before, "player", "inventory") is not { ValueKind: JsonValueKind.Array } bag)
            return false;
        try
        {
            using var doc = JsonDocument.Parse(ReadOrdinalParameter(p, "ingredient_rows_json"));
            foreach (var cost in ExactCraftingMaterialConsumptionReader.Read(doc.RootElement, false, player))
            {
                if (bag.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object &&
                        ReadIntOptional(i, "slot_index") == cost.SlotIndex).ToArray() is not [var item] ||
                    ReadString(item, "qualified_item_id") != cost.QualifiedItemId ||
                    ReadIntOptional(item, "quality") is not int quality || ReadInt(item, "stack") < cost.Quantity)
                    return false;
                var key = new Product(cost.QualifiedItemId, quality);
                costs[key] = checked(costs.GetValueOrDefault(key) + cost.Quantity);
            }
            return costs.Count > 0;
        }
        catch (Exception ex) when (ex is JsonException or OverflowException) { return false; }
    }
}
