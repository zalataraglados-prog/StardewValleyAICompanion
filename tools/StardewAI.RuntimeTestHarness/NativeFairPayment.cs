using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeFairPayment
{
    // The entrance fee and the reward delta share the same pre-game observation.
    public static bool Matches(TrainingExecutionRequest request, string question, int tile, int money, int score, int luck) =>
        question switch
        {
            "fishingGame" => tile is 503 or 504 && money == request.FairFishingMoneyBefore &&
                score == request.FairFishingFestivalScoreBefore,
            "slingshotGame" => tile is 501 or 502 && money == request.FairSlingshotMoneyBefore &&
                score == request.FairSlingshotFestivalScoreBefore,
            "wheelBet" => tile is 308 or 309 && score == request.FairWheelFestivalScoreBefore &&
                luck == request.FairWheelLuckLevel,
            _ => false
        };

    // Event.answerDialogue dispatches by index, not by the response key.
    public static bool IsBoundResponse(object? opened, object current, string question, int index) =>
        ReferenceEquals(opened, current) && (question, index) is ("fishingGame" or "slingshotGame", 0) or ("wheelBet", 1);

    public static bool IsBoundWager(object? opened, object current, bool green, Delegate? callback, Delegate expected) =>
        ReferenceEquals(opened, current) && green && expected.Equals(callback);
}
