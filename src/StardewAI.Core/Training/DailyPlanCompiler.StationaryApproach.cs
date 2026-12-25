using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Some native actions own their walk. Keep their chosen stand and the
    // non-walking part of the producer's quote, not its original departure.
    private static bool RepriceEmbeddedApproach(SnapshotEnvelope snapshot, List<SmallModelPlanStep> accepted,
        PolicyEventCandidatePrediction row, SmallModelPlanStep[] next,
        CandidateOptionAvailabilityEvaluator.ProjectedStandRoutes routes, ref int minutes)
    {
        var step = next.FirstOrDefault(s => s.Kind != "select_safe_item_slot");
        if (step is null || step.Kind is "move_to_tile" or "traverse_connector" or
            "harvest_crop" or "collect_spawned_object" or "ship_inventory_item_to_bin") return true;
        var gridQuote = step.Kind is "harvest_tree_product" or "harvest_fruit_tree" or "harvest_bush" or "harvest_ginger";
        var directQuote = step.Kind is "rummage_garbage" or "pan_ore_spot" or "pet_interact" or "fill_pet_bowl";
        if (!gridQuote && !directQuote && step.Kind != "interact" &&
            !step.Parameters.Any(p => p.Name is "stand_tile_x" or "stand_tile_y" or "max_movement_tiles"))
            return true;

        if (PlanTileProjection.RouteOrigin(snapshot, accepted, row.LocationId) is not { } origin ||
            PlanTileProjection.PlayerTile(snapshot) is not { } start) return false;
        // A Manhattan quote is not a path proof, even when prior work stayed put.
        if (origin == start && !directQuote) return true;
        // Other protocols may include a second move or use a different clock.
        // Don't discount an opaque quote or let it restore a lost origin.
        if (!gridQuote && !directQuote)
            return step.Kind == "interact" && step.TargetTileX is int tx && step.TargetTileY is int ty &&
                PlanTileProjection.Adjacent(origin.X, origin.Y, tx, ty) &&
                !step.Parameters.Any(p => p.Name is "stand_tile_x" or "stand_tile_y" or "max_movement_tiles");

        int? Number(string key) => step.Parameters.Where(p => p.Name == key).ToArray() is [var p] &&
            int.TryParse(p.Value, out var value) ? value : null;
        if (Number("stand_tile_x") is not int x || Number("stand_tile_y") is not int y ||
            Number("max_movement_tiles") is not int cap || cap is < 1 or > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles ||
            step.EstimatedMinutes is not int old || PlanTileProjection.RouteGrid(snapshot) is null ||
            routes.Find(snapshot, origin, x, y, (x, y)) is not { } stand || stand.Distance > cap)
            return false;
        var quoted = directQuote ? System.Math.Abs(start.X - x) + System.Math.Abs(start.Y - y)
            : CandidateInt(row, "route_distance_tiles");
        if (quoted is not int distance || distance is < 0 or > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles)
            return false;
        var fixedTicks = (long)row.EstimatedTicks - distance * ConnectorRouteExecutionBudgetPolicy.WalkTicksPerTile;
        var total = fixedTicks + stand.Distance * ConnectorRouteExecutionBudgetPolicy.WalkTicksPerTile;
        if (fixedTicks <= 0 || total > int.MaxValue) return false;
        var revised = TicksToMinutes((int)total);
        minutes += revised - old;
        step.EstimatedMinutes = revised;
        return true;
    }

    // These producers can omit a walk when the snapshot already shows the
    // requested stand. That fact need not survive earlier work in the plan.
    private static bool RebindStationaryApproach(SnapshotEnvelope snapshot, List<SmallModelPlanStep> accepted,
        PolicyEventCandidatePrediction candidate, ref SmallModelPlanStep[] next)
    {
        if (next.Length == 0 || next[0].Kind == "move_to_tile") return true;
        var clear = next[0].Kind == "clear_obstacle";
        var deposit = next[0].Kind == "ship_inventory_item_to_bin";
        if (!clear && !deposit && candidate.Kind is not ("catch_fish" or "toggle_animal_door")) return true;

        if (PlanTileProjection.RouteOrigin(snapshot, accepted, candidate.LocationId) is not { } origin) return false;
        if (candidate.Kind == "catch_fish")
            return candidate.TileX == origin.X && candidate.TileY == origin.Y;

        var prefix = deposit ? "route_stand_tile_" : "stand_tile_";
        if (CandidateInt(candidate, prefix + "x") is not int x || CandidateInt(candidate, prefix + "y") is not int y)
            return false;
        if (!clear) return origin == (x, y);

        if (candidate.TileX is not int targetX || candidate.TileY is not int targetY ||
            !PlanTileProjection.Adjacent(x, y, targetX, targetY)) return false;
        if (origin == (x, y)) return true;
        if (CandidateInt(candidate, "route_distance_tiles") != 0 ||
            PlanTileProjection.PlayerTile(snapshot) != (x, y)) return false;

        var restored = ClearObstacleTileSteps(candidate, restoreApproach: true).ToArray();
        if (restored is not [{ Kind: "move_to_tile" } walk, { Kind: "clear_obstacle" }] ||
            walk.TargetTileX != x || walk.TargetTileY != y) return false;
        next = restored;
        return true;
    }
}
