using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeCommunityCenterClaim
{
    public static bool RouteMatches(string expected, bool joja, bool completed) =>
        !joja && expected == (completed ? "community_center_locked" : "undecided");

    // JunimoNoteMenu charges the page's ingredient stack, not the world data row.
    public static bool VaultPriceMatches(TrainingExecutionRequest request, int bundleId,
        int requiredSlots, bool complete, int price, int money) =>
        request.BundleId == bundleId && requiredSlots == 1 && !complete &&
        price > 0 && price == request.Price && money >= price &&
        money == request.ExpectedMoneyBefore && money - price == request.ExpectedMoneyAfter;

    // InventoryMenu.leftClick indexes by component name. The grab callback clears
    // reward eligibility before the game attempts to add the item to the backpack.
    public static bool CanGrab(int slot, string? componentName, bool canFit, bool rewardStillAvailable) =>
        rewardStillAvailable && canFit && slot >= 0 &&
        int.TryParse(componentName, out var clicked) && clicked == slot;
}
