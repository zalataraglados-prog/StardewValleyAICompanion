using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.SharedNative;
using StardewValley;
using StardewValley.Quests;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static T[] MatchingQuests<T>(TrainingExecutionRequest request) where T : Quest =>
        string.IsNullOrWhiteSpace(request.QuestId) ? Array.Empty<T>() :
        Game1.player.questLog.OfType<T>().Where(q => q.GetType().Name == request.QuestRuntimeType &&
            NativeQuestProgress.LogIdentity(q) == request.QuestId).Take(2).ToArray();

    private static T? FindLiveQuest<T>(TrainingExecutionRequest request) where T : Quest
    {
        var matches = MatchingQuests<T>(request);
        if (matches.Length != 1) return null;
        var quest = matches[0];
        return quest.dailyQuest.Value && !NativeQuestProgress.IsActive(quest) ? null : quest;
    }

    private static bool TryReadQuestAfter<T>(TrainingExecutionRequest request,
        TrainingExecutionResult result, out T? quest) where T : Quest
    {
        var matches = MatchingQuests<T>(request);
        quest = matches.Length == 1 ? matches[0] : null;
        // Gathering, catching and slaying precede reporting to the NPC. A lost anonymous
        // match cannot certify all remaining items, fish or kills.
        if (quest is not null || (matches.Length == 0 && !QuestLogIdentity.IsDailyKey(request.QuestId)))
            return true;

        result.Status = "blocked";
        result.PrimitiveVerificationStatus = "observed_mismatch";
        result.BlockReasons = result.BlockReasons.Append("quest_log_identity_unverified_after_action")
            .Distinct(StringComparer.Ordinal).ToArray();
        return false;
    }
}
