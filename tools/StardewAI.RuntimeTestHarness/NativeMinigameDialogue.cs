namespace StardewAI.RuntimeTestHarness;

internal static class NativeMinigameDialogue
{
    public static bool OwnsQuestion(object? opened, object? current, string? key, string expected,
        bool hasCallback, bool eventUp, bool isQuestion, bool hasSpeaker) =>
        opened is not null && ReferenceEquals(opened, current) && key == expected &&
        !hasCallback && !eventUp && isQuestion && !hasSpeaker;

    // Darts.QuitGame appends its limited-drop callback before drawDialogueNoTyping.
    // Closing the last page invokes the entire callback chain.
    public static bool OwnsDartsPrize(Type gameType, Delegate? callback, bool isQuestion, bool hasSpeaker,
        bool typing, IReadOnlyList<string> pages, IReadOnlyList<string> expected)
    {
        if (isQuestion || hasSpeaker || typing || pages.Count == 0 || pages.Count > expected.Count ||
            callback is null || callback.GetInvocationList().Length != 1 ||
            callback.Method.DeclaringType?.DeclaringType != gameType ||
            !callback.Method.Name.StartsWith("<QuitGame>", StringComparison.Ordinal))
            return false;

        // DialogueBox removes the first string on each page advance.
        for (var i = 0; i < pages.Count; i++)
            if (pages[i] != expected[expected.Count - pages.Count + i])
                return false;
        return true;
    }
}
