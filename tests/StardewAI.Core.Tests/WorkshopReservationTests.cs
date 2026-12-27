using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class WorkshopReservationTests
{
    [Theory]
    [InlineData("sew", 0, 1, 1, false)]
    [InlineData("sew", 1, 2, 2, false)]
    [InlineData("sew", 1, 2, 1, true)]
    [InlineData("sew", 7, 1, 1, true)]
    [InlineData("forge", 0, 1, 1, true)]
    [InlineData("forge", 1, 1, 1, false)]
    [InlineData("forge", 1, 2, 1, true)]
    [InlineData("forge", 2, 10, 1, false)]
    [InlineData("forge", 2, 11, 1, true)]
    [InlineData("forge", 2, 12, 3, false)]
    [InlineData("forge", 3, 9, 1, false)]
    [InlineData("forge", 7, 1, 1, true)]
    [InlineData("kit", 2, 1, 1, false)]
    [InlineData("kit", 2, 2, 2, false)]
    [InlineData("kit", 2, 2, 1, true)]
    [InlineData("kit", 7, 1, 1, true)]
    public void InputRightsAreRecheckedAtEveryBoundary(string kind, int slot, int count, int held, bool allowed)
    {
        var s = Snapshot(kind, slot, count);
        var service = new MaterialReservationLedgerService();
        var compiler = new ActionQueueCompiler();
        var plan = kind == "kit" ? null : Plan(s, kind);
        var request = CookoutKitPlacementMainlineTests.Request(s);
        if (kind == "kit" && slot == 2)
            request.Actions[0].Parameters.Single(p => p.Name == "inventory_stack_before").Value = count.ToString();
        ActionQueueEnvelope Compile(StrategyCommitmentLedger? current) => plan is null
            ? compiler.Compile(request, s, current) : compiler.Compile(plan, s, current);
        var old = Compile(null);
        Assert.Equal("pending", old.Status);
        var row = s.State["player"].GetProperty("inventory").GetProperty("value").EnumerateArray()
            .Single(r => r.GetProperty("slot_index").GetInt32() == slot);
        var ledger = ReservedSlotConsumptionTests.Reserve(service, s, slot,
            row.GetProperty("qualified_item_id").GetString()!, held);
        void Check(bool ready)
        {
            if (plan is not null) Assert.Equal(ready, Plan(s, kind, ledger).Steps.Length == 1);
            Assert.Equal(ready, Compile(ledger).Status == "pending");
            Assert.Equal(ready, new ActionQueueDispatchReadinessService().Evaluate(old,
                Assert.Single(old.Items), ledger, s.StateHash, s).Ready);
        }
        Check(allowed);
        foreach (var claim in ledger.MaterialReservations.ToArray())
            ledger = service.Cancel(ledger, s, claim.ReservationId, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
            }, s.RealTimestamp).Ledger!;
        Check(true);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(0, 2)]
    [InlineData(1, 3)]
    public void SewingRefreshesBothInputProjectionsAfterOneOperation(int shared, int count)
    {
        var s = Snapshot("sew", shared, count, alternate: 1 - shared);
        var plan = Plan(s, "sew");
        Assert.Single(plan.Steps);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, s).Status);
        var id = shared == 1 ? "(O)428" : "(O)388";
        var claimed = ReservedSlotConsumptionTests.Reserve(new(), s, 1 - shared, id, 1);
        var available = Plan(s, "sew", claimed);
        var step = Assert.Single(available.Steps);
        var key = shared == 1 ? "left_source_id" : "right_source_id";
        Assert.Contains(step.Parameters, p => p.Name == key && p.Value == "inventory:5");
        Assert.Empty(Plan(s, "sew", claimed, exact: true).Steps);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ForgeFeeUsesNativeIndexOrderInsteadOfSlotOrder(bool heldFirst)
    {
        var s = Snapshot("forge", 3, 10);
        var root = JsonSerializer.SerializeToNode(s.State)!;
        root["player"]!["forge"]!["value"]!["shard_native_stacks"] = JsonSerializer.SerializeToNode(
            (heldFirst ? new[] { 3, 2 } : new[] { 2, 3 }).Select(i => new { slot_index = i, stack = i == 2 ? 10 : 1 }));
        s.State = root.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var plan = Plan(s, "forge");
        var ledger = ReservedSlotConsumptionTests.Reserve(new(), s, 3, "(O)848", 1);
        Assert.Equal(!heldFirst, Plan(s, "forge", ledger).Steps.Length == 1);
        Assert.Equal(!heldFirst, new ActionQueueCompiler().Compile(plan, s, ledger).Status == "pending");
    }

    [Fact]
    public void CompiledForgeBindsLiveShardOrderAndRejectsStaleDispatchBinding()
    {
        var s = Snapshot("forge", 3, 10);
        var root = JsonSerializer.SerializeToNode(s.State)!;
        var stacks = JsonSerializer.SerializeToNode(new[] { new { slot_index = 2, stack = 10 }, new { slot_index = 3, stack = 1 } })!;
        root["player"]!["forge"]!["value"]!["shard_native_stacks"] = stacks;
        s.State = root.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var ledger = ReservedSlotConsumptionTests.Reserve(new(), s, 3, "(O)848", 1);
        var plan = Plan(s, "forge", ledger);
        var step = Assert.Single(plan.Steps);
        const string key = "forge_shard_stacks_json";
        Assert.Equal(stacks.ToJsonString(), Assert.Single(step.Parameters, p => p.Name == key).Value);
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        Assert.Equal("pending", queue.Status);
        var command = Assert.Single(queue.Items);
        var order = Assert.Single(command.NormalizedCommand.Parameters, p => p.Name == key);
        Assert.Equal(stacks.ToJsonString(), order.Value);
        var service = new ActionQueueDispatchReadinessService();
        Assert.True(service.Evaluate(queue, command, ledger, s.StateHash, s).Ready);
        order.Value = "[]";
        var stale = service.Evaluate(queue, command, ledger, s.StateHash, s);
        Assert.False(stale.Ready);
        Assert.Contains("forge_item_shard_order_drifted", stale.BlockingReasons);
        step.Parameters = step.Parameters.Where(p => p.Name != key).ToArray();
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, s, ledger).Status);
    }

    [Fact]
    public void RepeatedPlacementCannotReuseAnOldStackQuote()
    {
        var s = Snapshot("kit", 2, 2);
        var request = CookoutKitPlacementMainlineTests.Request(s);
        var first = Assert.Single(request.Actions);
        var second = JsonSerializer.Deserialize<SmallModelAction>(JsonSerializer.Serialize(first))!;
        second.ActionId += ":second";
        request.Actions = [first, second];
        var ledger = ReservedSlotConsumptionTests.Reserve(new(), s, 2, "(O)926", 1);
        var queue = new ActionQueueCompiler().Compile(request, s, ledger);
        Assert.Equal("blocked", queue.Status);
        Assert.Contains("placement_stack_recheck_required", queue.CompilerDiagnostics);
    }

    [Theory]
    [InlineData("boots_stat_transfer", 0, true)]
    [InlineData("boots_stat_transfer", 1, false)]
    [InlineData("combine_rings", 0, false)]
    [InlineData("combine_rings", 1, false)]
    [InlineData("unforge_combined_ring", 0, false)]
    [InlineData("unforge_weapon", 0, true)]
    [InlineData("unforge_weapon", 1, true)]
    public void ReturnedInputsAreNotCountedAsConsumed(string operation, int slot, bool allowed)
    {
        var s = Snapshot("forge", 1, 1);
        var root = JsonSerializer.SerializeToNode(s.State)!;
        var boots = operation == "boots_stat_transfer";
        var bag = root["player"]!["inventory"]!["value"]!.AsArray();
        var items = boots ? new[] { "(B)504", "(B)505" } : operation == "unforge_weapon"
            ? new[] { "(W)4", "(O)64" } : new[] { "(O)527", "(O)529" };
        foreach (int i in new[] { 0, 1 })
            bag.Single(item => item!["slot_index"]!.GetValue<int>() == i)!["qualified_item_id"] = items[i];
        ReservedSlotConsumptionTests.BindInventory(s, root, bag);
        var ledger = ReservedSlotConsumptionTests.Reserve(new(), s, slot, items[slot], 1);
        var row = JsonSerializer.SerializeToElement(new
        {
            tailoring_operation = boots ? operation : "", forge_operation = boots ? "" : operation,
            left_source_id = "inventory:0", right_source_id = "inventory:1",
            left_state_json = JsonSerializer.Serialize(new { qualified_item_id = items[0], stack = 1 }),
            right_state_json = JsonSerializer.Serialize(new { qualified_item_id = items[1], stack = 1 })
        });
        Assert.Equal(allowed, WorkshopMaterialSupply.Allows(s, ledger, row));
    }

    internal static void CheckPlacement(SnapshotEnvelope s, SmallModelActionEnvelope request)
    {
        var action = Assert.Single(request.Actions);
        string Param(string name) => action.Parameters.Single(p => p.Name == name).Value;
        var slot = int.Parse(Param("inventory_slot_index"));
        var stack = int.Parse(Param("inventory_stack_before"));
        var id = Param("qualified_item_id");
        var root = JsonSerializer.SerializeToNode(s.State)!;
        var bag = new JsonArray(new JsonObject { ["slot_index"] = slot, ["qualified_item_id"] = id,
            ["stack"] = stack, ["quality"] = 0, ["runtime_type"] = id.StartsWith("(F)") ?
                "StardewValley.Objects.Furniture" : "StardewValley.Object" });
        root["player"]!["inventory"] = new JsonObject { ["status"] = "available", ["value"] = bag };
        ReservedSlotConsumptionTests.BindInventory(s, root, bag);
        request.StateHash = s.StateHash;
        var compiler = new ActionQueueCompiler();
        var old = compiler.Compile(request, s);
        Assert.Equal("pending", old.Status);
        foreach (var held in Enumerable.Range(1, stack))
        {
            var ledger = ReservedSlotConsumptionTests.Reserve(new(), s, slot, id, held);
            Assert.Equal(held < stack, compiler.Compile(request, s, ledger).Status == "pending");
            Assert.Equal(held < stack, new ActionQueueDispatchReadinessService().Evaluate(
                old, Assert.Single(old.Items), ledger, s.StateHash, s).Ready);
        }
    }

    private static SmallModelPlanEnvelope Plan(SnapshotEnvelope s, string kind,
        StrategyCommitmentLedger? ledger = null, bool exact = false)
    {
        var intent = kind == "forge" ? ForgeMainlineTests.Intent() :
            new OptionAvailabilityCandidate { OptionId = "tailoring.sew_item", ExplicitConfirmationGranted = true };
        if (exact)
            intent.Parameters = [new() { Name = "tailoring_candidate_id", Value = "sewing-machine:Farm:10,10:recipe:inventory:0:inventory:1" }];
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [intent], true, ledger);
        return new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
    }

    private static SnapshotEnvelope Snapshot(string kind, int slot, int count, int? alternate = null)
    {
        var s = kind switch
        {
            "sew" => TailoringMainlineTests.Snapshot(),
            "forge" => ForgeMainlineTests.Snapshot(),
            _ => CookoutKitPlacementMainlineTests.Snapshot(slot == 2 ? count : 2, true)
        };
        var root = JsonSerializer.SerializeToNode(s.State)!;
        var player = root["player"]!;
        var bag = player["inventory"]!["value"]!.AsArray();
        void Add(int index, string id, int units)
        {
            bag.Add(new JsonObject { ["slot_index"] = index, ["qualified_item_id"] = id, ["stack"] = units,
                ["quality"] = 0, ["runtime_type"] = id.StartsWith("(W)") ? "StardewValley.Tools.MeleeWeapon" : "StardewValley.Object" });
        }
        Add(7, "(O)390", 1);
        if (kind == "kit") Add(2, "(O)926", slot == 2 ? count : 2);
        else
        {
            var rows = player[kind == "sew" ? "tailoring" : "forge"]!["value"]!["rows"]!.AsArray();
            var row = rows[0]!;
            for (var i = 0; i < 2; i++)
            {
                var key = i == 0 ? "left_state_json" : "right_state_json";
                var item = JsonNode.Parse(row[key]!.GetValue<string>())!;
                var units = i == slot ? count : 1;
                item["stack"] = units;
                row[key] = item.ToJsonString();
                var id = item["qualified_item_id"]!.GetValue<string>();
                Add(i, id, units);
                if (alternate == i) Add(5, id, units);
            }
            if (alternate.HasValue)
            {
                var other = row.DeepClone();
                other[alternate == 0 ? "left_source_id" : "right_source_id"] = "inventory:5";
                other["tailoring_candidate_id"] = row["tailoring_candidate_id"]!.GetValue<string>()
                    .Replace("inventory:" + alternate, "inventory:5");
                rows.Add(other);
            }
            if (kind == "forge")
            {
                var first = slot is 2 or 3 ? count : 10;
                Add(2, "(O)848", first);
                if (slot == 3) Add(3, "(O)848", 1);
                row["shard_count_before"] = first + (slot == 3 ? 1 : 0);
            }
        }
        ReservedSlotConsumptionTests.BindInventory(s, root, bag);
        return s;
    }
}
