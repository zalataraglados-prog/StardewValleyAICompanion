using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeGeodePayment
{
    public static bool InputMatches(TrainingExecutionRequest request, string id, int quality, int stack) =>
        id == request.GeodeQualifiedItemId && quality == request.GeodeInputQuality &&
        stack > 0 && stack == request.GeodeStackBefore;

    public static bool CanPay(TrainingExecutionRequest request, int money, int freeSlots, bool pickedUp)
    {
        // InventoryMenu lifts the entire stack. The temporary vacancy is needed
        // for its remainder unless startGeodeCrack consumes the last piece.
        var originalFree = freeSlots - (pickedUp ? 1 : 0);
        return request.GeodePriceGold == 25 && money >= 25 && money == request.GeodeMoneyBefore &&
            originalFree >= 0 && originalFree == request.GeodeFreeSlotsBefore &&
            (originalFree > 0 || request.GeodeStackBefore == 1);
    }
}
