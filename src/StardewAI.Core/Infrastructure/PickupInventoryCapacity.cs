using System;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class PickupInventoryCapacity
{
    internal static bool MayAcceptDebris(SnapshotEnvelope snapshot, JsonElement debris) =>
        MayAcceptItem(snapshot, ReadString(debris, "qualified_item_id"), ReadString(debris, "item_id"),
            ReadInt(debris, "item_quality"));

    internal static bool MayAcceptItem(SnapshotEnvelope snapshot, string qualifiedItemId, string itemId, int quality)
    {
        var normalizedQualifiedId = !string.IsNullOrWhiteSpace(qualifiedItemId)
            ? qualifiedItemId
            : string.IsNullOrWhiteSpace(itemId)
                ? string.Empty
                : itemId.StartsWith("(O)", StringComparison.OrdinalIgnoreCase) ? itemId : "(O)" + itemId;
        if (string.IsNullOrWhiteSpace(normalizedQualifiedId))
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
                ReadInt(item, "stack") < ReadInt(item, "maximum_stack_size"))
            {
                return true;
            }
        }

        return false;
    }
}
