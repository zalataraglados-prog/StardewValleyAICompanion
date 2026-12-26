using StardewAI.RuntimePrimitives;
using StardewValley;
using StardewValley.Quests;

namespace StardewAI.SharedNative;

internal static class NativeSocialGreeting
{
    // Keep the actual objects across checkAction: the journal can remove a
    // completed quest. Never reload objectives to infer progress.
    internal static SocializeQuest[] Pending(Farmer player) =>
        player.questLog.OfType<SocializeQuest>().Where(q => q.GetType() == typeof(SocializeQuest) &&
            !q.completed.Value && q.whoToGreet.Count == 1).ToArray();

    internal static bool IsFinal(SocializeQuest quest, string name) =>
        SocialGreetingTransition.IsFinal(quest.completed.Value, quest.whoToGreet.Count,
            quest.whoToGreet.Count == 1 ? quest.whoToGreet[0] : null, name);

    internal static SocialGreetingTransition Project(NPC npc, Farmer player, int before, int finalQuests) =>
        SocialGreetingTransition.Project(before, finalQuests, player.hasBuff("statue_of_blessings_4"),
            player.stats.Get("Book_Friendship") != 0, npc.Equals(player.getSpouse()), Cap(npc), CanGain(npc, player));

    internal static int Change(NPC npc, Farmer player, int before, int raw) =>
        raw > 0 && !CanGain(npc, player) ? 0 :
            SocialGreetingTransition.Change(before, raw, player.stats.Get("Book_Friendship") != 0,
                npc.Equals(player.getSpouse()), Cap(npc));

    private static bool CanGain(NPC npc, Farmer player) =>
        !(npc.SpeaksDwarvish() && !player.canUnderstandDwarves) && !npc.isDivorcedFrom(player);

    private static int Cap(NPC npc) =>
        (Utility.GetMaximumHeartsForCharacter(npc) + 1) * NPC.friendshipPointsPerHeartLevel - 1;
}
