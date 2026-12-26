namespace StardewAI.RuntimeTestHarness;

internal static class NativeCombatBudget
{
    public const int CombatTicks = 7200;
    public const int FoodTicks = 900;

    // Allow one full combat and meal across all interruptions of this action.
    // A reacquired target must not reset the parent's deadline.
    public static bool ParentTimedOut(int elapsed, int interrupted, int maximum) =>
        elapsed - Math.Min(interrupted, CombatTicks + FoodTicks) > maximum;
}
