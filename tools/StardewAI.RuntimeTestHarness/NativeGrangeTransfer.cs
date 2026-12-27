using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeGrangeTransfer
{
    public static bool OwnsMenu(object festival, Delegate? change) =>
        change is not null && ReferenceEquals(change.Target, festival) &&
        change.Method.Name == "onGrangeChange" && change.GetInvocationList().Length == 1;

    // Shift takes half on a right click and auto-transfers a removed exhibit.
    public static bool SinglePieceInput(bool placing, int count, bool shift) =>
        placing ? count > 0 && (!shift || count <= 2) : count == 1 && !shift;

    public static bool MatchesValuation(TrainingExecutionRequest request, int quality, int price, int points) =>
        quality == request.GrangeItemQuality && price == request.GrangeActualSellPrice &&
        points == request.GrangeItemPoints;

    public static bool MatchesSlot(object? expected, object? current, int? stack, int? expectedStack) =>
        expectedStack == 0 ? current is null :
        expectedStack > 0 && expected is not null && ReferenceEquals(expected, current) && stack == expectedStack;
}
