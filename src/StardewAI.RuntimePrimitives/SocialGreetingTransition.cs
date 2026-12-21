using System;

namespace StardewAI.RuntimePrimitives
{
    public readonly struct SocialGreetingTransition
    {
        public int RewardDelta { get; }
        public int ConversationDelta { get; }
        public int Total => RewardDelta + ConversationDelta;
        public int FinalQuests { get; }

        private SocialGreetingTransition(int rewardDelta, int conversationDelta, int finalQuests)
        {
            RewardDelta = rewardDelta;
            ConversationDelta = conversationDelta;
            FinalQuests = finalQuests;
        }

        public static bool IsFinal(bool completed, int remaining, string? onlyName, string npc) =>
            !completed && remaining == 1 && !string.IsNullOrEmpty(npc) && onlyName == npc;

        // Vanilla 1.6.15: NotifyQuests precedes the conversation. Each award
        // independently applies the book, spouse truncation and friendship cap.
        public static SocialGreetingTransition Project(int before, int finalQuests, bool blessing,
            bool book, bool spouse, int cap, bool canGain)
        {
            var points = before;
            if (canGain)
            {
                for (var i = 0; i < finalQuests && points < 2729; i++)
                    points += Change(points, 100, book, spouse, cap);
            }
            return new SocialGreetingTransition(points - before,
                canGain ? Change(points, blessing ? 60 : 20, book, spouse, cap) : 0, finalQuests);
        }

        public static int Change(int points, int raw, bool book, bool spouse, int cap)
        {
            if (raw > 0 && book) raw = (int)(raw * 1.1f);
            if (spouse) raw = (int)(raw * 0.66f);
            return Math.Max(0, Math.Min(points + raw, cap)) - points;
        }

        public bool Matches(int? requested, int actual, int completedQuests, bool talkedAfter) =>
            requested == Total && actual == Total && completedQuests == FinalQuests &&
            (FinalQuests == 0 || talkedAfter);
    }
}
