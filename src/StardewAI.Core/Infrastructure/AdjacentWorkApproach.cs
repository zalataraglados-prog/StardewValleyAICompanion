using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// A reachable action can have a bounded cost without a unique next origin.
internal readonly record struct AdjacentRouteQuote(int MovementTileCount, (int X, int Y)? End, int? RefillWalkTiles = null);

// Planning evidence only. An explicit stand is binding only for actions
// whose native executor takes one, not for tool approach hints.
internal static class AdjacentWorkApproach
{
    private static int DirectOperationTicks(string kind) => kind switch
    {
        "place_crab_pot" => 60,
        "load_crab_pot_bait" => 45,
        "collect_crab_pot" => 30,
        "pet_interact" or "fill_pet_bowl" => 120,
        "pan_ore_spot" => 180,
        "rummage_garbage" => 45,
        _ => 0
    };

    internal static bool Applies(SmallModelPlanStep step) =>
        step.Kind is "water_crop" or "plant_seed" or "apply_fertilizer" || DirectOperationTicks(step.Kind) > 0 ||
        step.Kind == "till_soil" && step.SafetyConstraints.Contains("native_hoe_lifecycle_only");

    private static string Prefix(string kind) => kind switch
    {
        "water_crop" => "budget.watering_",
        "place_crab_pot" or "load_crab_pot_bait" or "collect_crab_pot" => "budget.crab_pot_",
        _ => DirectOperationTicks(kind) > 0 ? "budget.interaction_" : "budget.farm_"
    };
    internal static string Tiles(string kind) => Prefix(kind) + "walk_tiles";

    internal static bool RequiresRefresh(SnapshotEnvelope snapshot, SmallModelPlanStep step)
    {
        if (Read(step) is { End: null }) return true;
        if (step.Kind == "till_soil") return ReadParameter(step.Parameters, "buried_nut_source_key") is not null;
        if (step.Kind != "plant_seed") return false;
        var seed = ReadParameter(step.Parameters, "seed_id");
        return string.IsNullOrEmpty(seed) || MixedSeedOutcomes.IsMixed(seed) ||
            ReadStateFieldValue(snapshot, "farm", "crop_catalog") is { ValueKind: JsonValueKind.Array } catalog &&
            catalog.EnumerateArray().Any(row => row.ValueKind == JsonValueKind.Object &&
                ReadString(row, "seed_id") == seed && ReadBool(row, "is_raised") == true);
    }

    internal static AdjacentRouteQuote? Read(SmallModelPlanStep step)
    {
        if (ReadIntParameter(step.Parameters, Tiles(step.Kind)) is not int tiles) return null;
        var refill = step.Kind == "water_crop" ? ReadIntParameter(step.Parameters, WateringRefill.Walk) : null;
        var prefix = Prefix(step.Kind);
        if (ReadParameter(step.Parameters, prefix + "end_recheck") == "true")
            return step.Parameters.Any(p => p.Name == prefix + "end_x" || p.Name == prefix + "end_y")
                ? null : new(tiles, null, refill);
        return ReadIntParameter(step.Parameters, prefix + "end_x") is int x &&
            ReadIntParameter(step.Parameters, prefix + "end_y") is int y ? new(tiles, (x, y), refill) : null;
    }

