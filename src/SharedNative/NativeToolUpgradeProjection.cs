using System.Linq;
using StardewValley;

namespace StardewAI.SharedNative;

internal static class NativeToolUpgradeProjection
{
    // ShopMenu.ConsumeTradeItem uses ReduceId, which walks this same live index.
    public static object[] TradeStacks(Farmer player, string qualifiedId) =>
        player.Items.GetById(qualifiedId).Select(item => new
        {
            slot_index = player.Items.IndexOf(item),
            stack = item.Stack
        }).ToArray();
}
