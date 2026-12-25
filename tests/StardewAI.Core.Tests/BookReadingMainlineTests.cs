using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class BookReadingMainlineTests
{
    [Fact]
    public void SkillBookFlowsThroughNativeReadBookQueue()
    {
        var snapshot = Snapshot(StateJson(250));
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "skills.read_books" },
            true);
        var candidate = Assert.Single(availability.Options.Single().EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("read_inventory_book", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "expected_skill_experience_deltas_json" && parameter.Value.Contains("\"SkillId\":\"mining\"", StringComparison.Ordinal));

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var read = Assert.Single(queue.Items.Where(item => item.OptionId == "executor.read_book"));

        Assert.Empty(read.BlockingReasons);
        Assert.Contains(read.NormalizedCommand.Parameters, parameter => parameter.Name == "book_native_branch" && parameter.Value == "skill_book");
        Assert.Equal("read_book", Assert.Single(read.NormalizedCommand.Steps).StepType);
        var settle = Assert.Single(queue.Items.Where(item => item.OptionId == "executor.wait_ticks"));
        Assert.Empty(settle.BlockingReasons);
        Assert.Contains(settle.NormalizedCommand.Parameters, parameter => parameter.Name == "wait_ticks" && parameter.Value == "75");
    }

    [Fact]
    public void CompilerBlocksBookExperienceDrift()
    {
        var initial = Snapshot(StateJson(250));
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            initial,
            new[] { "skills.read_books" },
            true);
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability),
            initial.StateHash);
        var drifted = Snapshot(StateJson(251));
        plan.StateHash = drifted.StateHash;

        var queue = new ActionQueueCompiler().Compile(plan, drifted);
        var read = Assert.Single(queue.Items.Where(item => item.OptionId == "executor.read_book"));
        Assert.Contains(read.BlockingReasons, reason => reason.StartsWith("read_book_projection_drifted:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 1, false, 0, 1)]
    [InlineData(12, 1, false, 12, 1)]
    [InlineData(0, 2, false, 0, 2)]
    [InlineData(0, 2, false, 0, 1)]
    [InlineData(0, 1, true, 0, 1)]
    [InlineData(0, 1, true, 2, 1)]
    [InlineData(0, 1, false, 3, 1)]
    public void ReserveOnlyTheClaimedCopiesAndTheirPhysicalSlot(int slot, int stack, bool extra, int heldSlot, int quantity)
    {
        const string goal = "goal.skills.raise_skill_levels";
        var s = Books(slot, stack, extra);
        var service = new MaterialReservationLedgerService();
        var claim = service.Upsert(null, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held",
            SourceDecisionId = "trade", GoalId = goal, Purpose = "trade", NodeId = "player:123",
            SlotIndex = heldSlot, Quantity = quantity, QualifiedItemId = heldSlot == 3 ? "(O)390" : "(O)SkillBook_3"
        }, "2026-01-01T00:00:00Z");
        Assert.True(claim.Accepted, string.Join(",", claim.Errors));
        var ledger = claim.Ledger!;
        var compiler = new ActionQueueCompiler();
        var guard = new ActionQueueDispatchReadinessService();
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var release = service.Cancel(ledger, s, "held", new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
        }, "2026-01-01T00:01:00Z");
        Assert.True(release.Accepted);
        foreach (var options in new[] { new[] { "skills.read_books" },
            GrandpaDirectionCatalog.Entries.Single(d => d.EffectiveGoalId == goal).PermittedOptionIds })
        {
            SmallModelPlanEnvelope Plan(StrategyCommitmentLedger? current)
            {
                var available = evaluator.Evaluate(s, options, false, current);
                var ranked = new EventCandidateRanker().Rank(new(), available, goal);
                return new DailyPlanCompiler().Compile(ranked, s.StateHash, goal, maxCandidates: 2);
            }
            var oldPlan = Plan(null);
            var old = compiler.Compile(oldPlan, s);
            var reads = old.Items.Where(i => i.OptionId == "executor.read_book").ToArray();
            Assert.Equal(extra ? 2 : 1, reads.Length);
            var safe = heldSlot == 3 || heldSlot == slot && stack > quantity;
            foreach (var read in reads)
            {
                int source = int.Parse(read.NormalizedCommand.Parameters.Single(p => p.Name == "slot_index").Value);
                Assert.Equal(safe || source != heldSlot, guard.Evaluate(old, read, ledger, s.StateHash, s).Ready);
                Assert.True(guard.Evaluate(old, read, release.Ledger!, s.StateHash, s).Ready);
            }
            Assert.Equal(safe, compiler.Compile(oldPlan, s, ledger).Status == "pending");
            var allowed = Plan(ledger).Steps.Where(step => step.Kind == "read_book").ToArray();
            Assert.Equal(reads.Length - (safe ? 0 : 1), allowed.Length);
            if (!safe) Assert.All(allowed, step => Assert.DoesNotContain(step.Parameters,
                p => p.Name == "slot_index" && p.Value == heldSlot.ToString()));
            if (allowed.Length > 0) Assert.Equal("pending", compiler.Compile(Plan(ledger), s, ledger).Status);
            Assert.Equal("pending", compiler.Compile(Plan(release.Ledger), s, release.Ledger).Status);
        }
    }

    [Fact]
    public void RepeatedReadCannotUseTheSameBeforeStackTwice()
    {
        var s = Books(0, 2, false);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["skills.read_books"]);
        var ranked = new EventCandidateRanker().Rank(new(), available);
        var duplicate = System.Text.Json.JsonSerializer.Deserialize<StardewAI.Contracts.Training.PolicyEventCandidatePrediction>(
            System.Text.Json.JsonSerializer.Serialize(ranked.Single()))!;
        duplicate.CandidateId += ":another";
        var plan = new DailyPlanCompiler().Compile([ranked.Single(), duplicate], s.StateHash, maxCandidates: 2);
        Assert.Single(plan.Steps, step => step.Kind == "read_book");
    }
}