    internal static int Ticks(string kind, int tiles, int? refillWalk = null)
    {
        if (kind == "water_crop" && refillWalk.HasValue)
            return CropMaintenanceBudgetPolicy.WateringTicks(2) +
                CropMaintenanceBudgetPolicy.MovementTicks(tiles + refillWalk.Value);
        var operation = DirectOperationTicks(kind);
        if (operation > 0) return operation + tiles * ConnectorRouteExecutionBudgetPolicy.WalkTicksPerTile;
        var swing = kind is "water_crop" or "till_soil"
            ? CropMaintenanceBudgetPolicy.WaterToolTicksPerTile : CropMaintenanceBudgetPolicy.PlantTicksPerTile;
        var native = swing + CropMaintenanceBudgetPolicy.MovementTicks(tiles);
        // Site preparation has its own, more conservative walking quote.
        return kind == "till_soil" ? System.Math.Max(native,
            60 + tiles * ConnectorRouteExecutionBudgetPolicy.WalkTicksPerTile) : native;
    }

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
        if (step.Parameters.Any(p => p.Name.StartsWith(Prefix(step.Kind), System.StringComparison.Ordinal)) ||
            !TryProject(snapshot, steps, steps.Count, step, out var route)) return false;
        if (route is not { } end) return true;
        if (DirectOperationTicks(step.Kind) > 0)
        {
            // The original price includes the straight-line distance from
            // the snapshot player to the specified stand. Replace only that leg.
            if (PlanTileProjection.PlayerTile(snapshot) is not { } player ||
                ReadIntParameter(step.Parameters, "stand_tile_x") is not int sx ||
                ReadIntParameter(step.Parameters, "stand_tile_y") is not int sy) return false;
            var direct = System.Math.Abs(player.X - sx) + System.Math.Abs(player.Y - sy);
            var extra = System.Math.Max(0, estimatedTicks - Ticks(step.Kind, direct));
            var cost = (long)extra + Ticks(step.Kind, end.MovementTileCount);
            if (cost > int.MaxValue) return false;
            estimatedTicks = (int)cost;
        }
        else if (step.Kind == "till_soil" && ReadIntParameter(step.Parameters, "route_distance_tiles") is int original &&
            original is >= 0 and <= ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles)
        {
            var overhead = (long)estimatedTicks - original * ConnectorRouteExecutionBudgetPolicy.WalkTicksPerTile;
            var revised = overhead + end.MovementTileCount * ConnectorRouteExecutionBudgetPolicy.WalkTicksPerTile;
            if (overhead < 60 || revised > int.MaxValue) return false;
            estimatedTicks = (int)revised;
        }
        step.EstimatedMinutes = GameClockBudgetPolicy.TicksToGameMinutes(
            System.Math.Max(estimatedTicks, Ticks(step.Kind, end.MovementTileCount, end.RefillWalkTiles)));
        var walk = Value(Tiles(step.Kind), end.MovementTileCount);
        step.Parameters = end.End is { } tile
            ? [..step.Parameters, walk, Value(Prefix(step.Kind) + "end_x", tile.X), Value(Prefix(step.Kind) + "end_y", tile.Y)]
            : [..step.Parameters, walk, new() { Name = Prefix(step.Kind) + "end_recheck", Value = "true" }];
        if (end.RefillWalkTiles is int refill)
            step.Parameters = [..step.Parameters, Value(WateringRefill.Walk, refill)];
        return true;

        static SmallModelActionParameter Value(string key, int n) =>
            new() { Name = key, Value = n.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    }

    internal static bool Matches(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> steps, int index)
    {
        var step = steps[index];
        return Read(step) is { } quote && (quote.End.HasValue || index == steps.Count - 1) &&
            TryProject(snapshot, steps, index, step, out var route) &&
            route == quote && step.EstimatedMinutes >= GameClockBudgetPolicy.TicksToGameMinutes(
                Ticks(step.Kind, quote.MovementTileCount, quote.RefillWalkTiles));
    }

    // Missing tool evidence leaves the maintenance prefix with its original owner.
    private static bool TryProject(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> steps,
        int count, SmallModelPlanStep step, out AdjacentRouteQuote? route)
    {
        route = null;
        var refill = false;
        if (step.Kind == "water_crop")
        {
            if (!WateringRefill.ReadSupply(snapshot, out var left, out var capacity)) return true;
            var used = steps.Take(count).Count(s => s.Kind is "water_crop" or "fill_pet_bowl");
            refill = WateringRefill.Due(used, left, capacity);
        }
        var direct = DirectOperationTicks(step.Kind) > 0;
        if (PlanTileProjection.RouteGrid(snapshot) is not { } grid ||
            ReadString(grid, "location_id") != step.TargetLocation ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_x")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_y"))) return !refill && !direct && (count == 0 || step.Kind == "water_crop");
        if (step.TargetLocation != ReadStateFieldString(snapshot, "player", "location_id") ||
            step.TargetTileX is not int x || step.TargetTileY is not int y) return false;
        if (PlanTileProjection.EndTile(snapshot, steps, count) is not { } origin)
            return !refill && !direct && (count == 0 || step.Kind == "water_crop" && steps[count - 1].Kind == "water_crop");
        // The hoe and watering can (including the bowl) choose their own
        // adjacent approach. A hint in their price is not a stand instruction.
        (int X, int Y)? requested = null;
        if (direct || step.Kind is "plant_seed" or "apply_fertilizer" &&
            step.Parameters.Any(p => p.Name is "stand_tile_x" or "stand_tile_y"))
        {
            if (ReadIntParameter(step.Parameters, "stand_tile_x") is not int sx ||
                ReadIntParameter(step.Parameters, "stand_tile_y") is not int sy ||
                !PlanTileProjection.Adjacent(sx, sy, x, y)) return false;
            if (step.Kind != "fill_pet_bowl") requested = (sx, sy);
        }
        var limit = ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles;
        if (step.Parameters.Any(p => p.Name == "max_movement_tiles"))
        {
            if (ReadIntParameter(step.Parameters, "max_movement_tiles") is not int cap || cap < 1 || cap > limit)
                return false;
            limit = cap;
        }
        if (refill)
            return WateringRefill.TryRoute(snapshot, grid, origin, x, y, limit, out route);
        route = CropMaintenanceCapacityEvaluator.AdjacentWorkRoute(snapshot, grid, origin, x, y, limit, requested);
        return route.HasValue;
    }
}
