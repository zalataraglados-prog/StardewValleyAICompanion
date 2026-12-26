using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    private static bool TryBudgetCollection(SnapshotEnvelope snapshot, IReadOnlyList<SmallModelPlanStep> accepted,
        SmallModelPlanStep step, PolicyEventCandidatePrediction candidate,
        CandidateOptionAvailabilityEvaluator.ProjectedStandRoutes routes)
    {
        var harvest = step.Kind == "harvest_crop";
        if (PlanTileProjection.RouteOrigin(snapshot, accepted, step.TargetLocation) is not { } origin ||
            PlanTileProjection.RouteGrid(snapshot) is null)
            return accepted.Count == 0;

        // Older pickup requests bind the stand in the effect alone. Keep
        // that destination and never discount their undivided time quote.
        var fixedStand = !harvest && !candidate.Parameters.Any(p =>
            p.Name is "route_distance_tiles" or "stand_tile_x" or "stand_tile_y")
            ? ParseCoordinate(candidate.ExpectedEffect, "spawned_object_stand_tile=") : null;
        var effectLimit = ParseValue(candidate.ExpectedEffect, "max_movement_tiles=");
        var limit = CandidateInt(candidate, "max_movement_tiles");
        if (fixedStand.HasValue)
        {
            limit ??= ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles;
            if (!string.IsNullOrEmpty(effectLimit))
            {
                if (!int.TryParse(effectLimit, out var explicitLimit)) return false;
                limit = Math.Min(limit.Value, explicitLimit);
            }
        }

        // An unbound first harvest may still use native stand selection.
        // It must not supply an assumed endpoint to the following segment.
        if ((fixedStand?.X ?? CandidateInt(candidate, "stand_tile_x")) is not int x ||
            (fixedStand?.Y ?? CandidateInt(candidate, "stand_tile_y")) is not int y)
            return harvest && accepted.Count == 0;

        if (step.TargetTileX is not int targetX || step.TargetTileY is not int targetY ||
            !PlanTileProjection.Adjacent(x, y, targetX, targetY) ||
            limit is not int cap || cap is < 1 or > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles ||
            routes.Find(snapshot, origin, targetX, targetY, fixedStand) is not { } stand || stand.Distance > cap)
            return false;
        var ticks = CollectionApproachBudget.Ticks(stand.Distance, harvest);
        if (fixedStand.HasValue)
            ticks = Math.Max(candidate.EstimatedTicks, ticks);
        else
        {
            if (CandidateInt(candidate, "route_distance_tiles") is not int quoted ||
                quoted is < 0 or > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles)
                return false;
            var overhead = (long)candidate.EstimatedTicks - CollectionApproachBudget.Ticks(quoted, harvest);
            if (overhead < 0 || overhead + ticks > int.MaxValue) return false;
            ticks += (int)overhead;
        }

        // Keep the selected object, not necessarily the same side of it. The
        // native adjacent action accepts an explicit stand for either kind.
        if (!harvest && !fixedStand.HasValue)
        {
            var prefix = $"spawned_object_stand_tile={x},{y};";
            if (!candidate.ExpectedEffect.StartsWith(prefix, StringComparison.Ordinal) ||
                effectLimit != cap.ToString())
                return false;
            step.ExpectedEffects = [$"spawned_object_stand_tile={stand.X},{stand.Y};" +
                candidate.ExpectedEffect.Substring(prefix.Length)];
        }

        var parameters = step.Parameters.Where(p =>
            p.Name is not ("stand_tile_x" or "stand_tile_y" or "max_movement_tiles")).ToList();
        parameters.Add(Parameter("stand_tile_x", stand.X.ToString()));
        parameters.Add(Parameter("stand_tile_y", stand.Y.ToString()));
        parameters.Add(Parameter("max_movement_tiles", cap.ToString()));
        parameters.Add(Parameter(CollectionApproachBudget.Tiles, stand.Distance.ToString()));
        step.Parameters = parameters.ToArray();
        step.EstimatedMinutes = TicksToMinutes(ticks);
        return true;
    }
}
