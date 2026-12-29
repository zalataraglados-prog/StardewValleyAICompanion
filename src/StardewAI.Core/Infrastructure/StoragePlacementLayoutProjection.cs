using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal sealed partial class StoragePlacementLayoutProjection
{
    internal static RouteTileCoordinate? BoundaryApproach(string kind, int x, int y, int width, int height)
    {
        if (kind != "warp" || width <= 0 || height <= 0 ||
            !((x == -1 || x == width) && y >= 0 && y < height ||
              (y == -1 || y == height) && x >= 0 && x < width)) return null;
        return RouteConnectorStandTileResolver.ResolveCandidates(kind, x, y, width, height)
            is [var stand] ? stand : null;
    }

    private static IEnumerable<Tile> BoundaryApproaches(SnapshotEnvelope snapshot,
        string location, int width, int height)
    {
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_connectors")) ||
            ReadStateFieldValue(snapshot, "locations", "route_connectors") is not
                { ValueKind: JsonValueKind.Object } data || ReadString(data, "location_id") != location ||
            !data.TryGetProperty("connectors", out var rows) || rows.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !ReadBool(row, "resolved") ||
                ReadIntOptional(row, "tile_x") is not int x || ReadIntOptional(row, "tile_y") is not int y ||
                ReadString(row, "kind") is not { Length: > 0 } kind ||
                BoundaryApproach(kind, x, y, width, height) is not { } stand) continue;
            yield return new Tile(stand.X, stand.Y);
        }
    }

    public StoragePlacementLayoutResult SelectCurrentMapTile(
        SnapshotEnvelope snapshot,
        JsonElement placementLocation, int slot = -1, string? qualifiedItemId = null)
    {
        var reasons = new List<string>();
        var currentLocationId = ReadStateFieldString(
            snapshot,
            "player",
            "location_id");
        if (!string.Equals(
                ReadString(placementLocation, "location_id"),
                currentLocationId,
                StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add(
                "storage_placement_location_not_current");
        }
        if (!string.Equals(
                ReadString(
                    placementLocation,
                    "placement_probe_status"),
                "native_legal_tiles_available",
                StringComparison.Ordinal))
        {
            reasons.Add(
                "storage_placement_native_legal_tiles_unavailable");
        }

        var collisionGrid = ReadStateFieldValue(
            snapshot,
            "locations",
            "collision_grid");
        if (!collisionGrid.HasValue ||
            collisionGrid.Value.ValueKind != JsonValueKind.Object)
        {
            reasons.Add(
                "storage_placement_collision_grid_unavailable");
            return StoragePlacementLayoutResult.Blocked(reasons);
        }
        var grid = collisionGrid.Value;
        var width = ReadInt(grid, "width");
        var height = ReadInt(grid, "height");
        if (width <= 0 ||
            height <= 0 ||
            !string.Equals(
                ReadString(grid, "location_id"),
                currentLocationId,
                StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add(
                "storage_placement_collision_grid_identity_invalid");
            return StoragePlacementLayoutResult.Blocked(reasons);
        }

        var blocked = new HashSet<Tile>();
        var protectedTargets = new HashSet<Tile>();
        var protectedAccessGroups =
            new List<ProtectedAccessGroup>();
        if (!ReadCollisionFacts(
                grid,
                width,
                height,
                blocked,
                protectedTargets,
                protectedAccessGroups))
        {
            reasons.Add(
                "storage_placement_collision_grid_incomplete");
        }
        if (!ReadExistingStorageAccessGroups(
                snapshot,
                currentLocationId,
                width,
                height,
                blocked,
                protectedAccessGroups))
        {
            reasons.Add(
                "storage_placement_existing_access_projection_unavailable");
        }
        if (reasons.Count > 0)
        {
            return StoragePlacementLayoutResult.Blocked(reasons);
        }

        var start = new Tile(
            ReadStateFieldInt(snapshot, "player", "tile_x", -1),
            ReadStateFieldInt(snapshot, "player", "tile_y", -1));
        if (!InBounds(start, width, height) ||
            blocked.Contains(start))
        {
            reasons.Add(
                "storage_placement_player_start_not_walkable");
            return StoragePlacementLayoutResult.Blocked(reasons);
        }

        if (!ReadAdjacentRestrictions(snapshot, currentLocationId, start, slot, qualifiedItemId, protectedTargets))
            return StoragePlacementLayoutResult.Blocked(new[] { "storage_placement_adjacent_probe_invalid" });

        var baseline = Search(
            start,
            width,
            height,
            blocked,
            extraBlocked: null);
        if (baseline.Distances.Count == 0)
        {
            reasons.Add(
                "storage_placement_reachable_domain_unavailable");
            return StoragePlacementLayoutResult.Blocked(reasons);
        }
        foreach (var group in protectedAccessGroups)
        {
            group.BaselineReachable =
                group.CandidateStandTiles.Any(
                    baseline.Distances.ContainsKey);
        }

        var legalTiles = ReadLegalTiles(
                placementLocation,
                width,
                height)
            .Where(tile =>
                baseline.Distances.ContainsKey(tile))
            .Where(tile =>
                !protectedTargets.Contains(tile))
            .OrderBy(tile =>
                baseline.Distances[tile])
            .ThenBy(tile => tile.Y)
            .ThenBy(tile => tile.X)
            .ToArray();
        if (legalTiles.Length == 0)
        {
            reasons.Add(
                "storage_placement_no_reachable_unprotected_native_tile");
            return StoragePlacementLayoutResult.Blocked(reasons);
        }

        var exits = BoundaryApproaches(snapshot, currentLocationId, width, height)
            .Where(baseline.Distances.ContainsKey).Distinct().ToArray();
        StoragePlacementLayoutResult? fallback = null;
        foreach (var target in legalTiles)
        {
            // The stand is one tile before the target. Compare at most one
            // additional step, keeping the nearest safe layout as a fallback.
            if (fallback is not null && baseline.Distances[target] - 1 > fallback.RouteDistanceTiles + 1)
                break;
            var after = Search(
                start,
                width,
                height,
                blocked,
                target);
            if (after.Distances.Count !=
                baseline.Distances.Count - 1)
            {
                continue;
            }
            if (protectedAccessGroups.Any(group =>
                    group.BaselineReachable &&
                    !group.CandidateStandTiles.Any(
                        after.Distances.ContainsKey)))
            {
                continue;
            }

            var stands = CardinalNeighbors(target)
                .Where(after.Distances.ContainsKey)
                .OrderBy(tile => after.Distances[tile])
                .ThenBy(tile => tile.Y)
                .ThenBy(tile => tile.X)
                .ToArray();
            if (stands.Length == 0)
            {
                continue;
            }
            var stand = stands[0];

            var layout = new StoragePlacementLayoutResult
            {
                Status = "available",
                TargetTileX = target.X,
                TargetTileY = target.Y,
                StandTileX = stand.X,
                StandTileY = stand.Y,
                RouteDistanceTiles = after.Distances[stand],
                BaselineReachableTileCount =
                    baseline.Distances.Count,
                ReachableTileCountAfterPlacement =
                    after.Distances.Count,
                ProtectedAccessGroupCount =
                    protectedAccessGroups.Count,
                ProjectionBasis =
                    "native_legal_range+collision_grid_virtual_occupancy_bfs+protected_endpoint_and_storage_access",
                BlockingReasons = Array.Empty<string>()
            };
            // Connectivity alone can hide a long detour through a narrow passage.
            if (exits.All(exit => after.Distances.TryGetValue(exit, out var length) &&
                    length == baseline.Distances[exit]))
                return layout;
            fallback ??= layout;
        }
        if (fallback is not null) return fallback;

        reasons.Add(
            "storage_placement_all_native_tiles_disconnect_routes_or_access");
        return StoragePlacementLayoutResult.Blocked(
            reasons,
            baseline.Distances.Count,
            protectedAccessGroups.Count);
    }
}
