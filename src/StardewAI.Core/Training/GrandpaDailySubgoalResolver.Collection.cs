using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Goals;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class GrandpaDailySubgoalResolver
{
    private static bool CollectionHasSlack(SnapshotEnvelope snapshot, PolicyEventCandidatePrediction[] bound)
    {
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "time", "total_days")) ||
            ReadStateFieldIntOptional(snapshot, "time", "total_days") is not int day || day < 0 ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "world_progress", "full_shipment_progress")) ||
            ReadStateFieldValue(snapshot, "world_progress", "full_shipment_progress")
                is not { ValueKind: JsonValueKind.Object } progress ||
            ReadNullableInt(progress, "missing_item_count") is not int missing || missing <= 0 ||
            ReadNullableInt(progress, "eligible_item_count") is not int eligible ||
            ReadNullableInt(progress, "shipped_eligible_item_count") is not int shipped ||
            shipped < 0 || eligible < missing || eligible - missing != shipped)
            return false;

        // Conservative pacing, not a one-item limit on the bin: leave one
        // future settlement opportunity per gap. Never defer a finishing batch.
        var laterDays = GrandpaEvaluationGoalDefinition.InitialEvaluationTotalDayExclusive - day - 1;
        return laterDays >= missing &&
            bound.Select(row => row.QualifiedItemId).Distinct(StringComparer.Ordinal).Count() < missing;
    }

    private bool HasLocalAlternative(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        string goal, PolicyEventCandidatePrediction[] ordinary, bool planDayClose, Strategy.StrategyCommitmentRead? currentRead)
    {
        // With no bound direction the live loop drops unrequested purchases.
        // Probe only the first accepted job, not a route, a wait or a bare quote.
        if (ordinary.Length == 0 || string.IsNullOrWhiteSpace(snapshot.StateHash) ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int clock ||
            DailyPlanResourceBudget.JointEnergyBudget(snapshot) is not int energy)
            return false;
        var rows = ordinary.Where(row => row.OptionId != "economy.buy_supplies" &&
            (!planDayClose || DailyPlanCompiler.HasWorkPurpose(row.OptionId, row.Kind,
                hasPrimary: false, isPrimary: false))).ToArray();
        if (rows.Length == 0) return false;
        var plan = dailyCompiler.CompileJointRequest(new DailyPlanCompileRequest
        {
            StateHash = snapshot.StateHash, GoalId = goal, MaxCandidates = 1, UseJointCalendar = true,
            RankedEventCandidates = rows, PlanDayClose = planDayClose, CompareOptionalLocalWork = planDayClose
        }, snapshot, clock, planDayClose ? PlannedDayClose.AvailableMinutes(clock, rows)
            : DailyPlanResourceBudget.AvailablePlanMinutes(clock, rows), energy, ledger, currentRead);
        if (plan.CandidateAudit.FirstOrDefault(a => a.Decision == "accepted") is not { } accepted ||
            rows.Where(r => r.CandidateId == accepted.CandidateId).ToArray() is not
                [{ Available: true, TimelineStatus: "ready_now", AllowedNow: not false, AllowedToday: not false,
                   BlockReasons.Length: 0, GateReasons.Length: 0 } row]) return false;

        // A local approach counts only when it is the verified first step of
        // an immediate event quest. A generic walk or an ordinary letter cannot defer shipping.
        var productive = plan.Steps.Any(step => step.Kind is "clear_obstacle" or "collect_spawned_object" or
            "harvest_crop" or "water_crop" or "plant_seed");
        var questMail = planDayClose && row.OptionId == "mail.process_letter" &&
            plan.Steps is [{ Kind: "move_to_tile" or "interact" }] &&
            DailyPlanCompiler.LocalQuestLetter(snapshot, rows, clock) == row;
        return (productive || questMail) && queueCompiler.Value.Compile(plan, snapshot, ledger).Status == "pending";
    }
}
