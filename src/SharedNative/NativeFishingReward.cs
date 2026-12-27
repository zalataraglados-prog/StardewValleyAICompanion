using StardewValley;

namespace StardewAI.SharedNative;

internal static class NativeFishingReward
{
    // Read the current player slots for each projection or live click. A reward must fit in one slot.
    internal static bool CanAcceptWholeItem(Item item)
    {
        if (item.IsRecipe || item.QualifiedItemId is
            "(O)73" or "(O)930" or "(O)102" or "(O)326" or
            "(O)434" or "(O)858" or "(O)GoldCoin")
        {
            return true;
        }

        var maxItems = Math.Min(
            Game1.player.maxItems.Value,
            Game1.player.Items.Count);
        for (var slotIndex = 0; slotIndex < maxItems; slotIndex++)
        {
            var inventoryItem = Game1.player.Items[slotIndex];
            if (inventoryItem is null ||
                inventoryItem.canStackWith(item) &&
                inventoryItem.Stack + item.Stack <=
                inventoryItem.maximumStackSize())
            {
                return true;
            }
        }

        return false;
    }
}
