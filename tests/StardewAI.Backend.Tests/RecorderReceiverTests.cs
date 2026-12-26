using System.Text.Json;
using StardewAI.DemonstrationRecorder;
using static StardewAI.DemonstrationRecorder.ReceiverFacts;

namespace StardewAI.Backend.Tests;

public sealed class RecorderReceiverTests
{
    private static readonly Machine Empty = new(1, "(BC)13", null, null, null, 0, false);
    private static readonly Stack Ore = new(7, "(O)380", 0, 10);
    private static readonly Stack Bar = new(8, "(O)335", 0, 1);

    [Theory]
    [InlineData(63, 15, 64, 16)]
    [InlineData(64, 16, 63, 15)]
    public void AdjacentIdenticalMachinesKeepSeparateObservedHistories(int x, int y, int otherX, int otherY)
    {
        var facts = new ReceiverFacts();
        facts.BeginSample(5, 1, 64, 15, 900);
        var other = Empty with { reference_id = 2 };
        Assert.False(facts.ObserveMachine(x, y, 10, Empty)!.before_known);
        Assert.False(facts.ObserveMachine(otherX, otherY, 10, other)!.before_known);

        var processing = Empty with { last_input_item = Ore, last_output_rule_id = "rule",
            held_item = Bar, minutes_until_ready = 120 };
        var started = facts.ObserveMachine(x, y, 11, processing)!;
        Assert.Equal((x, y, 1L), (started.tile_x, started.tile_y, started.after.reference_id));
        Assert.Equal(Empty, started.before);
        Assert.Equal(10, started.after.last_input_item!.Value.stack);
        Assert.Equal(Bar, started.after.held_item);
        Assert.False(started.after.ready_for_harvest);
        Assert.Null(facts.ObserveMachine(otherX, otherY, 11, other));
        Assert.Null(facts.ObserveMachine(x, y, 12, processing));

        var ready = processing with { minutes_until_ready = 0, ready_for_harvest = true };
        var finished = facts.ObserveMachine(x, y, 30, ready)!;
        Assert.Equal(12, finished.previous_game_tick);
        Assert.Equal(processing, finished.before);
        Assert.True(finished.after.ready_for_harvest);
        var emptied = facts.ObserveMachine(x, y, 31, Empty with { last_input_item = Ore })!;
        Assert.Equal(ready, emptied.before);
        Assert.Null(emptied.after.held_item);
        Assert.Equal(Ore, emptied.after.last_input_item);
        Assert.Null(facts.ObserveMachine(otherX, otherY, 31, other));
    }

    [Fact]
    public void StationaryRecheckSeesReadinessButDropsRemovedInstancesWithoutRescanning()
    {
        var facts = new ReceiverFacts();
        Assert.True(facts.BeginSample(5, 1, 0, 0, 900));
        var held = Empty with { held_item = Bar };
        facts.ObserveMachine(0, 1, 10, held);
        facts.ObserveMachine(1, 0, 10, Empty with { reference_id = 2 });
        Assert.False(facts.BeginSample(5, 1, 0, 0, 900));
        Assert.True(facts.IsTracked(0, 1, 1, held.qualified_item_id));
        Assert.False(facts.IsTracked(0, 1, 2, held.qualified_item_id));
        foreach (var (x, y) in facts.TrackedTiles)
        {
            if (x == 1) Assert.Null(facts.ObserveMachine(x, y, 11, null));
            else Assert.True(facts.ObserveMachine(x, y, 11, held with { ready_for_harvest = true })!.after.ready_for_harvest);
        }
        Assert.Equal((0, 1), Assert.Single(facts.TrackedTiles));
    }

    [Fact]
    public void GapsReplacementsAndScopeChangesNeverClaimACollection()
    {
        var facts = new ReceiverFacts();
        var loaded = Empty with { held_item = Bar, ready_for_harvest = true };
        facts.BeginSample(5, 1, 0, 0, 900);
        Assert.False(facts.ObserveMachine(0, 0, 1, loaded)!.before_known);
        Assert.False(facts.ObserveMachine(0, 0, 2, Empty with { reference_id = 9 })!.before_known);
        Assert.Null(facts.ObserveMachine(0, 0, 3, null));
        Assert.False(facts.ObserveMachine(0, 0, 4, loaded)!.before_known);
        facts.BeginSample(5, 1, Radius + 1, 0, 900);
        facts.BeginSample(5, 1, 0, 0, 910);
        Assert.False(facts.ObserveMachine(0, 0, 5, Empty)!.before_known);
        facts.BeginSample(6, 1, 0, 0, 910);
        Assert.Null(facts.ObserveMachine(0, 0, 6, loaded)!.before);
        facts.BeginSample(6, 2, 0, 0, 600);
        Assert.Null(facts.ObserveMachine(0, 0, 7, Empty)!.previous_game_tick);
    }

