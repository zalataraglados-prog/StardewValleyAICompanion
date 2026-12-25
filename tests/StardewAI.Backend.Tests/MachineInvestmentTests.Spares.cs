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
    private static void CarrySpare(SnapshotEnvelope s, int slot, int stack)
    {
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var slots = player["inventory"]!["value"]!.AsArray();
        while (slots.Count <= slot)
            slots.Add(JsonSerializer.SerializeToNode(new { slot_index = slots.Count, is_empty = true }));
        slots[slot] = JsonSerializer.SerializeToNode(new { slot_index = slot, item_id = "12", qualified_item_id = "(BC)12",
            stack, quality = 0, maximum_stack_size = 999, is_empty = false });
        var held = slots.Where(v => !v!["is_empty"]!.GetValue<bool>()).Select(v => v!.DeepClone()).ToArray();
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"] = new JsonArray(held);
        player["inventory_capacity"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new { occupied_stacks = held.Length, empty_slots = 12 - held.Length, has_empty_slot = true } });

        var location = player["location_id"]!["value"]!.GetValue<string>();
        if (location == "FarmHouse")
        {
            player["tile_x"] = JsonSerializer.SerializeToNode(new { value = 6, status = "available" });
            player["tile_y"] = JsonSerializer.SerializeToNode(new { value = 5, status = "available" });
            s.State["locations"] = JsonSerializer.SerializeToElement(new { collision_grid = new { status = "available",
                value = new { location_id = location, width = 20, height = 20, notable_tiles = Array.Empty<object>() } } });
        }
        var x = location == "FarmHouse" ? 7 : 62;
        var y = location == "FarmHouse" ? 5 : 15;
        player["machine_placement"] ??= JsonSerializer.SerializeToNode(new { status = "available", value = new {
            projection_status = "complete_all_inventory_machines_across_loaded_persistent_locations",
            static_projection_fingerprint = "spare-placement", rows = Array.Empty<object>() } });
        player["machine_placement"]!["value"]!["rows"]!.AsArray().Add(JsonSerializer.SerializeToNode(new {
            inventory_slot_index = slot, item_id = "12", qualified_item_id = "(BC)12", display_name = "Keg",
            stack, runtime_type = "StardewValley.Object", is_cask = false, locations = new[] { new {
                location_id = location, location_is_current = true, machine_operational_context_valid = true,
                placement_probe_status = "native_legal_tiles_available", static_legal_tile_count = 1,
                static_legal_tile_ranges = new[] { new { y, start_x = x, end_x = x } } } } }));
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
    }

    private static void CheckSparePlacement(SnapshotEnvelope s, StrategyCommitmentLedger ledger, bool free,
        bool alreadyPlaced = false)
    {
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["farm.process_machines"],
            includeExecutorCalibrationOptions: true, commitmentLedger: ledger);
        var placement = Assert.Single(options.Options[0].EventCandidates.Where(c => c.Kind == "place_machine_item"));
        Assert.Equal(!free, placement.BlockReasons.Contains("machine_placement_inventory_item_reserved"));
        // After binding, the original target tile is occupied, regardless of the spare's reservation.
        if (!alreadyPlaced || !free) Assert.Equal(free, placement.Available);
    }

    [Theory]
    [InlineData(1450, 5, 1, 1, 60)]
    [InlineData(1550, 10, 2, 2, 60)]
    [InlineData(1450, 10, 2, 1, 60)]
    [InlineData(1440, 5, 1, 1, null)]
    [InlineData(1600, 5, 1, 1, null)]
    public void SparePlacementAndCraftUseTheSameReservation(int clock, int slot, int stack, int reserved, int? expected)
    {
        var s = NextMorning(clock, 30);
        CarrySpare(s, slot, stack);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        CheckSparePlacement(s, repo.Get(s), true);
        Assert.Null(Profit(s, repo));
        Reserve(repo, s, slot, reserved);
        CheckSparePlacement(s, repo.Get(s), false);
        Assert.Equal(expected, Profit(s, repo));
        Assert.True(repo.CancelMaterial(s, "held", new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, Reason = "release"
        }).Accepted);
        var released = repo.Get(s);
        CheckSparePlacement(s, released, true);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
            ["farm.establish_supported_machine_capacity"], commitmentLedger: released);
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        if (!expected.HasValue) { Assert.Empty(ranked); return; }
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal);
        var bound = MachineSupportIntentPlanBinder.Bind(plan, s, repo);
        Assert.NotNull(bound);
        Assert.True(bound.Accepted, string.Join(",", bound.Errors));
        var fresh = repo.Get(s);
        var queue = new ActionQueueCompiler().Compile(plan, s, fresh);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.place_machine", item.OptionId);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, fresh, s.StateHash).Ready);
    }

    [Fact]
    public void SpareRowsDoNotMultiplyCapacityOrBorrowReservationsFromAnotherNode()
    {
        var s = NextMorning(1450, 30);
        CarrySpare(s, 5, 2);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var rows = player["machine_placement"]!["value"]!["rows"]!.AsArray();
        rows.Add(rows[0]!.DeepClone());
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var ledger = new StrategyCommitmentLedger { LedgerId = "kegs", MaterialReservations = [new()
        {
            ReservationId = "stored", Status = StrategyCommitmentStatuses.Active,
            NodeId = "chest:FarmHouse:3,3", SlotIndex = 5, QualifiedItemId = "(BC)12", Quantity = 1
        }] };
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["farm.process_machines"],
            includeExecutorCalibrationOptions: true, commitmentLedger: ledger);
        var craft = Assert.Single(options.Options[0].EventCandidates.Where(c => c.Kind == "craft_machine_item"));
        Assert.Equal("2", craft.Parameters.Single(p => p.Name == "inventory_same_machine_count").Value);
    }

    [Fact]
    public void SpareOnAnotherSlotRemainsAvailable()
    {
        var s = NextMorning(1450, 30);
        CarrySpare(s, 5, 1);
        CarrySpare(s, 10, 1);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        Reserve(repo, s, 5, 1);
        Assert.Null(Profit(s, repo));
        Reserve(repo, s, 10, 1, "second");
        Assert.Equal(60, Profit(s, repo));
    }

    [Theory]
    [InlineData(1500, 5, 1, 1, true)]
    [InlineData(1550, 10, 2, 2, true)]
    [InlineData(1500, 10, 2, 1, true)]
    [InlineData(1500, 5, 1, 0, false)]
    [InlineData(1600, 5, 1, 1, false)]
    public void SpareAddedAfterPlacementAffectsOnlyUsableAlternativeCapacity(
        int clock, int slot, int stack, int reserved, bool expected)
    {
        var s = Placed(clock, -1, false);
        var repo = BindKeg(s);
        CarrySpare(s, slot, stack);
        if (reserved > 0) Reserve(repo, s, slot, reserved);
        var ledger = new FileStrategyCommitmentRepository(root.FullName).Get(s);
        CheckSparePlacement(s, ledger, reserved == 0, alreadyPlaced: true);
        CheckReload(s, ledger, "farm.load_supported_machine_input", expected);
        CheckReload(s, ledger, "farm.establish_supported_machine_capacity", expected);
    }
}
