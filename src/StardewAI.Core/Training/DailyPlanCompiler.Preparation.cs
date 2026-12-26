using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Try the prefix against the *accepted* work, at its actual shared-route costs.
    // The caller must separately prove the benefit and that the route stays unchanged.
    private static bool PreservesPrimaryBatch(int currentTime, PolicyEventCandidatePrediction prefix,
        int minutes, IReadOnlyList<(PolicyEventCandidatePrediction Row, SmallModelPlanCandidateAudit Cost)> batch)
    {
        if (batch.Count == 0 || minutes <= 0 ||
            batch[^1].Cost.RemainingMinutesAfter is not int slack || minutes > slack ||
            prefix.EnergyCost < 0 || prefix.EnergyCost > 0 &&
            (batch[^1].Cost.RemainingEnergyAfter is not int energy || prefix.EnergyCost > energy))
            return false;

        var calendar = new JointCalendarBudget(currentTime);
        var materials = new MaterialReservations();
        var conflicts = new List<string>();
        bool Admit(PolicyEventCandidatePrediction row, int cost)
        {
            if (!row.Available || row.AllowedNow == false || row.AllowedToday == false ||
                row.TimelineStatus != "ready_now" || row.BlockReasons.Length != 0 ||
                row.ClosesAt.HasValue || cost <= 0 || calendar.BlockReason(row, cost, false) != null)
                return false;

            var use = MaterialReservations.Project(row);
            materials.Check(row.Kind, use, conflicts);
            if (conflicts.Count != 0) return false;
            materials.Accept(use);
            calendar.Accept(cost);
            return true;
        }

        return Admit(prefix, minutes) && batch.All(item => Admit(item.Row, item.Cost.CandidateMinutes));
    }
}
