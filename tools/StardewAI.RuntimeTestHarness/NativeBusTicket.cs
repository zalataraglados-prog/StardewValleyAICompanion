namespace StardewAI.RuntimeTestHarness;

internal static class NativeBusTicket
{
    public static bool CanConfirm(int? quotedFare, int startFare, int startMoney, int liveFare, int money) =>
        startFare >= 0 && (quotedFare is null || quotedFare == startFare) &&
        liveFare == startFare && money == startMoney && money >= liveFare;

    public static bool MatchesPayment(int fare, int before, int after) =>
        fare >= 0 && before >= fare && after == before - fare;

    // answerDialogue runs synchronously, but tryOutro leaves the question visible
    // during the native pause and shrink animation. Never click it a second time.
    public static bool IsClosingQuestion(object? original, object current, bool transitioning, bool opening) =>
        ReferenceEquals(original, current) && transitioning && !opening;
}
