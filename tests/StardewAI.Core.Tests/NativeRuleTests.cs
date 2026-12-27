using StardewAI.Contracts.NativeRules;

namespace StardewAI.Core.Tests;

public sealed class NativeRuleTests
{
    [Theory]
    [InlineData("BLACKSMITH", "Blacksmith", "Clint", "Blacksmith", "Shop", false)]
    [InlineData("Carpenter", "Carpenter", "Robin", "carpenter", "Shop", false)]
    [InlineData("marnie", "AnimalShop", "Marnie", "Marnie", "Supplies", false)]
    [InlineData("AnimalShop", "AnimalShop", "Marnie", "Marnie", "Supplies", false)]
    [InlineData("adventureGuild", "AdventureShop", "Marlon", "adventureGuild", "Shop", true)]
    [InlineData("AdventureShop", "AdventureShop", "Marlon", "adventureGuild", "Shop", true)]
    public void DialogueAliasesAreCaseInsensitiveButResponsesAreExact(
        string action, string shop, string owner, string question, string response, bool direct)
    {
        var rule = Assert.IsType<DialogueShopRules>(DialogueShopRules.ForAction(action));
        Assert.Equal((shop, owner, question, response, direct),
            (rule.ResolveTarget(" "), rule.OwnerNpc, rule.DialogueKey, rule.ResponseKey, rule.AllowsDirectOpen));
        Assert.Equal("other", rule.ResolveTarget("other"));
        Assert.True(DialogueShopRules.OpensExpectedShop(question, response, null));
        Assert.True(DialogueShopRules.OpensExpectedShop(question, response, shop.ToLowerInvariant()));
        Assert.False(DialogueShopRules.OpensExpectedShop(question, response, "other"));
        Assert.False(DialogueShopRules.OpensExpectedShop(question.ToUpperInvariant(), response, shop));
        Assert.False(DialogueShopRules.OpensExpectedShop(question, response.ToLowerInvariant(), shop));
        Assert.Null(DialogueShopRules.ForAction("JojaShop"));
        Assert.Null(DialogueShopRules.ForAction(null));
    }

    [Fact]
    public void OrdinaryMineCheckpointsIncludeExitAndStopAtTheLastOrdinaryFloor()
    {
        var checkpoints = Enumerable.Range(0, 25).Select(i => i * 5).ToArray();
        Assert.Equal(checkpoints, Enumerable.Range(-10, 151).Where(OrdinaryMineElevator.IsCheckpoint));
        Assert.Equal(0, OrdinaryMineElevator.CheckpointAtOrBelow(int.MinValue));
        Assert.Equal(115, OrdinaryMineElevator.CheckpointAtOrBelow(119));
        Assert.Equal(120, OrdinaryMineElevator.CheckpointAtOrBelow(int.MaxValue));
    }

    [Fact]
    public void GrandpaRangeIsInclusiveAndUsefulGainStopsAtTheLowerBound()
    {
        Assert.False(GrandpaFriendshipRules.Qualifies(null));
        Assert.False(GrandpaFriendshipRules.Qualifies(1974));
        Assert.True(GrandpaFriendshipRules.Qualifies(1975));
        Assert.True(GrandpaFriendshipRules.Qualifies(999999));
        Assert.False(GrandpaFriendshipRules.Qualifies(1000000));
        Assert.True(GrandpaFriendshipRules.IsProgress(1970, 2050));
        Assert.Equal(5, GrandpaFriendshipRules.UsefulGain(1970, 2050));
        Assert.False(GrandpaFriendshipRules.IsProgress(1975, 2050));
        Assert.False(GrandpaFriendshipRules.IsProgress(1970, 1000000));
    }
}
