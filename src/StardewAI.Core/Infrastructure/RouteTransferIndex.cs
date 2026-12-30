using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// The graph knows map names. Only a current, complete static projection can
// disprove a transfer between a specific landing and the next connector.
internal sealed class RouteTransferIndex
{
    private static readonly SnapshotStateCache<RouteTransferIndex> Cache = new();
    private readonly SocialRouteDateEvidenceIndex? index;
    private readonly Dictionary<string, int[]?> regions = new(StringComparer.OrdinalIgnoreCase);

    private RouteTransferIndex(SnapshotEnvelope snapshot)
    {
        if (ReadStateFieldIntOptional(snapshot, "time", "total_days") is int day &&
            ReadableStatus(ReadStateFieldStatus(snapshot, "time", "total_days")) &&
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is int clock &&
            TryReadStrictStateFieldValue(snapshot, "locations", "social_route_date_evidence", out var date) &&
            date.ValueKind == JsonValueKind.Object && ReadIntOptional(date, "capture_time") == clock &&
            SocialRouteDateEvidenceIndex.TryCreate(date, day, out var parsed, out _))
            index = parsed;
    }

    internal static RouteTransferIndex? For(SnapshotEnvelope snapshot)
    {
        var result = Cache.GetValue(snapshot, static s => new RouteTransferIndex(s));
        return result.index is null ? null : result;
    }

    // Off-map warps carry no hours in the graph. Bind the date evidence to
    // this exact exit and landing, not every connection to the festival map.
    internal int? FestivalReopening(TransparentRouteEdge edge)
    {
        if (edge.Kind != "warp" || edge.TargetX is not int x || edge.TargetY is not int y ||
            index is null || !index.TryGetMap(edge.FromLocation, out var map) ||
            map.ActionGates.Where(g => ReadString(g, "kind") == "ordinary_warp_active_festival" &&
                ReadIntOptional(g, "tile_x") == edge.FromX && ReadIntOptional(g, "tile_y") == edge.FromY &&
                ReadString(g, "target_location") == edge.TargetLocation).Take(2).ToArray() is not [var gate] ||
            ReadIntOptional(gate, "target_x") != x || ReadIntOptional(gate, "target_y") != y ||
            !ReadBool(gate, "native_festival_gate_active") || ReadString(gate, "festival_location_id") != edge.TargetLocation ||
            !ReadBool(gate, "allowed_on_capture_date") || ReadNullableBool(gate, "ordinary_transit_allowed_now") != false ||
            ReadNullableBool(gate, "allowed_now") != false || ReadBool(gate, "time_unrestricted_on_capture_date") ||
            !string.IsNullOrWhiteSpace(ReadString(gate, "unresolved_reason")) ||
            ReadIntOptional(gate, "effective_open_time") is not int open ||
            ReadIntOptional(gate, "effective_close_time") is not int close || close <= open) return null;
        return open;
    }

    // Zero leaves the original, optimistic graph behaviour intact. The label
    // is local to this map and frame. Multiple entrances can share a label.
    internal int Arrival(TransparentRouteEdge edge)
    {
        if (!edge.UsesProjectedWalk || edge.TargetX is not int x || edge.TargetY is not int y ||
            index is null || !index.TryGetMap(edge.TargetLocation, out var map) ||
            x < 0 || x >= map.Width || y < 0 || y >= map.Height) return 0;
        lock (regions)
        {
            if (!regions.TryGetValue(map.LocationId, out var cells))
                regions[map.LocationId] = cells = map.PossibleTransferTiles();
            if (cells is null) return 0;
            var start = y * map.Width + x;
            if (cells[start] >= 0) return cells[start];
            var distances = RouteGridPathfinder.BuildDistanceField(x, y, map.Width, map.Height,
                static (_, _) => true, (col, row) => cells[row * map.Width + col] != 0);
            for (var i = 0; i < cells.Length; i++)
                if (distances[i] >= 0) cells[i] = start + 1;
            return start + 1;
        }
    }

    internal bool Allows(int region, TransparentRouteEdge exit)
    {
        if (region == 0 || !exit.UsesProjectedWalk || exit.FromX is not int x || exit.FromY is not int y ||
            index is null || !index.TryGetMap(exit.FromLocation, out var map)) return true;
        var stands = RouteConnectorStandTileResolver.ResolveCandidates(exit.Kind, x, y, map.Width, map.Height);
        lock (regions)
        {
            var cells = regions[map.LocationId]!;
            foreach (var stand in stands)
                if (cells[stand.Y * map.Width + stand.X] == region) return true;
            // An off-map warp has one exact in-map boundary stand. If it
            // is blocked, another parallel exit must prove its own approach.
            return stands.Length == 0;
        }
    }
}
