namespace StardewAI.RuntimeTestHarness;

internal readonly record struct SocialDialogueReceipt(int? Count, string Key)
{
    // The native getter creates and fills the daily cache on a miss. Observe only
    // materialized stacks, including an empty temporary stack masking today's stack.
    internal static SocialDialogueReceipt Read<T>(Stack<T>? temporary,
        IReadOnlyDictionary<string, Stack<T>>? cache, string? villagerName, Func<T, string?> translationKey)
    {
        var stack = temporary;
        if (stack is null && cache is not null && villagerName is not null)
            cache.TryGetValue(villagerName, out stack);

        if (stack is null)
            return new(null, string.Empty);

        return new(stack.Count, stack.TryPeek(out var top) ? translationKey(top) ?? string.Empty : string.Empty);
    }

    internal bool ChangedFrom(SocialDialogueReceipt before) =>
        Count.HasValue && before.Count.HasValue && this != before;
}
