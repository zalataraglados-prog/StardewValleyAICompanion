namespace StardewAI.RuntimeTestHarness;

internal static class NativeMoviePayment
{
    public static bool TicketsMatch(int original, int current, bool inviting) =>
        original >= (inviting ? 2 : 1) && current == original;

    public static bool InvitationMatches(string guest, string? invited, bool fulfilled,
        bool firstInviter, bool concession) =>
        guest == "__alone__"
            ? !concession && invited is null
            : guest == invited && firstInviter && fulfilled == concession;

    public static bool ConcessionMatches(int quote, int price, int itemPrice, int before, int current) =>
        quote > 0 && price == quote && itemPrice == quote && current == before && current >= quote;
}
