using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace StardewAI.Core.Infrastructure
{
    public sealed class TransparentRouteEdge
    {
        public TransparentRouteEdge(
            string kind,
            string fromLocation,
            string targetLocation,
            int? fromX,
            int? fromY,
            int? targetX,
            int? targetY)
        {
            Kind = kind;
            FromLocation = fromLocation;
            TargetLocation = targetLocation;
            FromX = fromX;
            FromY = fromY;
            TargetX = targetX;
            TargetY = targetY;
        }

        public string Kind { get; }

        internal bool UsesProjectedWalk =>
            Kind is "warp" or "locked_door_warp" or "action_warp" or "building_door";

        public string FromLocation { get; }

        public string TargetLocation { get; }

        public int? FromX { get; }

        public int? FromY { get; }

        public int? TargetX { get; }

        public int? TargetY { get; }

        internal bool? RequiresFriendship { get; set; }
        internal JsonElement Source { get; init; }

        public bool Matches(TransparentRouteEdge candidate) =>
            string.Equals(Kind, candidate.Kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(FromLocation, candidate.FromLocation, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(TargetLocation, candidate.TargetLocation, StringComparison.OrdinalIgnoreCase) &&
            FromX == candidate.FromX && FromY == candidate.FromY && TargetX == candidate.TargetX && TargetY == candidate.TargetY;
    }

    public sealed class TransparentRouteGraphResolver
    {
        private readonly IReadOnlyDictionary<string, TransparentRouteEdge[]> adjacency;

        private TransparentRouteGraphResolver(IReadOnlyDictionary<string, TransparentRouteEdge[]> adjacency)
        {
            this.adjacency = adjacency;
        }

        public static bool TryCreate(JsonElement graph, out TransparentRouteGraphResolver resolver) =>
            TryCreateFiltered(graph, null, out resolver);

        internal static bool TryCreateFiltered(
            JsonElement graph, Func<JsonElement, bool>? includeEdge, out TransparentRouteGraphResolver resolver)
        {
            resolver = new TransparentRouteGraphResolver(
                new Dictionary<string, TransparentRouteEdge[]>(StringComparer.OrdinalIgnoreCase));
            if (graph.ValueKind != JsonValueKind.Object ||
                !graph.TryGetProperty("edges", out var edgesElement) ||
                edgesElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var edges = edgesElement.EnumerateArray()
                .Where(edge => edge.ValueKind == JsonValueKind.Object && ReadBool(edge, "resolved") == true)
                .Where(edge => includeEdge is null || includeEdge(edge))
                .Select(edge => new TransparentRouteEdge(
                    ReadString(edge, "kind").ToLowerInvariant(),
                    ReadString(edge, "from_location"),
                    ReadString(edge, "target_location"),
                    ReadNullableInt(edge, "from_x"),
                    ReadNullableInt(edge, "from_y"),
                    ReadNullableInt(edge, "target_x"),
                    ReadNullableInt(edge, "target_y"))
                {
                    RequiresFriendship = ReadFriendshipGate(edge),
                    Source = edge
                })
                .Where(edge =>
                    !string.IsNullOrWhiteSpace(edge.Kind) &&
                    !string.IsNullOrWhiteSpace(edge.FromLocation) &&
                    !string.IsNullOrWhiteSpace(edge.TargetLocation) &&
                    edge.FromX.HasValue &&
                    edge.FromY.HasValue)
                .ToArray();
            var parsedAdjacency = edges
                .GroupBy(edge => edge.FromLocation, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group
                        .OrderBy(edge => edge.TargetLocation, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(edge => edge.Kind, StringComparer.Ordinal)
                        .ThenBy(edge => edge.FromY)
                        .ThenBy(edge => edge.FromX)
                        .ToArray(),
                    StringComparer.OrdinalIgnoreCase);
            resolver = new TransparentRouteGraphResolver(parsedAdjacency);
            return true;
        }

        public TransparentRouteEdge[][] FindShortestPathsByFirstEdge(
            string startLocation,
            string targetLocation) => FindShortestPathsByFirstEdge(startLocation, targetLocation, null);

        internal TransparentRouteEdge[][] FindShortestPathsByFirstEdge(
            string startLocation, string targetLocation, RouteTransferIndex? transfers)
        {
            if (string.IsNullOrWhiteSpace(startLocation) || string.IsNullOrWhiteSpace(targetLocation))
                return Array.Empty<TransparentRouteEdge[]>();
            if (string.Equals(startLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
                return new[] { Array.Empty<TransparentRouteEdge>() };
            if (!adjacency.TryGetValue(startLocation, out var firstEdges))
                return Array.Empty<TransparentRouteEdge[]>();

            var paths = new List<TransparentRouteEdge[]>();
            foreach (var firstEdge in firstEdges)
            {
                var tail = FindShortestTail(firstEdge, targetLocation, startLocation, transfers);
                if (tail is not null)
                    paths.Add(new[] { firstEdge }.Concat(tail).ToArray());
            }
            return paths.ToArray();
        }

        // An event may require a specific landing, not just being on the map.
        // The last edge can return to the origin via a different entrance.
        internal IEnumerable<TransparentRouteEdge[]> PathsToLanding(
            string start, string target, (int X, int Y) landing, RouteTransferIndex? transfers)
        {
            var entries = GetIncomingEdges(target)
                .Where(e => e.Kind == "warp" && e.TargetX == landing.X && e.TargetY == landing.Y &&
                    e.FromX.HasValue && e.FromY.HasValue && e.FromLocation != target)
                .GroupBy(e => e.FromLocation, StringComparer.OrdinalIgnoreCase);
            foreach (var group in entries)
            foreach (var prefix in FindShortestPathsByFirstEdge(start, group.Key, transfers))
            {
                if (prefix.Any(e => !e.UsesProjectedWalk || !e.TargetX.HasValue || !e.TargetY.HasValue)) continue;
                var region = prefix.Length == 0 ? 0 : transfers?.Arrival(prefix[^1]) ?? 0;
                foreach (var entry in group)
                    if (transfers?.Allows(region, entry) != false)
                        yield return [.. prefix, entry];
            }
        }

        public IReadOnlyList<TransparentRouteEdge> GetOutgoingEdges(
            string location) =>
            adjacency.TryGetValue(location, out var edges)
                ? edges
                : Array.Empty<TransparentRouteEdge>();

        internal IEnumerable<TransparentRouteEdge> GetIncomingEdges(string location) =>
            adjacency.Values.SelectMany(edges => edges).Where(edge =>
                string.Equals(edge.TargetLocation, location, StringComparison.OrdinalIgnoreCase));

        public bool ContainsEdge(TransparentRouteEdge candidate) =>
            adjacency.TryGetValue(candidate.FromLocation, out var edges) &&
            edges.Any(edge => edge.Matches(candidate));

        public bool HasTopologicalPath(
            string startLocation,
            string targetLocation)
        {
            if (string.IsNullOrWhiteSpace(startLocation) ||
                string.IsNullOrWhiteSpace(targetLocation))
            {
                return false;
            }
            if (string.Equals(
                    startLocation,
                    targetLocation,
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                startLocation
            };
            var queue = new Queue<string>();
            queue.Enqueue(startLocation);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var edge in GetOutgoingEdges(current))
                {
                    if (string.Equals(
                            edge.TargetLocation,
                            targetLocation,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    if (visited.Add(edge.TargetLocation))
                        queue.Enqueue(edge.TargetLocation);
                }
            }
            return false;
        }

        private TransparentRouteEdge[]? FindShortestTail(
            TransparentRouteEdge first, string targetLocation, string routeOrigin, RouteTransferIndex? transfers)
        {
            if (string.Equals(first.TargetLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
                return Array.Empty<TransparentRouteEdge>();

            // A previous visit to a different part of a map must not hide a
            // usable arrival. With no projection this reduces to map-only BFS.
            var visited = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<(string Location, int Region, TransparentRouteEdge[] Path)>();
            void Visit(TransparentRouteEdge entry, TransparentRouteEdge[] path)
            {
                var region = transfers?.Arrival(entry) ?? 0;
                if (!visited.TryGetValue(entry.TargetLocation, out var seen))
                    visited[entry.TargetLocation] = seen = new HashSet<int>();
                if (seen.Add(region)) queue.Enqueue((entry.TargetLocation, region, path));
            }

            Visit(first, Array.Empty<TransparentRouteEdge>());
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!adjacency.TryGetValue(current.Location, out var outgoing)) continue;
                foreach (var edge in outgoing)
                {
                    if (string.Equals(edge.TargetLocation, routeOrigin, StringComparison.OrdinalIgnoreCase) ||
                        transfers?.Allows(current.Region, edge) == false) continue;
                    var path = current.Path.Concat(new[] { edge }).ToArray();
                    if (string.Equals(edge.TargetLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
                        return path;
                    Visit(edge, path);
                }
            }
            return null;
        }

        private static bool? ReadFriendshipGate(JsonElement edge)
        {
            if (!edge.TryGetProperty("gate", out var gate) || gate.ValueKind != JsonValueKind.Object ||
                !gate.TryGetProperty("npc_name", out var npc))
                return null;
            var minimum = ReadNullableInt(gate, "min_friendship");
            if (minimum > 0 && !string.IsNullOrWhiteSpace(ReadString(gate, "npc_name")))
                return true;
            if (minimum == 0 && (npc.ValueKind == JsonValueKind.Null ||
                npc.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(npc.GetString())))
                return false;
            return null;
        }

        private static string ReadString(JsonElement source, string name)
        {
            return source.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
                ? property.GetString() ?? string.Empty
                : string.Empty;
        }

        private static int? ReadNullableInt(JsonElement source, string name)
        {
            return source.TryGetProperty(name, out var property) &&
                property.ValueKind == JsonValueKind.Number &&
                property.TryGetInt32(out var value)
                    ? value
                    : null;
        }

        private static bool? ReadBool(JsonElement source, string name)
        {
            if (!source.TryGetProperty(name, out var property) ||
                property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }
            return property.GetBoolean();
        }
    }
}
