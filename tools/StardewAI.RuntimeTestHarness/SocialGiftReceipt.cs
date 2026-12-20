using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class SocialGiftReceipt
{
    internal static void AppendSlotChanges(List<SimulatedFactChange> changedFacts, TrainingExecutionResult result)
    {
        if (result.SocialGiftSlotBefore is not int slot)
            return;

        var prefix = $"player.inventory[{slot}].";
        if (result.SocialGiftStackBefore is int before && before != result.SocialGiftStackAfter)
            changedFacts.Add(new SimulatedFactChange
            {
                Path = prefix + "stack",
                Before = before.ToString(),
                After = result.SocialGiftStackAfter?.ToString() ?? "null"
            });

        if (!string.IsNullOrWhiteSpace(result.SocialGiftItemIdBefore) &&
            result.SocialGiftItemIdBefore != result.SocialGiftItemIdAfter)
            changedFacts.Add(new SimulatedFactChange
            {
                Path = prefix + "qualified_item_id",
                Before = result.SocialGiftItemIdBefore,
                After = result.SocialGiftItemIdAfter
            });
    }
}
