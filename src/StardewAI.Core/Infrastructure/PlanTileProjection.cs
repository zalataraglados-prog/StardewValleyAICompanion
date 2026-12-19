using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;

namespace StardewAI.Core.Infrastructure;

internal static class PlanTileProjection
{
    internal static bool MovesOnMap(SmallModelPlanStep step, string location) =>
        step.Kind == "move_to_tile" && step.TargetTileX.HasValue && step.TargetTileY.HasValue &&
        (string.IsNullOrWhiteSpace(step.TargetLocation) ||
         string.Equals(step.TargetLocation, location, StringComparison.OrdinalIgnoreCase));

    internal static bool Adjacent(int? x, int? y, int targetX, int targetY) =>
        x.HasValue && y.HasValue && Math.Abs(x.Value - targetX) + Math.Abs(y.Value - targetY) == 1;

    // Only disprove a direct interaction. A candidate carrying its own approach
    // is validated from that approach, not from the previous errand's end tile.
    internal static bool DisplacesInteraction(
        IReadOnlyList<SmallModelPlanStep> accepted, SmallModelPlanStep[] next)
    {
        if (next is not [{ Kind: "interact", TargetTileX: int x, TargetTileY: int y } action, ..] ||
            string.IsNullOrWhiteSpace(action.TargetLocation) ||
            action.Parameters.Any(p => p.Name == "interaction_kind" && p.Value == "community_center_note"))
            return false;

        for (var i = accepted.Count - 1; i >= 0; i--)
        {
            var step = accepted[i];
            if (step.Kind == "traverse_connector")
                break;
            if (MovesOnMap(step, action.TargetLocation))
                return !Adjacent(step.TargetTileX, step.TargetTileY, x, y);
        }
        return false;
    }
}