    [Theory]
    [InlineData(false, "shared")]
    [InlineData(true, "personal")]
    public void ShipmentWithdrawalAndReshipAreBinFactsEvenWithoutAMenu(bool personal, string scope)
    {
        var facts = new ReceiverFacts();
        var stamp = new BinStamp(123, personal, 1, 0);
        var first = facts.ObserveBin(stamp, 10, false, [])!;
        Assert.False(first.before_known);
        Assert.Equal(scope, first.bin_scope);
        Assert.Equal(0, first.pending_settlement_value);
        Assert.False(facts.NeedsBinRead(stamp, false));
        Assert.True(facts.NeedsBinRead(stamp, true));
        var opened = facts.ObserveBin(stamp, 11, true, [])!;
        Assert.True(opened.menu_opened);
        Assert.Empty(opened.slots);

        var item = new Shipment(Bar, 120);
        var full = stamp with { Count = 1, LastSlotChange = 2 };
        Assert.True(facts.NeedsBinRead(full, false));
        var deposit = facts.ObserveBin(full, 12, false, [item])!;
        Assert.True(deposit.before_known);
        Assert.Equal(120, deposit.pending_settlement_value);
        Assert.Equal(new SlotObservation(0, null, item), Assert.Single(deposit.slots));
        Assert.False(facts.NeedsBinRead(full, false));
        Assert.Null(facts.ObserveBin(full, 13, false, [item]));
        var undo = facts.ObserveBin(stamp with { LastSlotChange = 3 }, 14, false, [])!;
        Assert.Equal(new SlotObservation(0, item, null), Assert.Single(undo.slots));
        Assert.Equal(0, undo.pending_settlement_value);
        var resend = facts.ObserveBin(full with { LastSlotChange = 4 }, 15, false, [item])!;
        Assert.False(resend.menu_opened);
        Assert.Equal(120, resend.pending_settlement_value);
        Assert.Equal(deposit.reference_id, resend.reference_id);
        Assert.Equal(deposit.slots, resend.slots);
    }

    [Fact]
    public void BinBalancesKeepSlotQualityAndPriceVariantsAndDoNotCarryBetweenWallets()
    {
        var facts = new ReceiverFacts();
        var stamp = new BinStamp(123, false, 1, 3);
        var low = new Shipment(Bar with { stack = 2 }, 120);
        var high = new Shipment(Bar with { reference_id = 9, quality = 4 }, 240);
        var first = facts.ObserveBin(stamp, 10, true, [low, null, high])!;
        Assert.True(first.includes_all_occupied_slots);
        Assert.Equal(480, first.pending_settlement_value);
        Assert.Equal(new[] { 0, 2 }, first.slots.Select(s => s.slot_index));
        var reopened = facts.ObserveBin(stamp, 11, true, [low, null, high])!;
        Assert.True(reopened.includes_all_occupied_slots);
        Assert.All(reopened.slots, s => Assert.Equal(s.before, s.after));

        var replaced = stamp with { LastSlotChange = 2 };
        Assert.True(facts.NeedsBinRead(replaced, false));
        var changed = facts.ObserveBin(replaced, 12, false, [low, null, high with { unit_sell_to_store_price = null }])!;
        Assert.False(changed.includes_all_occupied_slots);
        Assert.Equal(high, Assert.Single(changed.slots).before);
        Assert.Null(changed.pending_settlement_value);
        var personal = facts.ObserveBin(replaced with { Personal = true }, 13, false, [null, null, high])!;
        Assert.False(personal.before_known);
        Assert.Equal(4, Assert.Single(personal.slots).after!.Value.item.quality);
        Assert.False(facts.ObserveBin(stamp with { Reference = 200, Personal = true }, 14, false, [low])!.before_known);
    }

    [Fact]
    public async Task ReceiverValuesSealThroughOriginalSessionWithoutASnapshotOrACashClaim()
    {
        var root = Directory.CreateTempSubdirectory("recorder-receivers-");
        try
        {
            var session = new RecordingSession(root.FullName, "fixture", "synthetic");
            var facts = new ReceiverFacts();
            session.Enqueue("machine_state_observed", new { game_tick = 31, location_id = "Farm",
                machine = facts.ObserveMachine(63, 15, 31, Empty with { held_item = Bar, minutes_until_ready = 120 }) });
            session.Enqueue("shipping_bin_observed", new { game_tick = 32, location_id = "Farm",
                bin = facts.ObserveBin(new(3, false, 1, 1), 32, false, [new Shipment(Bar, 120)]) });
            await session.FinalizeAsync("fixture");
            var events = File.ReadLines(session.EventPath).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            var machine = events[0].GetProperty("payload").GetProperty("machine");
            Assert.False(machine.GetProperty("before_known").GetBoolean());
            Assert.False(machine.GetProperty("after").GetProperty("ready_for_harvest").GetBoolean());
            var bin = events[1].GetProperty("payload").GetProperty("bin");
            Assert.Equal(120, bin.GetProperty("pending_settlement_value").GetInt64());
            Assert.False(bin.TryGetProperty("cash_received", out _));
            Assert.Equal(0, events[2].GetProperty("payload").GetProperty("snapshot_count").GetInt32());
        }
        finally
        {
            root.Delete(true);
        }
    }
}
