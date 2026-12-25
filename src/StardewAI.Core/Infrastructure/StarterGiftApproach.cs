using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal sealed record StarterGiftApproach(int X, int Y, int Distance)
{
    internal const int MovementLimit = 64;
    internal int Ticks => Distance * 60 + 180;

    internal static StarterGiftApproach? Select(JsonElement gift, SnapshotEnvelope snapshot)
    {
        if (!gift.TryGetProperty("stand_tiles", out var stands) || stands.ValueKind != JsonValueKind.Array)
            return null;
        var playerX = ReadStateFieldInt(snapshot, "player", "tile_x");
        var playerY = ReadStateFieldInt(snapshot, "player", "tile_y");
        var x = ReadInt(gift, "target_tile_x");
        var y = ReadInt(gift, "target_tile_y");
        var grid = ReadStateFieldValue(snapshot, "locations", "collision_grid");
        var width = 0;
        var height = 0;
        int[]? distances = null;
        if (grid is { ValueKind: JsonValueKind.Object } map)
        {
            width = ReadInt(map, "width");
            height = ReadInt(map, "height");
            var location = ReadString(map, "location_id");
            if (!RouteGridPathfinder.InBounds(x, y, width, height) ||
                !string.IsNullOrEmpty(location) && location != ReadString(gift, "location_id"))
                return null;
            var blocked = RouteGridPathfinder.ReadBlockedTiles(map);
            blocked.Add(RouteGridPathfinder.Key(x, y));
            var excluded = RouteGridPathfinder.ReadUnsupportedActionTiles(snapshot);
            RouteGridPathfinder.AddCharacterObstacles(snapshot, width, height, excluded);
            distances = RouteGridPathfinder.DistancesFrom(playerX, playerY, width, height, blocked, excluded);
        }

        // Old captures only projected the adjacent stands. A supplied grid always takes precedence.
        int Distance(int sx, int sy) => distances is null ? Math.Abs(sx - playerX) + Math.Abs(sy - playerY)
            : RouteGridPathfinder.InBounds(sx, sy, width, height) ? distances[sy * width + sx] : -1;
        return stands.EnumerateArray()
            .Where(row => row.ValueKind == JsonValueKind.Object && ReadBool(row, "available"))
            .Select(row => (X: ReadInt(row, "tile_x"), Y: ReadInt(row, "tile_y")))
            .Where(p => Math.Abs(x - p.X) + Math.Abs(y - p.Y) == 1)
            .Select(p => new StarterGiftApproach(p.X, p.Y, Distance(p.X, p.Y)))
            .Where(p => p.Distance is >= 0 and <= MovementLimit)
            .OrderBy(p => p.Distance).ThenBy(p => p.Y).ThenBy(p => p.X)
            .FirstOrDefault();
    }
}
