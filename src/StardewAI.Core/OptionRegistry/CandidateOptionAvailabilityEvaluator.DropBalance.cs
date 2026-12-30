using System;
using System.Collections.Generic;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    private sealed record DropBalance(long Total, long NearbyWithInventory, Dictionary<(int, int), long> UnitsByTile)
    {
        public HashSet<(int, int)> Tiles { get; } = new(UnitsByTile.Keys);
    }

    // A walk can absorb an old stack while the work creates a new one. Count
    // the bag on both sides so neither absorption nor a new list index is a gain.
    // This only finds a pickup opportunity. No individual drop is credited here.
    private static DropBalance? MeasureDrops(SnapshotEnvelope snapshot, DailyPlanCompiler.Product key,
        Func<int, int, bool> nearby)
    {
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } inventory ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "debris")) ||
            ReadStateFieldValue(snapshot, "current_location", "debris") is not { ValueKind: JsonValueKind.Array } debris)
            return null;
        long held = 0, ground = 0, local = 0;
        var unitsByTile = new Dictionary<(int, int), long>();
        foreach (var item in inventory.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || ReadString(item, "qualified_item_id") != key.Item) continue;
            if (ReadIntOptional(item, "quality") is not int quality ||
                ReadIntOptional(item, "stack") is not (> 0 and var count)) return null;
            if (quality == key.Quality) held += count;
        }
        foreach (var row in debris.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || ReadString(row, "qualified_item_id") != key.Item) continue;
            if (ReadIntOptional(row, "item_quality") is not int quality) return null;
            if (quality != key.Quality) continue;
            if (!row.TryGetProperty("chunks", out var chunks) || chunks.ValueKind != JsonValueKind.Array ||
                chunks.GetArrayLength() == 0 || chunks.GetArrayLength() != ReadIntOptional(row, "chunk_count"))
                return null;
            var units = 1;
            if (ReadString(row, "debris_type") != "RESOURCE")
            {
                if (chunks.GetArrayLength() != 1 || !row.TryGetProperty("item", out var item) ||
                    item.ValueKind != JsonValueKind.Object || ReadIntOptional(item, "stack") is not (> 0 and var stack))
                    return null;
                units = stack;
            }
            foreach (var chunk in chunks.EnumerateArray())
            {
                if (chunk.ValueKind != JsonValueKind.Object ||
                    ReadIntOptional(chunk, "tile_x") is not int x || ReadIntOptional(chunk, "tile_y") is not int y)
                    return null;
                ground += units;
                if (nearby(x, y)) local += units;
                unitsByTile[(x, y)] = unitsByTile.GetValueOrDefault((x, y)) + units;
            }
        }
        return new(held + ground, held + local, unitsByTile);
    }
}
