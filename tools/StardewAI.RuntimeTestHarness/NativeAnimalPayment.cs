using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeAnimalPayment
{
    public static bool Matches(TrainingExecutionRequest request, int money, int price, int capacity,
        HashSet<long> originalOccupants, IEnumerable<long> currentOccupants)
    {
        // The receipt identifies the new animal by difference from this same roster.
        return money == request.ExpectedMoneyBefore && price == request.Price && price >= 0 &&
            money >= price && money - price == request.ExpectedMoneyAfter &&
            capacity == request.ExpectedAnimalHomeCapacity && originalOccupants.Count < capacity &&
            originalOccupants.Count == request.ExpectedAnimalHomeOccupantCountBefore &&
            originalOccupants.SetEquals(currentOccupants);
    }
}
