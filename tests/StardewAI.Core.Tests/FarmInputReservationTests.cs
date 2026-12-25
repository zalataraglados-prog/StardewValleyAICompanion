using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class FarmInputReservationTests
{
    private const string Goal = "goal.skills.raise_skill_levels";
    private readonly ActionQueueCompiler compiler = new();
    private readonly ActionQueueDispatchReadinessService guard = new();
    private readonly MaterialReservationLedgerService service = new();

    private StrategyCommitmentLedger Hold(SnapshotEnvelope s, string id, int quantity,
        StrategyCommitmentLedger? current = null, int slot = 2)
    {
        var result = service.Upsert(current, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = current?.Revision ?? 0,
            ReservationId = current is null ? "first" : "second", GoalId = Goal, Purpose = "trade",
            SourceDecisionId = "other", NodeId = "player:1", SlotIndex = slot, Quantity = quantity, QualifiedItemId = "(O)" + id
        }, s.RealTimestamp);
        Assert.True(result.Accepted, string.Join(",", result.Errors));
        return result.Ledger!;
    }

    private static SmallModelPlanEnvelope Plan(SnapshotEnvelope s, StrategyCommitmentLedger? ledger, bool all = false)
    {
        var options = all ? GrandpaDirectionCatalog.Entries.Single(d => d.EffectiveGoalId == Goal).PermittedOptionIds
            : new[] { "farm.maintain_crops" };
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, options, false, ledger);
        var ranked = new EventCandidateRanker().Rank(new(), available, Goal);
        return new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal, maxCandidates: 2);
    }

    [Theory]
    [InlineData("472")]
    [InlineData("770")]
    public void LegacySeedSourceIsTheFirstPhysicalPacketUnlessTheSlotIsExplicit(string id)
    {
        var s = TeacherLocalPlantingFixture.FarmInput(id, 1, spare: true);
        var request = new SmallModelActionEnvelope
        {
            ModelOutputId = "plant", SourceModel = "test", GoalId = Goal, StateHash = s.StateHash,
            ExecutionMode = "training_singleplayer",
            Actor = new() { ActorId = "training_farmer.main", ActorType = "training_farmer", ControlSurface = "training_sandbox" },
            Actions = [new() { OptionId = "executor.plant_seed", ActionId = "first", Rationale = "plant",
                Parameters = [new() { Name = "target_tile_x", Value = "5" }, new() { Name = "target_tile_y", Value = "6" },
                    new() { Name = "seed_id", Value = id }] }]
        };
        var old = compiler.Compile(request, s);
        Assert.Equal("pending", old.Status);
        var first = Hold(s, id, 1);
        var last = Hold(s, id, 1, slot: 8);
        Assert.Equal("blocked", compiler.Compile(request, s, first).Status);
        Assert.Equal("pending", compiler.Compile(request, s, last).Status);
        Assert.False(guard.Evaluate(old, old.Items[0], first, s.StateHash, s).Ready);
        Assert.True(guard.Evaluate(old, old.Items[0], last, s.StateHash, s).Ready);
        request.Actions[0].Parameters = [.. request.Actions[0].Parameters, new() { Name = "slot_index", Value = "8" }];
        Assert.Equal("pending", compiler.Compile(request, s, first).Status);
        Assert.Equal("blocked", compiler.Compile(request, s, last).Status);
        var calibration = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["executor.plant_seed"], true, first);
        var seeds = Assert.Single(calibration.Options).EventCandidates.Where(c => c.Available).ToArray();
        Assert.NotEmpty(seeds);
        Assert.All(seeds, row => Assert.Equal(8, row.SlotIndex));
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var id in new[] { "472", "770", "368" })
        foreach (var all in new[] { false, true })
        {
            yield return [id, all, 1, 1, false, false];
            yield return [id, all, 2, 2, false, false];
            yield return [id, all, 2, 2, true, false];
            yield return [id, all, 1, 1, false, true];
            yield return [id, all, 2, 1, false, false];
            yield return [id, all, 3, 1, false, false];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void OrdinaryWorkRespectsFreeUnitsAcrossTiles(string id, bool all, int stack, int reserved, bool split, bool spare)
    {
        var s = TeacherLocalPlantingFixture.FarmInput(id, stack, spare);
        var plan = Plan(s, null, all);
        var original = compiler.Compile(plan, s);
        var kind = id == "368" ? "executor.apply_fertilizer" : "executor.plant_seed";
        var old = original.Items.Where(i => i.OptionId == kind).ToArray();
        Assert.Equal(spare && id == "368" ? 2 : Math.Min(stack, 2), old.Length);
        var first = old.First(i => i.NormalizedCommand.Parameters.Any(p => p.Name == "slot_index" && p.Value == "2"));
        Assert.Equal("pending", original.Status);
        var ledger = split ? Hold(s, id, 1, Hold(s, id, 1)) : Hold(s, id, reserved);
        var free = stack - reserved;
        Assert.Equal(free > 0, guard.Evaluate(original, first, ledger, s.StateHash, s).Ready);
        Assert.Equal(free >= old.Length, compiler.Compile(plan, s, ledger).Status == "pending");
        var revised = Plan(s, ledger, all);
        var next = compiler.Compile(revised, s, ledger).Items.Where(i => i.OptionId == kind).ToArray();
        Assert.Equal(spare ? 1 : Math.Min(2, free), next.Length);
        foreach (var item in next)
        {
            Assert.Equal("pending", item.Status);
            var args = item.NormalizedCommand.Parameters;
            Assert.Contains(args, p => p.Name == "slot_index" && p.Value == (spare ? "8" : "2"));
            Assert.Contains(args, p => p.Name == "qualified_item_id" && p.Value == "(O)" + id);
            if (id != "368")
                Assert.Contains(args, p => p.Name == "seed_stack_available" && p.Value == (spare ? 1 : stack).ToString());
        }
        if (free > 0)
        {
            var after = TeacherLocalPlantingFixture.FarmInput(id, stack - 1, afterFirst: true);
            var fresh = Hold(after, id, 1);
            Assert.Equal(free > 1, Plan(after, fresh, all).Steps.Any(step => step.Kind is "plant_seed" or "apply_fertilizer"));
            Assert.Equal(free > 1, guard.Evaluate(original, old[1], fresh, after.StateHash, after).Ready);
        }
        foreach (var claim in ledger.MaterialReservations.ToArray())
            ledger = service.Cancel(ledger, s, claim.ReservationId, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
            }, s.RealTimestamp).Ledger!;
        Assert.True(guard.Evaluate(original, first, ledger, s.StateHash, s).Ready);
        Assert.Equal("pending", compiler.Compile(plan, s, ledger).Status);
    }
}
