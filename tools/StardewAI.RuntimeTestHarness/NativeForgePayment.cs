using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeForgePayment
{
    public static bool Matches(TrainingExecutionRequest request, int cost, int shards, long timesEnchanted,
        string? startingStacks, string? currentStacks)
    {
        if (cost != request.ForgeShardCost || shards != request.ForgeShardCountBefore || shards < cost ||
            timesEnchanted != request.TimesEnchantedBefore)
            return false;

        // Unforging returns shards; it doesn't spend from the player's ID index.
        if (request.ForgeOperation.StartsWith("unforge_", StringComparison.Ordinal))
            return cost == 0;

        return cost > 0 && currentStacks is not null && startingStacks == currentStacks &&
            (request.ForgeShardStacksJson is null || request.ForgeShardStacksJson == currentStacks);
    }
}
