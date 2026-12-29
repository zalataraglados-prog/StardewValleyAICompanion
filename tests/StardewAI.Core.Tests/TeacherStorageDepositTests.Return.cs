using StardewAI.Contracts.Strategy;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherStorageDepositTests
{
    [Theory]
    [InlineData("ready")]
    [InlineData("farther")]
    [InlineData("other-stand")]
    [InlineData("other-chest")]
    [InlineData("partial")]
    [InlineData("not-first")]
    [InlineData("blocked")]
    [InlineData("no-marker")]
    [InlineData("no-reserve")]
    [InlineData("late")]
    [InlineData("changed-source")]
    [InlineData("wrong-step")]
    [InlineData("wrong-item")]
    [InlineData("wrong-source")]
    [InlineData("withdrawal")]
    [InlineData("unpriced-walk")]
    [InlineData("different-day")]
    [InlineData("extra-job")]
    [InlineData("spare-space")]
    [InlineData("food")]
    [InlineData("protected")]
    [InlineData("locked")]
    public void HomeboundDepositOnlyReleasesAnEntireEligibleStack(string scenario)
    {
        var snapshot = Snapshot(scenario == "farther" ? "near_locked" : "");
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage" };
        var available = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            snapshot, [], ledger, prepareStorage: true);
        var row = Assert.Single(new EventCandidateRanker().Rank(new(), available)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available));
        row.Rank = 1;
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = snapshot.StateHash, GoalId = "goal.grandpa_max_score_year3",
            RankedEventCandidates = [row], MaxCandidates = 1, ExecutionMode = "training_singleplayer"
        }, snapshot, 900, 300, 100);
        // This isolated inventory fixture has no farmhouse. Supply the two
        // calendar stamps as inputs and vary them separately below.
        foreach (var step in plan.Steps)
            step.Parameters = [..step.Parameters,
                new() { Name = PlannedDayClose.ReserveParameter, Value = "40" },
                new() { Name = PlannedDayClose.DispatchParameter, Value = "1200" }];
        Assert.Equal(["move_to_tile", "transfer_material"], plan.Steps.Select(x => x.Kind));
        void Set(string name, string value) => row.Parameters.Single(p => p.Name == name).Value = value;
        var last = plan.Steps.Last();
        switch (scenario)
        {
            case "other-stand": plan.Steps[0].TargetTileY = 55; break;
            case "other-chest": Set("destination_node_id", "chest:Farm:8,5"); break;
            case "partial": Set("quantity", "1"); row.Quantity = 1; break;
            case "not-first": row.Rank = 2; break;
            case "blocked": row.Available = false; break;
            case "no-marker": Set("grandpa_storage_support", "explicit"); break;
            case "no-reserve": last.Parameters.Single(p => p.Name == PlannedDayClose.ReserveParameter).Value = "0"; break;
            case "late": last.Parameters = last.Parameters.Where(p => p.Name != PlannedDayClose.DispatchParameter).ToArray(); break;
            case "changed-source": last.Parameters.Single(p => p.Name == "source_slot_index").Value = "3"; break;
            case "wrong-step": last.TargetTileX = 9; break;
            case "wrong-item": Set("qualified_item_id", "(O)388"); break;
            case "wrong-source": Set("source_node_id", "player:2"); break;
            case "withdrawal": Set("source_node_id", "chest:Farm:4,5"); break;
            case "unpriced-walk": row.EstimatedTicks--; break;
            case "different-day": plan.StateHash = "old"; break;
            case "extra-job": plan.Steps = [..plan.Steps, last]; break;
            case "spare-space": case "protected": case "food": case "locked":
                snapshot = Snapshot(scenario == "spare-space" ? "space" : scenario);
                plan.StateHash = snapshot.StateHash;
                break;
        }

        Assert.Equal(scenario is "ready" or "farther", DailyPlanCompiler.IsHomeboundWork(snapshot, plan, row));
    }
}
