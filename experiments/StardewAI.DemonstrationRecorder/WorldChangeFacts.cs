namespace StardewAI.DemonstrationRecorder;

// Keep object references only while matching the current event. The returned
// rows contain values, never live objects or lazy enumerators.
internal static class WorldChangeFacts
{
    internal sealed record Stack(string qualified_item_id, int quality, int stack);
    internal sealed record Change(Stack item, bool added, bool removed, int? old_size, int? new_size, int? slot_index_after);
    internal sealed record Slot(int slot_index, int stack);
    internal sealed record Balance(string qualified_item_id, int quality, long quantity, Slot[] slots);

    internal readonly record struct ChestMenu(object? Source, object? Context, object? Inventory);
    internal sealed record OpeningSlot(int slot_index, string qualified_item_id, int quality, int stack);

    internal static OpeningSlot[]? OpeningSlots<T>(ChestMenu current, ChestMenu previous,
        object chest, IEnumerable<T?> items, Func<T, Stack> read) where T : class
    {
        // ShowMenu replaces the menu after a transfer. The replacement already
        // contains the new balance, even when the inventory event is still pending.
        if (!ReferenceEquals(current.Source ?? current.Context, chest) ||
            current.Context is not null && !ReferenceEquals(current.Context, chest) ||
            !ReferenceEquals(current.Inventory, items) ||
            ReferenceEquals(previous.Source, chest) || ReferenceEquals(previous.Context, chest) ||
            ReferenceEquals(previous.Inventory, items))
            return null;

        var slots = new List<OpeningSlot>();
        int index = -1;
        foreach (var item in items)
        {
            index++;
            if (item is null) continue;
            var value = read(item);
            if (value.stack > 0) slots.Add(new(index, value.qualified_item_id, value.quality, value.stack));
        }
        return slots.ToArray();
    }

    internal static (Change[] Changes, Balance[] After) Chest<T>(
        IEnumerable<T> added, IEnumerable<T> removed, IEnumerable<(T Item, int Before, int After)> quantities,
        IEnumerable<T?> contents, Func<T, Stack> read) where T : class
    {
        // A removed stack can also have a size change to zero. Distinct
        // instances of the same item and quality are independent observations.
        var changes = new Dictionary<T, Change>(ReferenceEqualityComparer.Instance);
        Change Get(T item) => changes.TryGetValue(item, out var row)
            ? row : new(read(item), false, false, null, null, null);
        foreach (var item in added) changes[item] = Get(item) with { added = true };
        foreach (var item in removed) changes[item] = Get(item) with { removed = true };
        foreach (var (item, before, after) in quantities)
            changes[item] = Get(item) with { old_size = before, new_size = after };

        var affected = changes.Values.Select(c => (c.item.qualified_item_id, c.item.quality))
            .Distinct().ToDictionary(key => key, _ => new List<Slot>());
        int slot = -1;
        foreach (var item in contents)
        {
            slot++;
            if (item is null) continue;
            var stack = read(item);
            if (stack.stack <= 0) continue;
            if (changes.TryGetValue(item, out var change))
                changes[item] = change with { slot_index_after = slot };
            if (affected.TryGetValue((stack.qualified_item_id, stack.quality), out var slots))
                slots.Add(new(slot, stack.stack));
        }
        return (changes.Values.ToArray(), affected.Select(pair => new Balance(
            pair.Key.qualified_item_id, pair.Key.quality, pair.Value.Sum(s => (long)s.stack), pair.Value.ToArray())).ToArray());
    }

    internal static (string Kind, string? Node) Storage(string location, int x, int y,
        bool verifiedPlacement, string? sharedId)
    {
        static string Escape(string text) => text.Replace("%", "%25").Replace(":", "%3A");
        if (!string.IsNullOrWhiteSpace(sharedId)) return ("shared", "global:" + Escape(sharedId));
        if (!verifiedPlacement || string.IsNullOrWhiteSpace(location)) return ("unknown", null);
        return ("placed", $"chest:{Escape(location)}:{x},{y}");
    }

    // A visible item is one stack, not one stack per chunk. On removal
    // Debris.collect may already have detached it; never reconstruct it from the ID.
    internal static int? GroundQuantity(int? stack, bool removed, bool unitChunks, int chunks) =>
        stack is > 0 ? stack : stack is null && !removed && unitChunks && chunks > 0 ? chunks : null;
}
