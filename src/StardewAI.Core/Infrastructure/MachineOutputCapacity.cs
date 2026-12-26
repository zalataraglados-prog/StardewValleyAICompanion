using System.Collections.Generic;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class MachineOutputCapacity
{
    public static PickupStack? Read(JsonElement machine, JsonElement output)
    {
        var quality = ReadNullableInt(output, "quality") ?? -1;
        if (!machine.TryGetProperty("held_item_stack_capacity", out var capacity))
            return new(quality, ReadNullableInt(output, "maximum_stack_size"));
        if (capacity.ValueKind != JsonValueKind.Object ||
            ReadNullableInt(capacity, "maximum_stack_size") is not int limit || limit <= 0 ||
            !capacity.TryGetProperty("stack_group", out var group) || group.ValueKind != JsonValueKind.String ||
            !capacity.TryGetProperty("compatible_slots", out var slots) || slots.ValueKind != JsonValueKind.Array)
            return null;
        var compatible = new HashSet<int>();
        foreach (var slot in slots.EnumerateArray())
            if (slot.ValueKind != JsonValueKind.Number || !slot.TryGetInt32(out var index) || index < 0 || !compatible.Add(index))
                return null;
        return new(quality, limit, group.GetString()!, compatible);
    }

    public static bool MayAccept(SnapshotEnvelope snapshot, JsonElement machine, JsonElement output)
    {
        if (output.ValueKind != JsonValueKind.Object || Read(machine, output) is not { } capacity)
            return false;
        var id = ReadString(output, "qualified_item_id");
        var quantity = ReadNullableInt(output, "stack");
        // Legacy projections lack native compatibility. Preserve the old single-pile
        // contract without authorizing a new split across unproven piles.
        if (capacity.CompatibleSlots is null)
            return PickupInventoryCapacity.MayAcceptItem(snapshot, id, ReadString(output, "item_id"),
                capacity.Quality < 0 ? 0 : capacity.Quality, quantity ?? 1);

        if (string.IsNullOrWhiteSpace(id) || quantity is not > 0 || capacity.Quality < 0 ||
            capacity.Limit is not int limit || DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int empty)
            return false;
        var free = (long)empty * limit;
        return free >= quantity || capacity.ExistingRoom(snapshot, id) is { } piles && free + piles.Room >= quantity;
    }
}
