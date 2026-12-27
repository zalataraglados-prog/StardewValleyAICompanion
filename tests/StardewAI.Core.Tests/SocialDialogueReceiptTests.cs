using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed class SocialDialogueReceiptTests
{
    private static SocialDialogueReceipt Read(Dictionary<string, Stack<string>>? cache,
        Stack<string>? temporary = null, string? name = "speaker") =>
        SocialDialogueReceipt.Read(temporary, cache, name, static key => key);

    [Fact]
    public void MissingCacheEntryOrUnloadedStackIsUnknownAndUntouched()
    {
        var cache = new Dictionary<string, Stack<string>> { ["other"] = new(["other-key"]) };
        var unknown = new SocialDialogueReceipt(null, string.Empty);
        Assert.Equal(unknown, Read(null));
        Assert.Equal(unknown, Read(cache));
        Assert.False(cache.ContainsKey("speaker"));
        cache["speaker"] = null!;
        Assert.Equal(unknown, Read(cache));
        Assert.Null(cache["speaker"]);
        Assert.Equal(unknown, Read(cache, name: null));
        Assert.Equal("other-key", Assert.Single(cache["other"]));
    }

    [Fact]
    public void TemporaryStackMasksDailyCacheEvenWhenEmptyAndReadsDoNotAdvanceEither()
    {
        var daily = new Stack<string>(["first", "top"]);
        var cache = new Dictionary<string, Stack<string>> { ["speaker"] = daily };
        var temporary = new Stack<string>();
        Assert.Equal(new SocialDialogueReceipt(0, string.Empty), Read(cache, temporary));
        temporary.Push("temporary");
        Assert.Equal(new SocialDialogueReceipt(1, "temporary"), Read(cache, temporary));
        Assert.Equal("temporary", Assert.Single(temporary));
        Assert.Equal(new SocialDialogueReceipt(2, "top"), Read(cache));
        Assert.Same(daily, cache["speaker"]);
        Assert.Equal(new[] { "top", "first" }, daily.ToArray());
    }

    [Fact]
    public void OnlyComparableCountsAndKeysCanProveAStackChange()
    {
        var missing = Read(null);
        var stack = new Stack<string>();
        var empty = Read(null, stack);
        stack.Push("first");
        var loaded = Read(null, stack);
        Assert.False(loaded.ChangedFrom(missing));
        Assert.False(missing.ChangedFrom(loaded));
        Assert.False(empty.ChangedFrom(missing));
        Assert.True(loaded.ChangedFrom(empty));
        Assert.False(Read(null, stack).ChangedFrom(loaded));
        stack.Pop();
        stack.Push("next");
        var next = Read(null, stack);
        Assert.True(next.ChangedFrom(loaded));
        stack.Push("next");
        Assert.True(Read(null, stack).ChangedFrom(next));
    }

    [Fact]
    public void WirePreservesUnobservedBeforeAndObservedEmptyAfter()
    {
        var result = new TrainingExecutionResult
        {
            SocialCurrentDialogueCountBefore = Read(null).Count,
            SocialCurrentDialogueCountAfter = Read(null, new Stack<string>()).Count
        };
        var json = JsonSerializer.SerializeToElement(result);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("social_current_dialogue_count_before").ValueKind);
        Assert.Equal(0, json.GetProperty("social_current_dialogue_count_after").GetInt32());
    }
}
