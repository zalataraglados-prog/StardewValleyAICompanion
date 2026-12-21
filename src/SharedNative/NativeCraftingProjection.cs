using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using StardewValley;

namespace StardewAI.SharedNative;

internal static class NativeCraftingProjection
{
    // Both ends compare the serialized row, including its exact price evidence.
    private sealed record ConsumptionRow(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? source_node_id,
        int slot_index, string qualified_item_id, int amount, int unit_sale_price, long total_sale_value,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? sell_to_store_price);

    public static object Consumption(string? nodeId, int slot, Item item, int amount, bool quoteStore)
    {
        var unitSalePrice = Math.Max(0, item.salePrice());
        return new ConsumptionRow(nodeId, slot, item.QualifiedItemId, amount, unitSalePrice,
            (long)unitSalePrice * amount, quoteStore ? item.sellToStorePrice(-1L) : null);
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
