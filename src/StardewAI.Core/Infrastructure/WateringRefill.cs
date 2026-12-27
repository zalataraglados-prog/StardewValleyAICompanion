using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class WateringRefill
{
    internal const string Sources = "watering_can_refill_tile_indices";
    internal const string Walk = "budget.watering_refill_walk_tiles";
    internal const string BeforeRefill = "watering_actions_before_refill";

    internal static bool HasSourcesProjection(SnapshotEnvelope snapshot) =>
        PlanTileProjection.RouteGrid(snapshot) is { } grid && grid.TryGetProperty(Sources, out _);

    // Both the initial quote and the live recheck price a plan step. The registry
    // publishes the water_crop_tile candidate, never this intermediate step.
    internal static SmallModelPlanStep CreateBudgetStep(string locationId, int x, int y) => new()
    {
        Kind = "water_crop", TargetLocation = locationId, TargetTileX = x, TargetTileY = y
    };

    // Queue tails still describe the original frame. Re-read the actual can and
    // location; never use a cheap direct swing to authorize a new refill trip.
    internal static bool FitsCurrentFrame(SnapshotEnvelope snapshot, ActionQueueItem item)
    {
        var command = item.NormalizedCommand;
        var parameters = command.Parameters;
        var refillQuoted = ReadIntParameter(parameters, Walk).HasValue;
        // Explicit tool requests have no daily quote; their owner and native
        // checks still apply, but there is no calendar admission to revalidate.
        if (!refillQuoted && ReadIntParameter(parameters, "budget.accepted_candidate_index") is null)
            return true;
        if (!ReadSupply(snapshot, out var left, out _) || !HasSourcesProjection(snapshot))
            return !refillQuoted || ReadParameter(parameters, "budget.watering_end_recheck") == "true";
        if (left > 0 && !refillQuoted) return true;
        if (ReadIntParameter(parameters, "target_tile_x") is not int x ||
            ReadIntParameter(parameters, "target_tile_y") is not int y ||
            command.Steps is not [{ StepType: "water_crop" } work]) return false;
        var step = CreateBudgetStep(ReadStateFieldString(snapshot, "player", "location_id"), x, y);
        step.Parameters = parameters.Where(p => p.Name == "max_movement_tiles").ToArray();
        if (!AdjacentWorkApproach.TryBudget(snapshot, [], step, 0) ||
            AdjacentWorkApproach.Read(step) is not { } current ||
            AdjacentWorkApproach.Ticks(step.Kind, current.MovementTileCount, current.RefillWalkTiles) > work.EstimatedTicks)
            return false;
        if (ReadIntParameter(parameters, "estimated_minutes") is int minutes && step.EstimatedMinutes > minutes)
            return false;
        return ReadIntParameter(parameters, "budget.watering_end_x") is not int ex ||
            current.End == (ex, ReadIntParameter(parameters, "budget.watering_end_y"));
    }

    internal static bool ReadSupply(SnapshotEnvelope snapshot, out int left, out int capacity)
    {
        left = capacity = 0;
        var can = ReadStateFieldValue(snapshot, "player", "watering_can_state");
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "watering_can_state")) ||
            !CropMaintenanceCapacityEvaluator.TryReadExactWateringCan(can, out _, out var water,
                out var maximum, out var bottomless, out _)) return false;
        left = bottomless == true || ReadBool(can!.Value, "farmer_has_watering_can_enchantment") == true
            ? int.MaxValue : water!.Value;
        capacity = maximum!.Value;
        return true;
    }

    internal static bool Due(int used, int left, int capacity) =>
        used >= left && (used - left) % capacity == 0;

    internal static bool RequiresQuote(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> steps, int index) =>
        steps[index].Kind == "water_crop" &&
        steps[index].SafetyConstraints.Contains("daily_plan_joint_calendar_checked") &&
        ReadSupply(snapshot, out var left, out var capacity) &&
        Due(steps.Take(index).Count(s => s.Kind is "water_crop" or "fill_pet_bowl"), left, capacity) &&
        HasSourcesProjection(snapshot);

    internal static bool TryRoute(SnapshotEnvelope snapshot, JsonElement grid, (int X, int Y) origin,
        int x, int y, int limit, out AdjacentRouteQuote? route)
    {
        route = null;
        var width = ReadInt(grid, "width");
        var height = ReadInt(grid, "height");
        if (!RouteGridPathfinder.InBounds(origin.X, origin.Y, width, height) ||
            !RouteGridPathfinder.InBounds(x, y, width, height)) return false;
        var blocked = RouteGridPathfinder.ReadBlockedTiles(grid);
        var excluded = RouteGridPathfinder.ReadUnsupportedActionTiles(snapshot);
        var distances = RouteGridPathfinder.DistancesFrom(origin.X, origin.Y, width, height, blocked, excluded);
        if (!grid.TryGetProperty(Sources, out var sources))
        {
            // Legacy maps: reserve a bound, not a fictitious pond or a known end.
            // A reachable stand is at most one radius away, two via the origin on return.
            var radius = distances.Max();
            if (radius < 0) return false;
            route = new(Math.Min(limit, 2 * radius), null, Math.Min(limit, radius));
            return true;
        }
        if (sources.ValueKind != JsonValueKind.Array) return false;
        var candidates = new List<int>();
        foreach (var tile in sources.EnumerateArray())
        {
            if (tile.ValueKind != JsonValueKind.Number || !tile.TryGetInt32(out var index) ||
                index < 0 || index >= distances.Length) return false;
            if (RouteGridPathfinder.Neighbors(index % width, index / width).Any(p =>
                RouteGridPathfinder.InBounds(p.X, p.Y, width, height) &&
                (uint)distances[p.Y * width + p.X] <= (uint)limit))
                candidates.Add(index);
        }
        // Native execution takes the first reachable source by Manhattan distance
        // (row-major ties), not the source with the cheapest total round trip.
        foreach (var index in candidates.OrderBy(i => Math.Abs(origin.X - i % width) +
                     Math.Abs(origin.Y - i / width)).ThenBy(i => i))
        {
            var outward = RouteGridPathfinder.AdjacentApproach(origin, index % width, index / width,
                width, height, blocked, excluded, limit);
            if (outward is null) continue;
            if (outward.Value.End is not { } stand) return false;
            var back = RouteGridPathfinder.AdjacentApproach(stand, x, y, width, height, blocked, excluded, limit);
            if (back is null) return false;
            route = back.Value with { RefillWalkTiles = outward.Value.MovementTileCount };
            return true;
        }
        return false;
    }
}
