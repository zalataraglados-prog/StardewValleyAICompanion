using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class MachineInvestmentTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(5, true)]
    public void OrdinaryMachineInputRespectsStockAfterSupportCompletion(int slot, bool reverse)
    {
        var s = Placed(1500, -1, false);
        var repo = BindKeg(s);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        farm["machines"]!["value"]![0]!["minutes_until_ready"] = 120;
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        Assert.Equal(StrategyCommitmentStatuses.Completed, Assert.Single(repo.Get(s).MachineSupportIntents).Status);

        var idle = CoffeeCycle(1700, 25, null, 1, slot, reverse);
        var initial = repo.Get(idle);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var ranker = new EventCandidateRanker();
        var planner = new DailyPlanCompiler();
        var compiler = new ActionQueueCompiler();
        var before = evaluator.Evaluate(idle, ["farm.process_machines"], commitmentLedger: initial);
        var previous = planner.Compile(ranker.Rank(new(), before, Goal), idle.StateHash, Goal);
        var queue = compiler.Compile(previous, idle, initial);
        var original = Assert.Single(queue.Items);
        Assert.Equal("pending", queue.Status);
        Assert.Contains(original.NormalizedCommand.Parameters, p => p.Name == "qualified_item_id" && p.Value == "(O)262");

        Reserve(repo, idle, slot, 1);
        var latest = new FileStrategyCommitmentRepository(root.FullName).Get(idle);
        var check = new ActionQueueDispatchReadinessService();
        Assert.False(check.Evaluate(queue, original, latest, idle.StateHash, idle).Ready);
        Assert.Equal("blocked", compiler.Compile(previous, idle, latest).Status);

        var current = evaluator.Evaluate(idle, ["farm.process_machines"], commitmentLedger: latest);
        Assert.Contains(current.Options.SelectMany(o => o.EventCandidates),
            c => !c.Available && c.QualifiedItemId == "(O)262" && c.BlockReasons.Contains("machine_input_reserved_for_other_goal"));
        var plan = planner.Compile(ranker.Rank(new(), current, Goal), idle.StateHash, Goal);
        var revised = compiler.Compile(plan, idle, latest);
        var load = Assert.Single(revised.Items);
        Assert.Equal("pending", revised.Status);
        Assert.Contains(load.NormalizedCommand.Parameters, p => p.Name == "qualified_item_id" && p.Value == "(O)433");
        Assert.True(check.Evaluate(revised, load, latest, idle.StateHash, idle).Ready);

        Assert.True(repo.CancelMaterial(idle, "held", new()
        {
            StateHash = idle.StateHash, ExpectedLedgerRevision = latest.Revision, Reason = "release"
        }).Accepted);
        var released = repo.Get(idle);
        var refreshed = evaluator.Evaluate(idle, ["farm.process_machines"], commitmentLedger: released);
        var after = planner.Compile(ranker.Rank(new(), refreshed, Goal), idle.StateHash, Goal);
        var resumed = compiler.Compile(after, idle, released);
        Assert.Equal("pending", resumed.Status);
        Assert.Contains(Assert.Single(resumed.Items).NormalizedCommand.Parameters,
            p => p.Name == "qualified_item_id" && p.Value == "(O)262");
    }
}
