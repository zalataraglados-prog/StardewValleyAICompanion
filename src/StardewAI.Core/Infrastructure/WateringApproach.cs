using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// Planning evidence only. BuildAdjacentToolPath still owns the actual stand.
internal static class WateringApproach
{
    internal const string Tiles = "budget.watering_walk_tiles";
    private const string X = "budget.watering_end_x", Y = "budget.watering_end_y";

    internal static CropMaintenanceRouteEvaluation? Read(SmallModelPlanStep step) =>
        ReadIntParameter(step.Parameters, Tiles) is int tiles &&
        ReadIntParameter(step.Parameters, X) is int x && ReadIntParameter(step.Parameters, Y) is int y
            ? new(tiles, x, y) : null;

    internal static int Ticks(int tiles) => CropMaintenanceBudgetPolicy.WaterToolTicksPerTile +
        CropMaintenanceBudgetPolicy.MovementTicks(tiles);

    internal static bool CanFollowWatering(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> steps,
        SmallModelPlanStep fill)
    {
        var used = steps.Count(s => s.Kind is "water_crop" or "fill_pet_bowl");
        if (used == 0) return true;
        return ReadableStatus(ReadStateFieldStatus(snapshot, "player", "watering_can_state")) &&
            CropMaintenanceCapacityEvaluator.TryReadExactWateringCan(
                ReadStateFieldValue(snapshot, "player", "watering_can_state"), out var slot, out var left,
                out _, out var bottomless, out _) &&
            ReadIntParameter(fill.Parameters, "tool_slot_index") == slot &&
            ReadIntParameter(fill.Parameters, "expected_water_before") == left &&
            bool.TryParse(ReadParameter(fill.Parameters, "expected_watering_can_bottomless"), out var infinite) &&
            infinite == bottomless && (infinite || left > used);
    }

    internal static bool TryBudget(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> steps,
        SmallModelPlanStep step, int estimatedTicks)
    {
        if (!TryProject(snapshot, steps, steps.Count, step, out var route)) return false;
        if (route is not { } end) return true;
        step.EstimatedMinutes = GameClockBudgetPolicy.TicksToGameMinutes(
            System.Math.Max(estimatedTicks, Ticks(end.MovementTileCount)));
        step.Parameters = [..step.Parameters, Value(Tiles, end.MovementTileCount),
            Value(X, end.EndTileX), Value(Y, end.EndTileY)];
        return true;

        static SmallModelActionParameter Value(string key, int n) =>
            new() { Name = key, Value = n.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    }

    internal static bool Matches(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> steps, int index)
    {
        var step = steps[index];
        return Read(step) is { } quote && TryProject(snapshot, steps, index, step, out var route) &&
            route == quote && step.EstimatedMinutes >= GameClockBudgetPolicy.TicksToGameMinutes(Ticks(quote.MovementTileCount));
    }

    // Missing evidence or a possible refill leaves the original maintenance prefix
    // with its owner, but cannot certify a departure for a different objective.
    private static bool TryProject(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> steps,
        int count, SmallModelPlanStep step, out CropMaintenanceRouteEvaluation? route)
    {
        route = null;
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "watering_can_state")) ||
            !CropMaintenanceCapacityEvaluator.TryReadExactWateringCan(
                ReadStateFieldValue(snapshot, "player", "watering_can_state"), out _, out var left,
                out _, out var bottomless, out _) ||
            PlanTileProjection.RouteGrid(snapshot) is not { } grid ||
            ReadString(grid, "location_id") != step.TargetLocation ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_x")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_y"))) return true;
        if (step.TargetLocation != ReadStateFieldString(snapshot, "player", "location_id") ||
            step.TargetTileX is not int x || step.TargetTileY is not int y) return false;
        if (bottomless != true && left <= steps.Take(count).Count(s => s.Kind is "water_crop" or "fill_pet_bowl"))
            return true;
        if (PlanTileProjection.EndTile(snapshot, steps, count) is not { } origin)
            return count == 0 || steps[count - 1].Kind == "water_crop";
        route = CropMaintenanceCapacityEvaluator.WateringApproach(snapshot, grid, origin, x, y);
        return route.HasValue;
    }
}
