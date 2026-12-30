using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Compare the same visit from each projected stand. An unrelated visit that
    // opens later cannot stand in for the journey that the pickup would delay.
    private static PolicyEventCandidatePrediction? PickupBeforeVisit(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, ISet<string> primary, PolicyEventCandidatePrediction visit,
        int free, int direct, StrategyCommitmentLedger? ledger, StrategyCommitmentRead? read,
        Func<PolicyEventCandidatePrediction, SmallModelPlanEnvelope> quote)
    {
        if (direct <= 0 || !Untimed(visit) || ledger is null || ledger.PreparedMaterialTransfer is not null ||
            DailyGreeting.Target(visit.OptionId, visit.Kind, visit.CandidateId,
                visit.Parameters.Select(p => (p.Name, p.Value))) is null ||
            MatchingToolTrip(snapshot, rows, visit)) return null;

        var capacity = new PickupCapacity();
        TeacherMaterialGaps? gaps = null;
        PolicyEventCandidatePrediction? best = null;
        long shortest = long.MaxValue;
        foreach (var row in OrderedCandidates(rows))
        {
            if (row.OptionId != "foraging.collect_spawned_objects" || row.Kind != "collect_spawned_object" ||
                row.LocationId != visit.LocationId || row.EnergyCost != 0 || !Discretionary(row) ||
                primary.Contains(row.CandidateId) || rows.Count(r => r.CandidateId == row.CandidateId) != 1 ||
                capacity.Project(snapshot, CandidateSteps(row, false).ToArray()) is not { } pickup ||
                pickup.RequiredSlots > free ||
                !(gaps ??= TeacherProductionTradeBudget.AcquisitionGaps(snapshot, ledger, read))
                    .Needs(pickup.Key.Id, pickup.Key.Quality) ||
                CandidateInt(row, "stand_tile_x") is not int x || CandidateInt(row, "stand_tile_y") is not int y ||
                CandidateInt(row, "route_distance_tiles") is not int tiles || tiles < 0 ||
                tiles > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles ||
                CandidateOptionAvailabilityEvaluator.CurrentRouteDistance(snapshot, x, y) != tiles) continue;

            // Only take work that advances toward the exit and costs no more
            // than the outbound leg. Rank breaks ties on total journey time.
            var pair = quote(row);
            if (pair.Steps is not [{ Kind: "collect_spawned_object", EstimatedMinutes: int work },
                    { Kind: "traverse_connector", EstimatedMinutes: int remaining }] ||
                remaining >= direct || work > direct ||
                pair.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is not [var first, var second] ||
                first.CandidateId != row.CandidateId || second.CandidateId != visit.CandidateId ||
                (long)work + remaining >= shortest) continue;
            best = row;
            shortest = (long)work + remaining;
        }
        return best;
    }
}
