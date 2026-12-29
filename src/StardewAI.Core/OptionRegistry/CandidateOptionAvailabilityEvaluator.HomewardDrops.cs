using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    // Selection only. An accepted pickup can finish on the first attracted chunk.
    // Neither a net increase nor a projected pile is a receipt for another pickup.
    public static EventCandidate? HomewardDropRemainder(SnapshotEnvelope origin, SnapshotEnvelope produced,
        ActionQueueItem work, SnapshotEnvelope before, ActionQueueItem pickup, SnapshotEnvelope after, string home)
    {
        var source = work.NormalizedCommand.Parameters;
        var map = ReadOrdinalParameter(source, "target_location");
        var p = pickup.NormalizedCommand.Parameters;
        if (pickup.OptionId != "executor.pickup_debris" || map.Length == 0 ||
            ReadOrdinalParameterInt(source, "target_tile_x") is not int x ||
            ReadOrdinalParameterInt(source, "target_tile_y") is not int y ||
            ReadOrdinalParameterInt(p, "target_tile_x") is not int previousX ||
            ReadOrdinalParameterInt(p, "target_tile_y") is not int previousY ||
            !NearWork(x, y, previousX, previousY) ||
            ReadStateFieldIntOptional(produced, "time", "total_days") is not int day ||
            origin.GameTick > produced.GameTick || produced.GameTick > before.GameTick || before.GameTick >= after.GameTick ||
            before.StateHash == after.StateHash ||
            new[] { origin, produced, before, after }.Any(frame =>
                frame.SaveId.Value != after.SaveId.Value || frame.PlayerId.Value != after.PlayerId.Value ||
                !ReadableStatus(ReadStateFieldStatus(frame, "time", "total_days")) ||
                !ReadableStatus(ReadStateFieldStatus(frame, "player", "location_id")) ||
                ReadStateFieldString(frame, "player", "location_id") != map ||
                ReadStateFieldIntOptional(frame, "time", "total_days") != day) ||
            ActionQueueCompiler.AdvancesDirectHomeLeg(after, home) is not { } advances)
            return null;

        // Recheck the old index only on its own frame. The live list compacts when
        // groups disappear, so the new choice must bind a fresh group and tile.
        var products = WorkProducts(work);
        var picked = new DailyPlanCompiler.Product(ReadOrdinalParameter(p, "qualified_item_id"),
            ReadOrdinalParameterInt(p, "item_quality") ?? -1);
        if (!products.ContainsKey(picked) || !ReachableDrops(before, (_, col, line) =>
                col == previousX && line == previousY).Any(row =>
                    row.Parameters.All(pair => ReadOrdinalParameter(p, pair.Name) == pair.Value)))
            return null;

        // Keep the producer's original footprint. Under conservation each accepted
        // review must strictly shrink the remaining units, even if the walk stops early.
        var remaining = new Dictionary<DailyPlanCompiler.Product, HashSet<(int, int)>>();
        foreach (var key in products.Keys)
        {
            var old = MeasureDrops(origin, key, static (_, _) => false);
            var start = MeasureDrops(before, key, static (_, _) => false);
            var initial = produced.StateHash == before.StateHash ? start : MeasureDrops(produced, key, static (_, _) => false);
            var end = MeasureDrops(after, key, static (_, _) => false);
            if (old is null || initial is null || start is null || end is null ||
                initial.Total != start.Total || start.Total != end.Total ||
                initial.NearbyWithInventory > start.NearbyWithInventory || start.NearbyWithInventory > end.NearbyWithInventory)
                return null;
            // Several adjacent jobs may scatter the same product. Do not target
            // any pile already present when the uninterrupted work began.
            if (initial.Total <= old.Total) start.Tiles.Clear();
            start.Tiles.IntersectWith(initial.Tiles);
            start.Tiles.ExceptWith(old.Tiles);
            if (key == picked && (start.NearbyWithInventory == end.NearbyWithInventory ||
                !start.Tiles.Contains((previousX, previousY)))) return null;
            remaining[key] = start.Tiles;
        }

        // Prefer a walk through a pile to its outer edge. Reprice the return on
        // the actual stopping tile next time, never on the predicted destination.
        // ReadPickupDebris selects one reachable tile per group. A closer
        // sideways chunk must not conceal another on the way home.
        return ReachableDrops(after, (item, col, line) => NearWork(x, y, col, line) &&
                remaining.TryGetValue(new(ReadString(item, "qualified_item_id"), ReadInt(item, "item_quality")), out var tiles) &&
                tiles.Contains((col, line)) && advances(col, line))
            .OrderByDescending(row => row.Quantity).ThenByDescending(row => row.EstimatedTicks)
            .FirstOrDefault();
    }
}
