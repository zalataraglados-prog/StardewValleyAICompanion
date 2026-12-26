using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed class NativeCombatBudgetTests
{
    [Theory]
    [InlineData(300, 0, false)]
    [InlineData(301, 0, true)]
    [InlineData(420, 120, false)]
    [InlineData(421, 120, true)]
    [InlineData(8400, 8100, false)]
    [InlineData(8401, 8401, true)]
    public void CombatPausesWorkButCannotSuspendItForever(int elapsed, int interrupted, bool expired)
    {
        Assert.Equal(expired, NativeCombatBudget.ParentTimedOut(elapsed, interrupted, 300));
    }

    [Theory]
    [InlineData("Mining.Combat", "mine", "CompleteCombatMonsterBlocked")]
    [InlineData("Volcano.Combat", "volcano", "CompleteVolcanoCombatBlocked")]
    public void WaitingForFoodCannotBypassCombatDeadline(string file, string location, string complete)
    {
        var combat = RuntimeHarnessSources.LoadFile($"ModEntry.{file}.cs");
        var deadline = combat.IndexOf("++active.ElapsedTicks > active.MaxTicks", StringComparison.Ordinal);
        var check = combat.IndexOf($"EmergencyCombatFoodNeeded({location})", StringComparison.Ordinal);
        Assert.True(deadline >= 0 && deadline < check);
        Assert.Contains(complete, combat[deadline..check], StringComparison.Ordinal);

        var food = RuntimeHarnessSources.LoadFile("ModEntry.Mining.CombatRecovery.cs");
        Assert.Contains($"ReferenceEquals({location}.Pending, active.CombatOwner)", food, StringComparison.Ordinal);
        Assert.Contains($"{complete}({location},", food, StringComparison.Ordinal);
    }

    [Fact]
    public void EatConfirmationIsDeliveredToTheNativeQuestionOnly()
    {
        var normal = RuntimeHarnessSources.LoadFile("ModEntry.Mining.Consumable.cs");
        var emergency = RuntimeHarnessSources.LoadFile("ModEntry.Mining.CombatRecovery.cs");
        Assert.Contains("TryConfirmNativeEatPrompt(prompt, active.FoodSlotIndex)", normal, StringComparison.Ordinal);
        Assert.Contains("TryConfirmNativeEatPrompt(prompt, active.SlotIndex)", emergency, StringComparison.Ordinal);
        Assert.Contains("Game1.currentLocation.lastQuestionKey != \"Eat\"", normal, StringComparison.Ordinal);
        Assert.Contains("response.responseKey == \"Yes\" && response.hotkey == yes", normal, StringComparison.Ordinal);
        Assert.Contains("prompt.receiveKeyPress(yes)", normal, StringComparison.Ordinal);
        Assert.DoesNotContain("SButton.Y", normal + emergency, StringComparison.Ordinal);
    }
}
