using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeClubSession
{
    // CalicoJack increments the counter in its constructor. Slots increments on spin.
    public static bool CanPlay(TrainingExecutionRequest request, int coins, int rounds) =>
        request.CalicoClubCoinsBefore == coins && request.CalicoTimesPlayedSeed == rounds + 1;

    public static bool IsDealtRound(TrainingExecutionRequest request, object? opened, object? current,
        int coins, int rounds) =>
        opened is not null && ReferenceEquals(opened, current) &&
        request.CalicoClubCoinsBefore == coins && request.CalicoTimesPlayedSeed == rounds;

    public static bool CanSpin(TrainingExecutionRequest request, object? opened, object? current,
        int coins, int spins, bool spinning) =>
        opened is not null && ReferenceEquals(opened, current) && !spinning &&
        request.SlotsClubCoinsBefore == coins && request.SlotsTimesPlayedBefore == spins;
}
