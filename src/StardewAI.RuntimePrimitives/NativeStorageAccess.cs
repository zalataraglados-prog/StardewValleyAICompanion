using System.Collections.Generic;
using StardewAI.SharedNative;

namespace StardewAI.RuntimePrimitives
{
    public static class NativeStorageAccess
    {
        public static bool CanUseUnownedWoodenFarmChest(
            long ownerId, long actorId, string qualifiedItemId,
            bool isStandaloneMainPlayer, bool isOrdinaryFarmChest,
            IEnumerable<long> savePlayerIds) =>
            OrdinaryChestAccess.CanUseUnownedWoodenFarmChest(
                ownerId, actorId, qualifiedItemId, isStandaloneMainPlayer, isOrdinaryFarmChest, savePlayerIds);
    }
}
