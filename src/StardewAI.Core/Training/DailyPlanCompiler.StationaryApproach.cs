using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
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
