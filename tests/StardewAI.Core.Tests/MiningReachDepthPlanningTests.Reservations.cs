using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class MiningReachDepthPlanningTests
{
    [Theory]
    [InlineData("bomb", 1200, "executor.mine_stone")]
    [InlineData("stairs", 1200, "executor.mine_stone")]
    [InlineData("bomb", 2400, "executor.exit_mine")]
    [InlineData("stairs", 2400, "executor.exit_mine")]
    [InlineData("heal", 2400, "executor.exit_mine")]
    public void SpareStackDoesNotOverridePlacementPolicyOrRetreat(string kind, int time, string expected)
    {
        var (s, request, slot, id) = SpendingFloor(kind, 1, true, time, dense: time == 2400);
        if (time < 2400)
            request.Actions[0].Parameters = request.Actions[0].Parameters
                .Where(p => p.Name != "resource_preservation_policy").ToArray();
        var held = new MaterialReservationLedgerService().Upsert(null, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held",
            SourceDecisionId = "other", GoalId = "other", Purpose = "trade", NodeId = "player:123",
            SlotIndex = slot, QualifiedItemId = id, Quantity = 1
        }, s.RealTimestamp);
        Assert.True(held.Accepted);
        var queue = new ActionQueueCompiler().Compile(request, s, held.Ledger);
        Assert.Equal("pending", queue.Status);
        Assert.Contains(Assert.Single(queue.Items).NormalizedCommand.Parameters,
            p => p.Name == "execution_option_id" && p.Value == expected);
    }

    public static IEnumerable<object[]> MineSpendCases()
    {
        foreach (var kind in new[] { "heal", "lethal", "energy", "bomb", "stairs" })
        {
            yield return [kind, 1, 1, false, false];
            yield return [kind, 2, 2, false, false];
            yield return [kind, 2, 1, false, false];
            yield return [kind, 2, 2, false, true];
            yield return [kind, 1, 1, true, false];
        }
    }

    [Theory]
    [MemberData(nameof(MineSpendCases))]
    public void SpendablePhysicalSlotsBindAcrossBothMiningCompilers(string kind, int stack, int held, bool spare,
        bool split)
    {
        var (s, request, slot, id) = SpendingFloor(kind, stack, spare);
        var terminal = kind switch
        {
            "stairs" => "executor.place_staircase", "bomb" => "executor.place_bomb", _ => "executor.consume_food"
        };
        var field = kind == "bomb" ? "bomb_slot_index" : "slot_index";
        var compiler = new ActionQueueCompiler();
        var guard = new ActionQueueDispatchReadinessService();
        var service = new MaterialReservationLedgerService();
        var oldPlan = Plan(null);
        var oldDaily = compiler.Compile(oldPlan, s);
        var oldParent = compiler.Compile(request, s);
        Check(oldDaily, slot);
        Check(oldParent, slot);
        StrategyCommitmentLedger? ledger = null;
        for (var i = 0; i < (split ? held : 1); i++)
        {
            var claim = service.Upsert(ledger, s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = i, ReservationId = "claim" + i,
                SourceDecisionId = "elsewhere", GoalId = "other", Purpose = "trade", NodeId = "player:123",
                SlotIndex = slot, QualifiedItemId = id, Quantity = split ? 1 : held
            }, s.RealTimestamp);
            Assert.True(claim.Accepted, string.Join(",", claim.Errors));
            ledger = claim.Ledger!;
        }
        foreach (var q in new[] { oldDaily, oldParent })
            Assert.Equal(stack > held, guard.Evaluate(q, Assert.Single(q.Items), ledger!, s.StateHash, s).Ready);
        Assert.Equal(stack > held, compiler.Compile(oldPlan, s, ledger).Status == "pending");
        // A previous expansion cannot win over a newly selected slot in a rolling parent.
        request.Actions[0].Parameters = oldParent.Items[0].NormalizedCommand.Parameters;
        var next = Plan(ledger);
        var parent = compiler.Compile(request, s, ledger);
        var daily = compiler.Compile(next, s, ledger);
        if (stack > held || spare)
        {
            Check(parent, spare ? 8 : slot);
            Check(daily, spare ? 8 : slot);
            Assert.Single(parent.Items[0].NormalizedCommand.Parameters, p => p.Name == field);
        }
        else
        {
            foreach (var q in new[] { parent, daily })
            {
                Assert.DoesNotContain(q.Items, i => i.Status == "pending" && Executes(i, terminal));
                if (kind is "heal" or "energy" or "lethal")
                    Assert.Contains(q.Items, i => i.Status == "pending" && Executes(i, "executor.exit_mine"));
            }
        }
        foreach (var claim in ledger!.MaterialReservations.ToArray())
            ledger = service.Cancel(ledger, s, claim.ReservationId, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "release"
            }, s.RealTimestamp).Ledger!;
        Check(compiler.Compile(request, s, ledger), slot);
        Assert.True(guard.Evaluate(oldDaily, oldDaily.Items[0], ledger, s.StateHash, s).Ready);

        static bool Executes(ActionQueueItem item, string option) => item.OptionId == option ||
            item.NormalizedCommand.Parameters.Any(p => p.Name == "execution_option_id" && p.Value == option);
        void Check(ActionQueueEnvelope q, int expectedSlot)
        {
            var item = Assert.Single(q.Items);
            Assert.True(item.Status == "pending", string.Join(",", item.BlockingReasons));
            Assert.True(Executes(item, terminal), item.OptionId);
            var args = item.NormalizedCommand.Parameters;
            Assert.Contains(args, p => p.Name == field && p.Value == expectedSlot.ToString());
            if (kind == "stairs")
                Assert.Contains(args, p => p.Name == "inventory_item_total_before" && p.Value == (stack + (spare ? 1 : 0)).ToString());
        }
        SmallModelPlanEnvelope Plan(StrategyCommitmentLedger? current)
        {
            var action = request.Actions[0];
            var candidates = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
                new[] { new OptionAvailabilityCandidate { OptionId = action.OptionId, Parameters = action.Parameters } },
                commitmentLedger: current);
            return new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), candidates), s.StateHash);
        }
    }
}
