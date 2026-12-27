using StardewAI.Contracts.State;
using StardewValley.Quests;

namespace StardewAI.SharedNative;

internal static class NativeQuestProgress
{
    internal static bool IsActive(Quest quest) =>
        (quest.accepted.Value || quest.GetType().Assembly == typeof(Quest).Assembly) &&
        QuestProgressRef.IsActiveLogEntry(quest.id.Value, quest.GetType().Name, quest.questType.Value,
            quest.accepted.Value, quest.completed.Value, quest.destroy.Value, quest.dailyQuest.Value);
}
