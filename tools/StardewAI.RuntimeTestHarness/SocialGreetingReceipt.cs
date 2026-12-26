using StardewAI.Contracts.Training;
using StardewAI.RuntimePrimitives;
using System.Globalization;

namespace StardewAI.RuntimeTestHarness;

internal static class SocialGreetingReceipt
{
    // The common social receipt already records the speaker. Only append
    // observed changes to other rows, never another copy of the reward.
    internal static void Append(TrainingExecutionResult result, SocialGreetingTransition talk,
        (string Id, bool Present)[] completed, IReadOnlyDictionary<string, int> before,
        Func<string, int?> readAfter)
    {
        result.ObservedEffect += FormattableString.Invariant(
            $";socialize_quests_completed={completed.Length};quest_friendship_delta={talk.RewardDelta};conversation_delta={talk.ConversationDelta}");
        if (completed.Length == 1)
        {
            result.QuestFamily = "ordinary_quest";
            result.QuestId = completed[0].Id;
            result.QuestPresentBefore = true;
            result.QuestPresentAfter = completed[0].Present;
            result.QuestCompletedBefore = false;
            result.QuestCompletedAfter = true;
        }
        var changes = result.ChangedFacts.ToList();
        foreach (var quest in completed)
            changes.Add(new SimulatedFactChange { Path = "quests.active." + quest.Id + ".completed",
                Before = "false", After = "true" });
        foreach (var (name, points) in before)
            if (name != result.SocialNpcName && readAfter(name) is int after && after != points)
                changes.Add(new SimulatedFactChange { Path = "npcs.friendships." + name + ".points",
                    Before = points.ToString(CultureInfo.InvariantCulture),
                    After = after.ToString(CultureInfo.InvariantCulture) });
        result.ChangedFacts = changes.ToArray();
    }
}
