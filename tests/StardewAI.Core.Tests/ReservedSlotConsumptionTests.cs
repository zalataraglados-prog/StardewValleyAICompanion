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

public sealed class ReservedSlotConsumptionTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var kind in new[] { "place_crab_pot", "load_crab_pot_bait", "crack_geode",
                     "sell_shop_item", "ship_inventory_item_to_bin" })
        {
            foreach (var held in new[] { 0, 1, 2, 3 })
                yield return [kind, 3, held];
            if (kind != "sell_shop_item")
                yield return [kind, 1, 1];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void OnlyFreeUnitsMayBeSpentAcrossSelectionCompilationAndDispatch(string kind, int count, int held)
    {
        var (s, id, slot, option) = Source(kind, count);
        var compiler = new ActionQueueCompiler();
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var guard = new ActionQueueDispatchReadinessService();
        var service = new MaterialReservationLedgerService();
        var amount = kind == "sell_shop_item" ? count : 1;
        var free = count - held >= amount;
        var plan = Plan(null);
        var old = compiler.Compile(plan, s);
        var terminal = Assert.Single(old.Items, i => i.OptionId == "executor." + kind);
        Assert.Equal("pending", terminal.Status);
        var ledger = Reserve(service, s, held == 0 ? 7 : slot, held == 0 ? "(O)390" : id, Math.Max(1, held));

        Assert.Equal(free, guard.Evaluate(old, terminal, ledger, s.StateHash, s).Ready);
        if (kind is "sell_shop_item" or "ship_inventory_item_to_bin")
        {
            var (later, _, _, _) = Source(kind, count);
            later.State["time"] = JsonSerializer.SerializeToElement(new { time = new { status = "available", value = 1020 } });
            later.StateHash = SnapshotHash.ComputeStateHash(later.State);
            Assert.NotEqual(s.StateHash, later.StateHash);
            Assert.Equal(free, guard.Evaluate(old, terminal, ledger, later.StateHash, later).Ready);
        }
        var recompiled = compiler.Compile(plan, s, ledger);
        Assert.Equal(free, recompiled.Items.Any(i => i.OptionId == terminal.OptionId && i.Status == "pending"));
        if (kind != "sell_shop_item")
            Assert.Equal(free, Plan(ledger).Steps.Any(step => step.Kind == kind));

        foreach (var claim in ledger.MaterialReservations.ToArray())
            ledger = service.Cancel(ledger, s, claim.ReservationId, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
            }, s.RealTimestamp).Ledger!;
        Assert.True(guard.Evaluate(old, terminal, ledger, s.StateHash, s).Ready);
        Assert.Contains(compiler.Compile(Plan(ledger), s, ledger).Items, i => i.OptionId == terminal.OptionId && i.Status == "pending");

        SmallModelPlanEnvelope Plan(StrategyCommitmentLedger? current)
        {
            var planner = new DailyPlanCompiler();
            if (kind == "sell_shop_item")
                return planner.Compile([ShopSaleCompilationTests.Candidate(35)], s.StateHash);
            var events = evaluator.Evaluate(s, [option], true, current);
            var ranked = new EventCandidateRanker().Rank(new(), events);
            return planner.Compile(ranked, s.StateHash);
        }
    }

    [Theory]
    [InlineData("place_crab_pot")]
    [InlineData("load_crab_pot_bait")]
    [InlineData("crack_geode")]
    public void SameItemInAFreeSlotCanBeSelectedWithoutRebindingToTheHeldSlot(string kind)
    {
        var (s, id, slot, option) = Source(kind, 1);
        var root = JsonSerializer.SerializeToNode(s.State)!;
        void Duplicate(JsonNode rows, string key)
        {
            var copy = rows[0]!.DeepClone();
            copy[key] = 5;
            rows.AsArray().Add(copy);
        }
        Duplicate(root["player"]!["inventory"]!["value"]!, "slot_index");
        Duplicate(root["farm"]!["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!, "slot_index");
        if (kind == "crack_geode")
            Duplicate(root["player"]!["geode_processing"]!["value"]!["inventory_inputs"]!, "slot_index");
        else if (kind == "place_crab_pot")
            Duplicate(root["player"]!["crab_pot_placement"]!["value"]!["rows"]!, "inventory_slot_index");
        else
            Duplicate(root["current_location"]!["objects"]!["value"]![0]!["crab_pot_bait_load_inventory_rows"]!, "inventory_slot_index");
        s.State = root.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var ledger = Reserve(new(), s, slot, id, 1);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], false, ledger);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        var item = Assert.Single(queue.Items, i => i.OptionId == "executor." + kind);
        Assert.Equal("pending", item.Status);
        var key = kind == "crack_geode" ? "geode_slot_index" : "inventory_slot_index";
        Assert.Equal("5", Assert.Single(item.NormalizedCommand.Parameters, p => p.Name == key).Value);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, s.StateHash, s).Ready);
    }

    internal static StrategyCommitmentLedger Reserve(MaterialReservationLedgerService service, SnapshotEnvelope s,
        int slot, string id, int held)
    {
        StrategyCommitmentLedger? ledger = null;
        foreach (int units in held == 1 ? new[] { 1 } : new[] { 1, held - 1 })
        {
            var result = service.Upsert(ledger, s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = ledger?.Revision ?? 0,
                ReservationId = "claimed-" + (ledger?.Revision ?? 0), SourceDecisionId = "another", GoalId = "other",
                Purpose = "trade", NodeId = "player:1234", SlotIndex = slot, QualifiedItemId = id, Quantity = units
            }, s.RealTimestamp);
            Assert.True(result.Accepted, string.Join(",", result.Errors));
            ledger = result.Ledger;
        }
        return ledger!;
    }

    private static (SnapshotEnvelope, string, int, string) Source(string kind, int count)
    {
        var (s, id, slot, option) = kind switch
        {
            "place_crab_pot" => (CrabPotPlacementMainlineTests.Snapshot(count, true, 1234), "(O)710", 2, "fishing.collect_crab_pots"),
            "load_crab_pot_bait" => (CrabPotBaitMainlineTests.Snapshot(stack: count), "(O)685", 2, "fishing.collect_crab_pots"),
            "crack_geode" => (GeodeProcessingMainlineTests.Snapshot("Blacksmith"), "(O)535", 0, "processing.crack_geode"),
            "sell_shop_item" => (ShopSaleCompilationTests.Snapshot(35), "(O)24", 0, "economy.sell_items"),
            _ => (FullShipmentContributionTests.BuildSnapshot(FullShipmentContributionTests.Inventory(
                FullShipmentContributionTests.InventoryItem("0", "24", "(O)24", "Parsnip", count, 35, 35, true, -75)), null),
                "(O)24", 0, "economy.ship_items")
        };
        var root = JsonSerializer.SerializeToNode(s.State)!;
        if (kind == "crack_geode")
            root["player"]!["geode_processing"]!["value"]!["inventory_inputs"]![0]!["stack_before"] = count;
        var bag = root["player"]!["inventory"]!["value"] as JsonArray;
        if (bag is null)
        {
            bag = new JsonArray(new JsonObject { ["slot_index"] = slot, ["qualified_item_id"] = id, ["stack"] = count });
            root["player"]!["inventory"]!["value"] = bag;
        }
        bag[0]!["quality"] = 0;
        bag[0]!["runtime_type"] = "StardewValley.Object";
        bag.Add(new JsonObject { ["slot_index"] = 7, ["qualified_item_id"] = "(O)390", ["stack"] = 1,
            ["quality"] = 0, ["runtime_type"] = "StardewValley.Object" });
        root["menus"]!["sleep_prompt_context"] = JsonSerializer.SerializeToNode(new { status = "available", value = new { prompt_open = false } });
        BindInventory(s, root, bag);
        return (s, id, slot, option);
    }

    internal static void BindInventory(SnapshotEnvelope s, JsonNode root, JsonArray bag)
    {
        root["farm"] ??= new JsonObject();
        root["farm"]!["material_inventory_graph"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 1234,
                inventory_nodes = new[] { new { node_id = "player:1234", inventory_kind = "player_inventory",
                    owner_player_id = 1234, supply_state = "available", actor_use_authorized = true, slots = bag } } } });
        s.State = root.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        s.SaveId = new() { Status = "available", Value = "test" };
        s.PlayerId = new() { Status = "available", Value = "1234" };
    }
}
