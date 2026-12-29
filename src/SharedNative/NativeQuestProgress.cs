using StardewAI.Contracts.State;
using StardewValley.Quests;

namespace StardewAI.SharedNative;

internal static class NativeQuestProgress
{
    internal static string? LogIdentity(Quest quest)
    {
        if (!string.IsNullOrWhiteSpace(quest.id.Value)) return quest.id.Value;
        if (!quest.dailyQuest.Value || !quest.accepted.Value ||
            quest.GetType().Assembly != typeof(Quest).Assembly) return null;

        string? Daily(string? npc, string? subject, int count) =>
            QuestLogIdentity.Daily(quest.GetType().Name, quest.questType.Value,
                quest.dayQuestAccepted.Value, npc, subject, count);

        return quest switch
        {
            ItemDeliveryQuest q => Daily(q.target.Value, q.ItemId.Value, q.number.Value),
            SlayMonsterQuest q => Daily(q.target.Value, q.monsterName.Value, q.numberToKill.Value),
            FishingQuest q => Daily(q.target.Value, q.ItemId.Value, q.numberToFish.Value),
            ResourceCollectionQuest q => Daily(q.target.Value, q.ItemId.Value, q.number.Value),
            _ => null
        };
    }

    internal static bool IsActive(Quest quest) =>
        (quest.accepted.Value || quest.GetType().Assembly == typeof(Quest).Assembly) &&
        QuestProgressRef.IsActiveLogEntry(quest.id.Value, quest.GetType().Name, quest.questType.Value,
            quest.accepted.Value, quest.completed.Value, quest.destroy.Value, quest.dailyQuest.Value);
}
