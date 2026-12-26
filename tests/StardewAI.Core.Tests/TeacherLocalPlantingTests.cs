using static StardewAI.Core.Tests.TeacherLocalPlantingFixture;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class TeacherLocalPlantingTests
{
    [Theory]
    [InlineData("472")]
    [InlineData("475")]
    public void OnlyScopedTeacherCanContinueOneTileAndMustRecheckSupply(string seed)
    {
        var (snapshot, ledger) = Source("ordinary", seed);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        Assert.DoesNotContain("farm.maintain_crops", evaluator.DefaultAutonomousRuntimeOptionIds());
        Assert.Empty(Rows(snapshot, ledger, false));
        ledger.MaterialReservations = [new()
        {
            ReservationId = "next", Status = "active", QualifiedItemId = "(O)" + seed,
            NodeId = "player:1", SlotIndex = 2, Quantity = 1
        }];
        var rows = Rows(snapshot, ledger);
        Assert.Equal(2, rows.Length);
        var compiler = new DailyPlanCompiler();
        var plan = compiler.CompileWithJointCalendar(rows, snapshot.StateHash, 800, availableMinutes: 500, energyBudget: 100);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("plant_seed", step.Kind);
        Assert.Equal(2, step.EstimatedMinutes);
        Assert.Contains(step.Parameters, p => p.Name == "inventory_slot_index" && p.Value == "2");
        var queue = new ActionQueueCompiler();
        Assert.Equal("pending", queue.Compile(plan, snapshot, ledger).Status);
        ledger.MaterialReservations[0].Quantity = 2;
        Assert.Empty(Rows(snapshot, ledger));
        Assert.Contains(queue.Compile(plan, snapshot, ledger).Items.SelectMany(i => i.BlockingReasons),
            reason => reason == "local_planting_seed_supply_changed");
    }

    [Fact]
    public void PriorWorkRequiresFreshPlantingPosition()
    {
        var (snapshot, ledger) = Source("ordinary");
        var rows = Rows(snapshot, ledger);
        Assert.NotEmpty(rows);
        var work = DailyPlanJointCalendarTests.Work("water", 1, 2);
        work.Available = true;
        work.OptionId = "farm.maintain_crops";
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = snapshot.StateHash, UseJointCalendar = true, RankedEventCandidates = [.. rows, work],
            PrimaryCandidateIds = [work.CandidateId]
        }, snapshot, 800, 500, 100);
        Assert.Equal("water_crop", Assert.Single(plan.Steps).Kind);
        Assert.Contains(plan.CandidateAudit, a => a.Reasons.Contains("local_planting_recheck_after_prior_work"));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("mature_batch")]
    [InlineData("other_crop")]
    [InlineData("far")]
    [InlineData("diagonal")]
    [InlineData("dry")]
    [InlineData("no_soil")]
    [InlineData("occupied")]
    [InlineData("mixed")]
    [InlineData("last_day")]
    [InlineData("unknown_maturity")]
    [InlineData("no_time")]
    [InlineData("energy")]
    [InlineData("active_owner")]
    [InlineData("wrong_save")]
    [InlineData("menu")]
    [InlineData("crow")]
    [InlineData("stale_stack")]
    public void MissingProofOrOwnedWorkNeverAddsLocalPlanting(string scenario)
    {
        var (snapshot, ledger) = Source(scenario);
        Assert.Empty(Rows(snapshot, ledger));
    }

    private static PolicyEventCandidatePrediction[] Rows(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        bool teacher = true)
    {
        var options = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            snapshot, [], ledger, prepareLocalPlanting: teacher);
        return new EventCandidateRanker().Rank(new(), options, "grandpa.maximum_21")
            .Where(row => row.Kind == "plant_seed_tile").ToArray();
    }
}
