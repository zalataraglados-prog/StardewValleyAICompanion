using System;
using System.Collections.Generic;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal readonly record struct PickupStack(
    int Quality, int? Limit = null, string Group = "", HashSet<int>? CompatibleSlots = null)
{
    public (long Room, int? Limit)? ExistingRoom(SnapshotEnvelope snapshot, string id,
        List<(int Slot, int Space, string Group)>? piles = null)
    {
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory_capacity")) ||
            ReadStateFieldValue(snapshot, "player", "inventory_capacity") is not { ValueKind: JsonValueKind.Object } capacity ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } inventory)
            return null;
        var limit = Limit;
        long room = 0;
        var size = ReadNullableInt(capacity, "max_items");
        var seen = new HashSet<int>();
        foreach (var item in inventory.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) return null;
            if (ReadBool(item, "is_empty")) continue;
            if (ReadNullableInt(item, "slot_index") is not int slot || slot < 0) return null;
            if (slot >= size) continue;
            var itemId = ReadString(item, "qualified_item_id");
            if (!seen.Add(slot) || string.IsNullOrWhiteSpace(itemId)) return null;
            if (itemId != id || CompatibleSlots is not null && !CompatibleSlots.Contains(slot)) continue;
            // The machine row may be cached. A different variant in the same slot
            // must not inherit an earlier native canStackWith result.
            if (CompatibleSlots is not null && ReadString(item, "stack_group") != Group) continue;
            if (ReadNullableInt(item, "quality") is not int grade) return null;
            if (grade != Quality) continue;
            if (ReadNullableInt(item, "stack") is not int stack || stack <= 0 ||
                ReadNullableInt(item, "maximum_stack_size") is not int max || max < stack ||
                limit.HasValue && limit != max) return null;
            room += max - stack;
            if (max > stack) piles?.Add((slot, max - stack, ReadString(item, "stack_group")));
            limit = max;
        }
        if (ReadNullableInt(capacity, "occupied_item_stacks") is int occupied && seen.Count != occupied)
            return null;
        return (room, limit);
    }
}

internal static class PickupInventoryCapacity
{
    internal static bool MayAcceptDebris(SnapshotEnvelope snapshot, JsonElement debris) =>
        MayAcceptItem(snapshot, ReadString(debris, "qualified_item_id"), ReadString(debris, "item_id"),
            ReadInt(debris, "item_quality"));

    internal static bool MayAcceptItem(
        SnapshotEnvelope snapshot, string qualifiedItemId, string itemId, int quality, int quantity = 1)
    {
        var normalizedQualifiedId = !string.IsNullOrWhiteSpace(qualifiedItemId)
            ? qualifiedItemId
            : string.IsNullOrWhiteSpace(itemId)
                ? string.Empty
                : itemId.StartsWith("(O)", StringComparison.OrdinalIgnoreCase) ? itemId : "(O)" + itemId;
        if (quantity <= 0 || string.IsNullOrWhiteSpace(normalizedQualifiedId))
        {
            return false;
        }

        var capacity = ReadStateFieldValue(snapshot, "player", "inventory_capacity");
        if (capacity.HasValue && capacity.Value.ValueKind == JsonValueKind.Object)
        {
            if (ReadBool(capacity.Value, "has_empty_slot") == true ||
                ReadInt(capacity.Value, "empty_slots") > 0)
            {
                return true;
            }
        }

        var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
        if (!inventory.HasValue || inventory.Value.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in inventory.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (ReadBool(item, "is_empty") == true || string.IsNullOrWhiteSpace(ReadString(item, "qualified_item_id")))
            {
                return true;
            }

            if (string.Equals(ReadString(item, "qualified_item_id"), normalizedQualifiedId, StringComparison.OrdinalIgnoreCase) &&
                ReadInt(item, "quality") == quality &&
                (long)ReadInt(item, "stack") + quantity <= ReadInt(item, "maximum_stack_size"))
            {
                return true;
            }
        }

        return false;
    }
}
