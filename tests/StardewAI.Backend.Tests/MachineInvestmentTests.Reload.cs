using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class MachineInvestmentTests
{
    private static SnapshotEnvelope CoffeeCycle(int clock, int beans, int? remaining, int harvested,
        int wheat = -1, bool reverse = false)
    {
        var s = Placed(clock, wheat, reverse, Math.Max(1, beans));
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var slots = player["inventory"]!["value"]!.AsArray();
        var machine = farm["machines"]!["value"]![0]!;
        if (remaining.HasValue)
        {
            machine["held_item"] = JsonSerializer.SerializeToNode(new { qualified_item_id = "(O)395", item_id = "395",
                stack = 1, quality = 0, sale_price = 150, maximum_stack_size = 999 });
            machine["held_item_sell_to_store_price"] = 150;
            machine["minutes_until_ready"] = remaining.Value;
            machine["ready_for_harvest"] = remaining.Value == 0;
            machine["loadable_inputs"] = new JsonArray();
        }
        if (beans == 0)
        {
            slots[4] = JsonSerializer.SerializeToNode(new { slot_index = 4, is_empty = true });
            machine["loadable_inputs"] = new JsonArray();
        }
        if (harvested > 0)
            slots[1] = JsonSerializer.SerializeToNode(new { slot_index = 1, item_id = "395", qualified_item_id = "(O)395",
                stack = harvested, quality = 0, maximum_stack_size = 999, is_empty = false });
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"] =
            new JsonArray(slots.Where(v => !v!["is_empty"]!.GetValue<bool>()).Select(v => v!.DeepClone()).ToArray());
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }

    private static void CheckReload(SnapshotEnvelope s, StrategyCommitmentLedger ledger,
        string option, bool expected, string goal = Goal)
    {
        var candidates = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), candidates, goal);
        if (!expected) { Assert.Empty(ranked); return; }
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, goal);
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.load_machine_input", item.OptionId);
        Assert.Equal("(O)433", item.NormalizedCommand.Parameters.Single(p => p.Name == "qualified_item_id").Value);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, s.StateHash, s).Ready);
    }

    [Theory, MemberData(nameof(InvestmentInputs))]
    public void ReopeningAfterFirstCollectionReconsidersTheRemainingInvestment(string option, int slot, string change)
    {
        var s = Placed(1500, -1, false);
        var repo = BindKeg(s);
        CheckReload(s, repo.Get(s), option, true);
        var processing = CoffeeCycle(1500, 25, 120, 0);
        var revision = repo.Get(processing).Revision;
        Assert.Equal(revision, repo.Get(processing).Revision);
        var ready = CoffeeCycle(1700, 25, 0, 0);
        CheckReload(ready, repo.Get(ready), option, false);
        var empty = CoffeeCycle(1700, 25, null, 1, slot, change == "reversed");
        repo = new FileStrategyCommitmentRepository(root.FullName);
        if (change == "reserved") Reserve(repo, empty, slot, 1);
        var ledger = repo.Get(empty);
        Assert.Equal(ledger.Revision, new FileStrategyCommitmentRepository(root.FullName).Get(empty).Revision);
        CheckReload(empty, ledger, option, true);
        CheckReload(empty, ledger, option, false, "goal.social.raise_friendships");
    }

    [Fact]
    public void DefaultMachineOptionsCollectThenReconsiderWithoutEnablingOrdinaryProcessing()
    {
        var autonomous = OptionCapabilityRegistrySource.All.Where(row => row.AutonomousCandidateEnabled &&
            row.OptionId.StartsWith("farm.") && row.OptionId.Contains("machine")).Select(row => row.OptionId).ToArray();
        var earn = GrandpaDirectionCatalog.Entries.Single(row => row.DirectionId == "earn_money").PermittedOptionIds;
        var s = Placed(1500, -1, false);
        var repo = BindKeg(s);
        repo.Get(s);
        repo.Get(CoffeeCycle(1500, 25, 120, 0));
        var ready = CoffeeCycle(1700, 25, 0, 0);
        var empty = CoffeeCycle(1700, 25, null, 1, 0);
        Verify(ready, autonomous, "executor.collect_machine_output");
        Verify(empty, earn, "executor.load_machine_input");
        Verify(empty, autonomous, "executor.load_machine_input");

        void Verify(SnapshotEnvelope frame, string[] options, string expected)
        {
            Assert.DoesNotContain("farm.process_machines", options);
            var ledger = repo.Get(frame);
            var available = new CandidateOptionAvailabilityEvaluator().Evaluate(frame, options, commitmentLedger: ledger);
            var ranked = new EventCandidateRanker().Rank(new(), available, Goal);
            var plan = new DailyPlanCompiler().Compile(ranked, frame.StateHash, Goal);
            var queue = new ActionQueueCompiler().Compile(plan, frame, ledger);
            Assert.Equal("pending", queue.Status);
            var action = Assert.Single(queue.Items.Where(i => i.OptionId == expected));
            Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, action, ledger, frame.StateHash, frame).Ready);
        }
    }

    [Fact]
    public void EachBatchRequiresAnotherVerifiedIdleStateWithoutRollingTheDeadline()
    {
        const string option = "farm.establish_supported_machine_capacity";
        var repo = BindKeg(Placed(1500, -1, false));
        for (var i = 0; i < 6; i++)
        {
            var clock = 1500 + i * 200;
            var beans = 30 - i * 5;
            var s = CoffeeCycle(clock, beans, null, i);
            repo = new FileStrategyCommitmentRepository(root.FullName);
            var ledger = repo.Get(s);
            var intent = Assert.Single(ledger.MachineSupportIntents);
            Assert.Equal(1600L, intent.InvestmentEndMinute);
            Assert.Equal(i * 75, intent.ProcessedInputValue);
            Assert.Equal(450, intent.GrossBenefit);
            CheckReload(s, ledger, option, true);
            var busy = CoffeeCycle(clock, beans - 5, 120, i);
            var processing = Assert.Single(repo.Get(busy).MachineSupportIntents);
            Assert.NotNull(processing.InvestmentReadyMinute);
            Assert.Equal(i * 75, processing.ProcessedInputValue);
            if (i == 5) break;
            var ready = CoffeeCycle(clock + 200, beans - 5, 0, i);
            var once = repo.Get(ready);
            var observed = Assert.Single(once.MachineSupportIntents);
            Assert.Equal(processing.Revision + 1, observed.Revision);
            Assert.Equal(processing.ProcessedInputValue, observed.ProcessedInputValue);
            Assert.Equal((long)i, Assert.Single(observed.InvestmentBatches!).OutputBefore);
            Assert.Equal(once.Revision, repo.Get(ready).Revision);
            CheckReload(ready, once, option, false);
        }
    }

    [Theory]
    [InlineData(25, 0, 1700, 0)]
    [InlineData(0, 1, 1700, 0)]
    [InlineData(25, 1, 1700, 1)]
    [InlineData(25, 1, 1800, 0)]
    public void EmptyMachineDoesNotProveReloadFeasibility(int beans, int harvested, int clock, int reserved)
    {
        var s = Placed(1500, -1, false);
        var repo = BindKeg(s);
        repo.Get(s);
        repo.Get(CoffeeCycle(1500, 25, 120, 0));
        repo.Get(CoffeeCycle(1700, 25, 0, 0));
        var idle = CoffeeCycle(clock, beans, null, harvested);
        if (reserved > 0) Reserve(repo, idle, 4, reserved);
        var ledger = repo.Get(idle);
        Assert.Equal(harvested * 75, Assert.Single(ledger.MachineSupportIntents).ProcessedInputValue);
        Assert.Equal(StrategyCommitmentStatuses.Cancelled, Assert.Single(ledger.MachineSupportIntents).Status);
        CheckReload(idle, ledger, "farm.load_supported_machine_input", false);
        CheckReload(idle, ledger, "farm.establish_supported_machine_capacity", false);
    }
}
