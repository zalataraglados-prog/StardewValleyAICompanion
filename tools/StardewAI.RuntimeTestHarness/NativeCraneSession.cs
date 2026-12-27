namespace StardewAI.RuntimeTestHarness;

internal static class NativeCraneSession
{
    // The theater uses the callback overload of createQuestionDialogue, not a question key.
    public static bool OwnsQuestion(object? opened, object current, object theater, Delegate? callback) =>
        ReferenceEquals(opened, current) && callback is not null && ReferenceEquals(callback.Target, theater) &&
        callback.Method.Name == "tryToStartCraneGame" && callback.GetInvocationList().Length == 1;

    public static bool OwnsRewards(object? game, object? context, object? opened, object current) =>
        game is not null && ReferenceEquals(game, context) && ReferenceEquals(opened, current);

    public static bool MatchesRewards(
        Dictionary<(string Id, int Quality), int> expected,
        Dictionary<(string Id, int Quality), int> before,
        Dictionary<(string Id, int Quality), int> after,
        IEnumerable<(string Id, int Quality, int Stack)> remaining,
        int transferred)
    {
        var outstanding = new Dictionary<(string Id, int Quality), int>(expected);
        // Native GameLogic offers one getOne() copy for each collected prize.
        foreach (var item in remaining)
        {
            var key = (item.Id, item.Quality);
            if (item.Stack != 1 || !outstanding.TryGetValue(key, out var count) || count == 0)
                return false;
            outstanding[key] = count - 1;
        }
        return outstanding.Values.Sum() == transferred &&
            outstanding.All(pair => after.GetValueOrDefault(pair.Key) - before.GetValueOrDefault(pair.Key) == pair.Value);
    }
}
