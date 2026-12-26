namespace StardewAI.DemonstrationRecorder;

// One recording, one observed location. Only detached values survive a callback.
internal sealed class ReceiverFacts
{
    internal const int Radius = 2;
    internal readonly record struct Stack(long reference_id, string qualified_item_id, int quality, int stack);
    internal readonly record struct Machine(long reference_id, string qualified_item_id,
        Stack? last_input_item, string? last_output_rule_id, Stack? held_item,
        int minutes_until_ready, bool ready_for_harvest);
    internal sealed record MachineChange(int tile_x, int tile_y, long? previous_game_tick, Machine? before, Machine after)
    {
        public bool before_known => before.HasValue;
    }

    private readonly Dictionary<(int X, int Y), (long Tick, Machine Value)> machines = new();
    private (long Location, uint Day)? scope;
    private (int X, int Y, int Time)? lastLocal;

    internal IEnumerable<(int X, int Y)> TrackedTiles => machines.Keys;
    internal bool IsTracked(int x, int y, long id, string qualifiedId) =>
        machines.TryGetValue((x, y), out var sample) && sample.Value.reference_id == id &&
        sample.Value.qualified_item_id == qualifiedId;

    internal bool BeginSample(long location, uint day, int x, int y, int time)
    {
        if (scope != (location, day))
        {
            scope = (location, day);
            machines.Clear();
            lastLocal = null;
            bin = null;
            contents = Array.Empty<Shipment?>();
        }
        if (lastLocal == (x, y, time)) return false;
        lastLocal = (x, y, time);
        // Leaving observation range is not evidence that a machine was emptied.
        foreach (var key in machines.Keys)
            if (Math.Abs(key.X - x) > Radius || Math.Abs(key.Y - y) > Radius)
                machines.Remove(key);
        return true;
    }

    internal MachineChange? ObserveMachine(int x, int y, long tick, Machine? current)
    {
        var tile = (x, y);
        if (current is not { } value)
        {
            machines.Remove(tile);
            return null;
        }
        bool known = IsTracked(x, y, value.reference_id, value.qualified_item_id);
        var old = known ? machines[tile] : default;
        machines[tile] = (tick, value);
        if (known && old.Value == value) return null;
        return new(x, y, known ? old.Tick : null, known ? old.Value : null, value);
    }

    internal readonly record struct BinStamp(long Reference, bool Personal, long LastSlotChange, int Count);
    internal readonly record struct Shipment(Stack item, int? unit_sell_to_store_price);
    internal sealed record SlotObservation(int slot_index, Shipment? before, Shipment? after);
    internal sealed record BinObservation(long reference_id, string bin_scope, bool menu_opened,
        long? previous_game_tick, SlotObservation[] slots, long? pending_settlement_value)
    {
        public bool before_known => previous_game_tick.HasValue;
        public bool includes_all_occupied_slots => menu_opened || !before_known;
    }

    private BinStamp? bin;
    private long binTick;
    private Shipment?[] contents = Array.Empty<Shipment?>();

    internal bool NeedsBinRead(BinStamp stamp, bool opened) => opened || bin != stamp;

    internal BinObservation? ObserveBin(BinStamp stamp, long tick, bool opened, Shipment?[] slots)
    {
        bool known = bin is { } old && old.Reference == stamp.Reference && old.Personal == stamp.Personal;
        var previous = known ? contents : Array.Empty<Shipment?>();
        var changes = new List<SlotObservation>();
        long? pending = 0;
        for (int i = 0; i < Math.Max(previous.Length, slots.Length); i++)
        {
            var before = i < previous.Length ? previous[i] : null;
            var after = i < slots.Length ? slots[i] : null;
            if (after is { } entry)
                pending += (long)entry.item.stack * entry.unit_sell_to_store_price;
            // A menu opening also gives a complete baseline of occupied slots.
            if (before != after || (opened && after.HasValue)) changes.Add(new(i, before, after));
        }
        long? previousTick = known ? binTick : null;
        bin = stamp;
        contents = slots;
        binTick = tick;
        if (known && !opened && changes.Count == 0) return null;
        return new(stamp.Reference, stamp.Personal ? "personal" : "shared", opened,
            previousTick, changes.ToArray(), pending);
    }
}
