using StardewAI.Contracts.Training;
using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed class SocialGiftReceiptTests
{
    [Theory]
    [InlineData(1, null, "(O)24", "", "stack:1>null,qualified_item_id:(O)24>")]
    [InlineData(4, 3, "(O)24", "(O)24", "stack:4>3")]
    [InlineData(1, 1, "(O)24", "(O)18", "qualified_item_id:(O)24>(O)18")]
    [InlineData(2, 1, "(O)24", "(O)18", "stack:2>1,qualified_item_id:(O)24>(O)18")]
    [InlineData(1, 1, "(O)24", "(O)24", "")]
    [InlineData(null, null, "", "", "")]
    public void RecordsOnlyObservedSlotChangesInOrder(int? before, int? after,
        string oldItem, string newItem, string expected)
    {
        var result = new TrainingExecutionResult
        {
            SocialGiftSlotBefore = before.HasValue ? 3 : null,
            SocialGiftStackBefore = before, SocialGiftStackAfter = after,
            SocialGiftItemIdBefore = oldItem, SocialGiftItemIdAfter = newItem
        };
        var facts = new List<SimulatedFactChange>();
        SocialGiftReceipt.AppendSlotChanges(facts, result);
        var changes = facts.Select(f =>
        {
            const string prefix = "player.inventory[3].";
            Assert.StartsWith(prefix, f.Path);
            return $"{f.Path[prefix.Length..]}:{f.Before}>{f.After}";
        });
        Assert.Equal(expected, string.Join(",", changes));
    }

    [Fact]
    public void LaterSlotChangesDoNotEraseEarlierTransitions()
    {
        var facts = new List<SimulatedFactChange>();
        foreach (var (before, after) in new[] { ("a", "b"), ("b", "a"), ("a", "b") })
        {
            SocialGiftReceipt.AppendSlotChanges(facts, new TrainingExecutionResult
            {
                SocialGiftSlotBefore = 4, SocialGiftStackBefore = 1, SocialGiftStackAfter = 1,
                SocialGiftItemIdBefore = before, SocialGiftItemIdAfter = after
            });
        }
        Assert.Equal(new[] { "a>b", "b>a", "a>b" }, facts.Select(f => $"{f.Before}>{f.After}"));
    }
}
