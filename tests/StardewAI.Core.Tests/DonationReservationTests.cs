using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class DonationReservationTests
{
    private const string Center = "community_center.donate_bundle_items";
    private const string CenterGoal = "goal.world_progress.complete_community_center";

    private static SnapshotEnvelope CenterFrame(bool remote, int stack, int required, bool alternative)
    {
        var s = CommunityCenterDonationMainlineTests.Snapshot(1);
        if (remote) s = CommunityCenterDonationMainlineTests.RemoteSnapshot(s);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var slots = player["inventory"]!["value"]!.AsArray();
        var progress = JsonSerializer.SerializeToNode(s.State["world_progress"])!;
        var bundle = progress["community_center"]!["value"]!["bundle_rows"]![0]!;
        var candidates = bundle["donation_candidates"]!.AsArray();
        var c = candidates[0]!;
        int grade = required == 5 ? 2 : 0;
        var ids = grade == 2 ? new[] { "24", "254", "276", "270" } : new[] { "24", "188", "190", "192" };
        bundle["ingredients"] = JsonSerializer.SerializeToNode(ids.Select((id, index) => new {
            ingredient_index = index, item_id_or_category = id, required_stack = required,
            minimum_quality = grade, completed = index == 1 }));
        bundle["bundle_id"] = grade == 2 ? 3 : 0;
        bundle["bundle_data_key"] = grade == 2 ? "Pantry/3" : "Pantry/0";
        bundle["required_slot_count"] = grade == 2 ? 3 : 4;
        c["ingredient_index"] = 0;
        c["quality"] = grade;
        c["required_stack"] = required;
        c["stack_before"] = stack;
        c["stack_after"] = stack - required;
        c["inventory_item_total_before"] = alternative ? stack * 2 : stack;
        c["inventory_item_total_after"] = alternative ? stack * 2 - required : stack - required;
        slots[0]!["stack"] = stack;
        slots[0]!["quality"] = grade;
        if (alternative)
        {
            slots.Add(slots[0]!.DeepClone());
            slots[1]!["slot_index"] = 1;
            candidates.Add(c.DeepClone());
            candidates[1]!["inventory_slot_index"] = 1;
        }
        s.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        return s;
    }

    [Theory]
    [InlineData(false, 1, 1, 1, false)]
    [InlineData(true, 1, 1, 1, false)]
    [InlineData(false, 5, 5, 5, false)]
    [InlineData(false, 6, 5, 2, false)]
    [InlineData(true, 6, 5, 2, false)]
    [InlineData(false, 6, 5, 1, true)]
    [InlineData(true, 6, 5, 1, true)]
    public void BundleUsesOnlyUnreservedUnits(bool remote, int stack, int required, int reserved, bool allowed)
    {
        var s = CenterFrame(remote, stack, required, false);
        Verify(s, Center, remote ? "executor.traverse_connector" : "executor.donate_community_center_item",
            0, reserved, allowed, CenterGoal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BundleSelectsTheOtherStackOnDepartureAndArrival(bool remote)
    {
        var s = CenterFrame(remote, 1, 1, true);
        var ledger = Hold(s, 0, 1, CenterGoal);
        var plan = Plan(s, Center, ledger, CenterGoal);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, s, ledger).Items);
        Assert.Equal("pending", item.Status);
        Assert.Equal("1", item.NormalizedCommand.Parameters.Single(p =>
            p.Name == (remote ? "continuation.inventory_slot_index" : "inventory_slot_index")).Value);
    }

    internal static void Verify(SnapshotEnvelope s, string option, string executor, int slot, int reserved,
        bool allowed, string goal = "")
    {
        var ledger = Hold(s, slot, reserved, goal);
        var plan = Plan(s, option, null, goal);
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, s);
        var item = Assert.Single(queue.Items.Where(i => i.OptionId == executor));
        Assert.Equal("pending", queue.Status);
        var guard = new ActionQueueDispatchReadinessService();
        Assert.Equal(allowed, guard.Evaluate(queue, item, ledger, s.StateHash, s).Ready);
        Assert.Equal(allowed, guard.Evaluate(queue, item, ledger, s.StateHash).Ready);
        Assert.Equal(allowed, compiler.Compile(plan, s, ledger).Status == "pending");
        var updated = Plan(s, option, ledger, goal);
        if (!allowed) Assert.Empty(updated.Steps);
        else Assert.Equal("pending", compiler.Compile(updated, s, ledger).Status);

        var released = new MaterialReservationLedgerService().Cancel(ledger, s, "held", new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
        }, "2026-01-01T00:01:00Z");
        Assert.True(released.Accepted);
        var ready = guard.Evaluate(queue, item, released.Ledger!, s.StateHash, s);
        Assert.Equal("ready", ready.Status);
        Assert.Equal("pending", compiler.Compile(Plan(s, option, released.Ledger, goal), s, released.Ledger).Status);
    }

    internal static SmallModelPlanEnvelope Plan(SnapshotEnvelope s, string option, StrategyCommitmentLedger? ledger, string goal)
    {
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], true, ledger);
        var ranked = new EventCandidateRanker().Rank(new(), available, goal);
        return new DailyPlanCompiler().Compile(ranked, s.StateHash, goal);
    }

    internal static StrategyCommitmentLedger Hold(SnapshotEnvelope s, int slot, int reserved, string goal)
    {
        s.SaveId = new() { Status = "available", Value = "donor" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        var slots = s.State["player"].GetProperty("inventory").GetProperty("value").EnumerateArray().ToArray();
        s.State["farm"] = JsonSerializer.SerializeToElement(new { material_inventory_graph = new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
                inventory_nodes = new[] { new { node_id = "player:123", inventory_kind = "player",
                    supply_state = "available", actor_use_authorized = true, slots } } } } });
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var held = new MaterialReservationLedgerService().Upsert(null, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held",
            SourceDecisionId = "different", GoalId = goal.Length > 0 ? goal : "other", Purpose = "later",
            NodeId = "player:123", SlotIndex = slot, Quantity = reserved,
            QualifiedItemId = slots.Single(row => row.GetProperty("slot_index").GetInt32() == slot)
                .GetProperty("qualified_item_id").GetString()!
        }, "2026-01-01T00:00:00Z");
        Assert.True(held.Accepted, string.Join(",", held.Errors));
        return held.Ledger!;
    }
}
