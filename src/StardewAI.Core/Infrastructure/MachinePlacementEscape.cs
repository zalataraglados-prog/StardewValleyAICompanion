using System;
using System.Linq;
using System.Text.Json;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class MachinePlacementEscape
{
    internal const string BlockReason = "place_machine_would_seal_stand";

    // The approach can start on (or cross) the target. Only after reaching
    // the stand does the machine occupy that tile and remove an exit.
    internal static bool WouldSeal(JsonElement location, int targetX, int targetY,
        int standX, int standY, Func<int, int, bool> blocked)
    {
        if (!ReadBool(location, "placement_blocks_movement", true))
            return false;

        // Earlier snapshots identify tappers by their native tree targets.
        if (location.TryGetProperty("native_tapper_targets", out var trees) &&
            trees.ValueKind == JsonValueKind.Array && trees.EnumerateArray().Any(tree =>
                ReadInt(tree, "tile_x", -1) == targetX && ReadInt(tree, "tile_y", -1) == targetY))
            return false;

        bool Closed(int x, int y) => x == targetX && y == targetY || blocked(x, y);
        return Closed(standX, standY - 1) && Closed(standX, standY + 1) &&
            Closed(standX - 1, standY) && Closed(standX + 1, standY);
    }
}
