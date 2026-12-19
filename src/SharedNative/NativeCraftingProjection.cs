using System;
using System.Collections.Generic;
using StardewValley;

namespace StardewAI.SharedNative;

internal static class NativeCraftingProjection
{
    // Both ends compare the serialized row, including its exact price evidence.
    public static object WorkbenchConsumption(string nodeId, int slot, Item item, int amount)
    {
        var unitSalePrice = Math.Max(0, item.salePrice());
        return new
        {
            source_node_id = nodeId,
            slot_index = slot,
            qualified_item_id = item.QualifiedItemId,
            amount,
            unit_sale_price = unitSalePrice,
            total_sale_value = (long)unitSalePrice * amount
        };
    }

    // Use the reverse-slot recipe projection. A partly consumed stack still occupies a slot.
    public static bool OutputFits(IList<Item?> inventory, int[] remaining, Item output)
    {
        if (remaining.Length != inventory.Count || output.Stack <= 0)
            return false;

        for (var slot = 0; slot < inventory.Count; slot++)
        {
            var item = inventory[slot];
            if (remaining[slot] == 0 ||
                (item is not null && remaining[slot] > 0 && item.canStackWith(output) &&
                    item.maximumStackSize() - remaining[slot] >= output.Stack))
                return true;
        }
        return false;
    }
}
