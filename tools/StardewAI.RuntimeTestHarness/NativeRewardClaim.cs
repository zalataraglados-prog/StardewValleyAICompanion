using StardewAI.Contracts.State;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeRewardClaim
{
    public static bool CanClaimMastery(MasteryClaimProjectionRef live, MasteryClaimOptionRef option) =>
        live.ServiceStatus == "ready" && live.CurrentLocationMatches && live.MenuClear &&
        live.AllBaseSkillsLevelTen && live.UnspentMasteryLevels > 0 && !option.Claimed && option.Claimable;

    public static bool GuildCallback(Type guildType, Delegate? callback, string method) =>
        callback is not null && callback.GetInvocationList().Length == 1 &&
        callback.Method.DeclaringType?.DeclaringType == guildType &&
        callback.Method.Name.StartsWith("<" + method + ">", StringComparison.Ordinal);

    public static bool GuildItemMatches(AdventureGuildRewardGoalRef goal, int index, string id, string? type,
        int stack, int quality, bool special) =>
        index == goal.RewardItemSpecialVariable && id == goal.RewardItemId && type == goal.RewardItemRuntimeType &&
        stack == goal.RewardItemStack && quality == goal.RewardItemQuality && special == goal.RewardItemSpecialItem;
}
