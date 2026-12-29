using System.Collections.Generic;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal sealed partial class StoragePlacementLayoutProjection
{
    internal static bool PreservesWalk(SnapshotEnvelope snapshot, string location,
        int targetX, int targetY, int destinationX, int destinationY,
        (int X, int Y)? origin = null)
    {
        if (ReadStateFieldValue(snapshot, "locations", "collision_grid") is not
                { ValueKind: System.Text.Json.JsonValueKind.Object } grid ||
            ReadString(grid, "location_id") != location) return false;
        var width = ReadInt(grid, "width");
        var height = ReadInt(grid, "height");
        var start = origin is { } at ? new Tile(at.X, at.Y) : new Tile(ReadStateFieldInt(snapshot, "player", "tile_x", -1),
            ReadStateFieldInt(snapshot, "player", "tile_y", -1));
        var destination = new Tile(destinationX, destinationY);
        var blocked = new HashSet<Tile>();
        var access = new List<ProtectedAccessGroup>();
        if (!InBounds(start, width, height) || !InBounds(destination, width, height) ||
            !ReadCollisionFacts(grid, width, height, blocked, new HashSet<Tile>(), access) ||
            !ReadExistingStorageAccessGroups(snapshot, location, width, height, blocked, access)) return false;
        return Search(start, width, height, blocked, null).Distances.TryGetValue(destination, out var before) &&
            Search(start, width, height, blocked, new Tile(targetX, targetY)).Distances
                .TryGetValue(destination, out var after) && before == after;
    }

    private static SearchResult Search(
        Tile start,
        int width,
        int height,
        ISet<Tile> blocked,
        Tile? extraBlocked)
    {
        var distances = new Dictionary<Tile, int>();
        if (blocked.Contains(start) ||
            extraBlocked == start)
        {
            return new SearchResult(distances);
        }

        var queue = new Queue<Tile>();
        distances[start] = 0;
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in CardinalNeighbors(current))
            {
                if (!InBounds(next, width, height) ||
                    blocked.Contains(next) ||
                    extraBlocked == next ||
                    distances.ContainsKey(next))
                {
                    continue;
                }
                distances[next] = distances[current] + 1;
                queue.Enqueue(next);
            }
        }
        return new SearchResult(distances);
    }

    private static SearchResult SearchWithExtraBlocked(
        Tile start,
        int width,
        int height,
        ISet<Tile> blocked,
        ISet<Tile> extraBlocked)
    {
        var distances = new Dictionary<Tile, int>();
        if (blocked.Contains(start) || extraBlocked.Contains(start))
        {
            return new SearchResult(distances);
        }

        var queue = new Queue<Tile>();
        distances[start] = 0;
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in CardinalNeighbors(current))
            {
                if (!InBounds(next, width, height) || blocked.Contains(next) ||
                    extraBlocked.Contains(next) || distances.ContainsKey(next))
                {
                    continue;
                }
                distances[next] = distances[current] + 1;
                queue.Enqueue(next);
            }
        }
        return new SearchResult(distances);
    }

    private static IEnumerable<Tile> CardinalNeighbors(
        Tile tile)
    {
        yield return new Tile(tile.X + 1, tile.Y);
        yield return new Tile(tile.X - 1, tile.Y);
        yield return new Tile(tile.X, tile.Y + 1);
        yield return new Tile(tile.X, tile.Y - 1);
    }

    private static bool InBounds(
        Tile tile,
        int width,
        int height)
    {
        return tile.X >= 0 &&
            tile.Y >= 0 &&
            tile.X < width &&
            tile.Y < height;
    }

    private readonly record struct Tile(int X, int Y);

    private sealed class ProtectedAccessGroup
    {
        public ProtectedAccessGroup(
            Tile[] candidateStandTiles)
        {
            CandidateStandTiles = candidateStandTiles;
        }

        public Tile[] CandidateStandTiles { get; }

        public bool BaselineReachable { get; set; }
    }

    private sealed record SearchResult(
        Dictionary<Tile, int> Distances);
}
