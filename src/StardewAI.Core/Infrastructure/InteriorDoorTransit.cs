using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// The live mover can use a plain interior door from the adjacent tile. It is
// still a collision for placement, standing and all non-movement actions.
internal static class InteriorDoorTransit
{
    internal static void AllowPassage(SnapshotEnvelope snapshot, JsonElement grid, HashSet<string> blocked)
    {
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        if (string.IsNullOrWhiteSpace(map) || ReadString(grid, "location_id") != map ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "collision_grid")) ||
            !grid.TryGetProperty("notable_tiles", out var tiles) || tiles.ValueKind != JsonValueKind.Array ||
            Rows("route_connectors", "connectors") is not { } connectors ||
            Rows("route_action_branch_coverage", "rows") is not { } actions) return;

        foreach (var door in connectors.EnumerateArray())
        {
            if (ReadString(door, "kind") != "interior_door" || ReadString(door, "action") != "Door" ||
                ReadBool(door, "open", true) || ReadBool(door, "resolved", true) ||
                !Empty(door, "target_location") ||
                ReadNullableInt(door, "tile_x") is not int x || ReadNullableInt(door, "tile_y") is not int y ||
                x < 0 || y < 0 || x >= ReadInt(grid, "width") || y >= ReadInt(grid, "height")) continue;

            bool Here(JsonElement row) => ReadNullableInt(row, "tile_x") == x && ReadNullableInt(row, "tile_y") == y;
            var key = RouteGridPathfinder.Key(x, y);
            if (!blocked.Contains(key) || connectors.EnumerateArray().Count(Here) != 1 ||
                tiles.EnumerateArray().Where(Here).Take(2).ToArray() is not [var tile] ||
                !ReadBool(tile, "interior_door") || !ReadBool(tile, "collision_blocked") ||
                !ReadBool(tile, "native_collision_blocked") || ReadBool(tile, "friendship_door", true) ||
                ReadBool(tile, "door", true) || ReadString(tile, "action") != "Door" ||
                !Empty(tile, "touch_action") || !Empty(tile, "warp_target") ||
                actions.EnumerateArray().Where(Here).Take(2).ToArray() is not [var action] ||
                ReadString(action, "source_property") != "Buildings.Action" ||
                ReadString(action, "branch") != "Door" || ReadString(action, "raw_action") != "Door" ||
                ReadBool(action, "route_training_blocked", true)) continue;
            blocked.Remove(key);
        }

        JsonElement? Rows(string field, string name) =>
            ReadableStatus(ReadStateFieldStatus(snapshot, "locations", field)) &&
            ReadStateFieldValue(snapshot, "locations", field) is { ValueKind: JsonValueKind.Object } source &&
            ReadString(source, "location_id") == map && source.TryGetProperty(name, out var list) &&
            list.ValueKind == JsonValueKind.Array ? list : null;
    }

    private static bool Empty(JsonElement row, string field) =>
        !row.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null ||
        value.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(value.GetString());
}
