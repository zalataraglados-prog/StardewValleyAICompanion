using System;
using System.Collections.Generic;
using System.Linq;

namespace StardewAI.Contracts.State;

/// <summary>Execution lookup only. Never substitute this key for a game ID in the save or reward APIs.</summary>
public static class QuestLogIdentity
{
    private const string DailyPrefix = "daily-log-v1/";
    public static bool IsDailyKey(string? id) => id?.StartsWith(DailyPrefix, StringComparison.Ordinal) == true;

    public static string? For(QuestProgressRef row)
    {
        if (!string.IsNullOrWhiteSpace(row.Id)) return row.Id;
        if (!row.DailyQuest || !row.Accepted || !row.CanAdvanceInLog() ||
            row.PerTypeFields is not { Available: true } fields ||
            !string.IsNullOrWhiteSpace(fields.UnsupportedSubtype)) return null;
        return Daily(row.RuntimeType, row.QuestType, row.DayQuestAccepted, fields.TargetNpc,
            row.RuntimeType == "SlayMonsterQuest" ? fields.MonsterName : fields.ItemId, fields.TargetCount);
    }

    // The board text, counters and days left may change while the same objective is in the log.
    public static string? Daily(string runtime, int type, int acceptedOn, string? npc, string? subject, int count)
    {
        if ((runtime, type) is not (("ItemDeliveryQuest", 3) or ("SlayMonsterQuest", 4)
            or ("FishingQuest", 7) or ("ResourceCollectionQuest", 10)) ||
            acceptedOn < 0 || count <= 0 || string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(subject))
            return null;

        return FormattableString.Invariant($"{DailyPrefix}{acceptedOn}/{runtime}/{count}/{Uri.EscapeDataString(npc!)}/{Uri.EscapeDataString(subject!)}");
    }

    public static QuestProgressRef? Find(IEnumerable<QuestProgressRef> rows, string? id, string? runtime)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var matches = rows.Where(row => row is not null && row.RuntimeType == runtime && For(row) == id)
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
