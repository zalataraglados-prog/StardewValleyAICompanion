using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class MachineInvestmentTests
{
    private static SnapshotEnvelope Placed(int clock, int wheatSlot, bool reverse, int beans = 30, int days = 1)
    {
        var coffee = new MachineFamilyMainlineTests.MachineFamily("Keg", "(BC)12", "433", "(O)433", "395", "(O)395", 15, 150, 120);
        var wheat = new MachineFamilyMainlineTests.MachineFamily("Keg", "(BC)12", "262", "(O)262", "346", "(O)346", 25, 200, 1750);
        var state = JsonNode.Parse(MachineFamilyMainlineTests.MaterialGraphSnapshot(coffee))!;
        var farm = state["farm"]!;
        var machines = farm["machines"]!["value"]!.AsArray();
        machines.RemoveAt(0);
        machines[0]!["tile_x"] = 64;
        var loads = machines[0]!["loadable_inputs"]!.AsArray();
        loads[0]!["slot_index"] = 4;
        loads[0]!["stack"] = beans;
        loads[0]!["predicted_output"]!["required_count"] = 5;
        var slots = state["player"]!["inventory"]!["value"]!.AsArray();
        slots.Clear();
        for (var slot = 0; slot < 6; slot++)
            slots.Add(JsonSerializer.SerializeToNode(new { slot_index = slot, is_empty = true }));
        slots[4] = JsonSerializer.SerializeToNode(new { slot_index = 4, item_id = "433", qualified_item_id = "(O)433",
            stack = beans, quality = 0, is_empty = false, maximum_stack_size = 999 });
        if (wheatSlot >= 0)
        {
            var other = JsonNode.Parse(MachineFamilyMainlineTests.MaterialGraphSnapshot(wheat))!;
            var load = other["farm"]!["machines"]!["value"]![1]!["loadable_inputs"]![0]!.DeepClone();
            load["slot_index"] = wheatSlot;
            load["stack"] = 1;
            slots[wheatSlot] = JsonSerializer.SerializeToNode(new { slot_index = wheatSlot, item_id = "262",
                qualified_item_id = "(O)262", stack = 1, quality = 0, is_empty = false, maximum_stack_size = 999 });
            loads.Insert(reverse ? 0 : 1, load);
        }
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"] =
            new JsonArray(slots.Where(s => !s!["is_empty"]!.GetValue<bool>()).Select(s => s!.DeepClone()).ToArray());
        var source = NextMorning(clock, beans, days: days);
        state["time"] = JsonSerializer.SerializeToNode(source.State["time"]);
        farm["crops"] = JsonSerializer.SerializeToNode(source.State["farm"].GetProperty("crops"));
        var s = MachineFamilyMainlineTests.Snapshot(state.ToJsonString());
        s.PlayerId = source.PlayerId;
        s.SaveId = source.SaveId;
        s.InGameTime = new() { Status = "available", Value = clock };
        return s;
    }

    private FileStrategyCommitmentRepository BindKeg(SnapshotEnvelope s, SnapshotEnvelope? source = null)
    {
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        Assert.Equal(source is null ? 60 : 10, Profit(source ?? NextMorning(1450, 30), repo));
        var ledger = repo.Get(s);
        var intent = Assert.Single(ledger.MachineSupportIntents);
        var placed = repo.UpsertMachineSupport(s, new()
        {
            IntentId = intent.IntentId, ExpectedLedgerRevision = ledger.Revision, StateHash = s.StateHash,
            SourceDecisionId = "place-keg", Stage = MachineSupportIntentStages.PlacementBound, GoalId = Goal,
            QualifiedItemId = intent.QualifiedItemId, ItemId = intent.ItemId,
            TargetLocationId = "Farm", TargetTileX = 64, TargetTileY = 15
        });
        Assert.True(placed.Accepted, string.Join(",", placed.Errors));
        return new FileStrategyCommitmentRepository(root.FullName);
    }

    public static IEnumerable<object[]> InvestmentInputs =>
        from option in new[] { "farm.load_supported_machine_input", "farm.establish_supported_machine_capacity" }
        from slot in new[] { -1, 0, 5 }
        from change in slot < 0 ? new[] { "free" } : new[] { "free", "reversed", "reserved" }
        select new object[] { option, slot, change };

    [Theory, MemberData(nameof(InvestmentInputs))]
    public void BoundInvestmentRequiresAnAttainableFirstLoad(string option, int slot, string change)
    {
        var s = Placed(1500, slot, change == "reversed");
        var repo = BindKeg(s);
        if (change == "reserved") Reserve(repo, s, slot, 1);
        var ledger = repo.Get(s);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal);
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.load_machine_input", item.OptionId);
        var dispatch = new ActionQueueDispatchReadinessService();
        if (change == "reserved")
            Assert.Contains("dispatch_machine_input_state_unavailable",
                dispatch.Evaluate(queue, item, ledger, s.StateHash).BlockingReasons);
        Assert.True(dispatch.Evaluate(queue, item, ledger, s.StateHash, s).Ready);
        Assert.Equal("(O)433", item.NormalizedCommand.Parameters.Single(p => p.Name == "qualified_item_id").Value);
        Assert.Equal("75", item.NormalizedCommand.Parameters.Single(p => p.Name == "machine_support_current_input_net_benefit").Value);
    }

    public static IEnumerable<object[]> TwoDayInputs =>
        from option in new[] { "farm.load_supported_machine_input", "farm.establish_supported_machine_capacity" }
        from slot in new[] { 0, 5 }
        from reverse in new[] { false, true }
        from clock in new[] { 1920, 1930, 1940, 1950 }
        select new object[] { option, slot, reverse, clock };

    [Theory, MemberData(nameof(TwoDayInputs))]
    public void FirstLoadMustLeaveTimeForTheRestOfTheReturn(string option, int slot, bool reverse, int clock)
    {
        var source = NextMorning(clock == 1920 ? 1910 : 1920, 15, days: 2);
        AddLongRecipe(source, "262", reverse);
        var s = Placed(clock, slot, reverse, 15, 2);
        var ledger = BindKeg(s, source).Get(s);
        Assert.Equal(3200L, Assert.Single(ledger.MachineSupportIntents).InvestmentEndMinute);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal);
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, s.StateHash, s).Ready);
        Assert.Equal(clock == 1920 ? "(O)262" : "(O)433",
            item.NormalizedCommand.Parameters.Single(p => p.Name == "qualified_item_id").Value);
    }

    [Fact]
    public void MissingClockAfterBindingDoesNotFallBackToSingleBatchApproval()
    {
        var s = Placed(1500, 5, false);
        var repo = BindKeg(s);
        s.State.Remove("time");
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var ledger = repo.Get(s);
        Assert.Equal(StrategyCommitmentStatuses.Active, Assert.Single(ledger.MachineSupportIntents).Status);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
            ["farm.load_supported_machine_input"], commitmentLedger: ledger);
        Assert.Empty(new EventCandidateRanker().Rank(new(), options, Goal));
    }

    [Fact]
    public void BoundWindowCannotRollForwardOnTheNextMorning()
    {
        var s = Placed(1500, -1, false);
        var repo = BindKeg(s);
        var time = JsonSerializer.SerializeToNode(s.State["time"])!;
        time["total_days"]!["value"] = 1;
        time["time"]!["value"] = 600;
        s.State["time"] = JsonSerializer.SerializeToElement(time);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var expired = Assert.Single(repo.Get(s).MachineSupportIntents);
        Assert.Equal(StrategyCommitmentStatuses.Cancelled, expired.Status);
        Assert.Equal("machine_investment_window_expired", expired.CompletionReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewStockCanReplaceOriginalLoadsOnlyForIncrementalReturn(bool anotherKeg)
    {
        var s = Placed(1500, 5, false, beans: 5);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var machines = farm["machines"]!["value"]!.AsArray();
        var replacement = machines[0]!["loadable_inputs"]![1]!["predicted_output"]!;
        replacement["effective_minutes_until_ready"] = 500;
        replacement["sell_to_store_price"] = 475;
        replacement["sale_price"] = 475;
        replacement["item"]!["sale_price"] = 475;
        if (anotherKeg)
        {
            var other = machines[0]!.DeepClone();
            other["tile_x"] = 66;
            machines.Add(other);
        }
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var ledger = BindKeg(s).Get(s);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
            ["farm.load_supported_machine_input"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        if (anotherKeg) { Assert.Empty(ranked); return; }
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal);
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("(O)262", Assert.Single(queue.Items).NormalizedCommand.Parameters
            .Single(p => p.Name == "qualified_item_id").Value);
    }

    [Fact]
    public void RecompilingTheOldOrderCannotSpendTheLastReloadSlot()
    {
        var source = NextMorning(1910, 15, days: 2);
        AddLongRecipe(source, "262", false);
        var early = Placed(1920, 5, false, 15, 2);
        var repo = BindKeg(early, source);
        var ledger = repo.Get(early);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(early,
            ["farm.load_supported_machine_input"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        var late = Placed(1930, 5, false, 15, 2);
        var plan = new DailyPlanCompiler().Compile(ranked, late.StateHash, Goal);
        var queue = new ActionQueueCompiler().Compile(plan, late, repo.Get(late));
        Assert.Equal("blocked", queue.Status);
        Assert.Contains("machine_support_investment_requires_replan", queue.Items.SelectMany(i => i.BlockingReasons));
    }

    [Theory]
    [InlineData(120, StrategyCommitmentStatuses.Completed, "exact_target_machine_processing_observed")]
    [InlineData(1750, StrategyCommitmentStatuses.Cancelled, "machine_processing_exceeds_investment_window")]
    public void ObservedProcessingNeverExtendsTheInvestmentDeadline(int remaining, string status, string reason)
    {
        var s = Placed(1500, 5, false);
        var repo = BindKeg(s);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        farm["machines"]!["value"]![0]!["minutes_until_ready"] = remaining;
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var intent = Assert.Single(repo.Get(s).MachineSupportIntents);
        Assert.Equal(status, intent.Status);
        Assert.Equal(reason, intent.CompletionReason);
        Assert.Equal(1600L, intent.InvestmentEndMinute);
        Assert.Equal(intent.Revision, Assert.Single(repo.Get(s).MachineSupportIntents).Revision);
    }

    [Theory]
    [InlineData(1600, 30, 0)]
    [InlineData(1500, 29, 0)]
    [InlineData(1500, 30, 1)]
    public void NoViableFirstLoadRequiresAReplan(int clock, int beans, int held)
    {
        var s = Placed(clock, 5, false, beans, days: 2);
        var repo = BindKeg(s);
        if (held > 0) Reserve(repo, s, 4, held);
        var ledger = repo.Get(s);
        Assert.Equal(1600L, Assert.Single(ledger.MachineSupportIntents).InvestmentEndMinute);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
            ["farm.load_supported_machine_input", "farm.establish_supported_machine_capacity"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        Assert.Empty(ranked);
    }
}
