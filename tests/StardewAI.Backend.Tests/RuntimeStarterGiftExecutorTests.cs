using StardewAI.Contracts.Capabilities;

namespace StardewAI.Backend.Tests;

public sealed class RuntimeStarterGiftExecutorTests
{
    [Fact]
    public void BridgeAndRuntimeResolveStarterQuestByFarmIdentity()
    {
        var bridge = RuntimeHarnessSources.RepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "CurrentLocationReadAdapter.StarterGift.cs");
        var runtime = RuntimeHarnessSources.File("ModEntry.StarterGift.cs");
        foreach (var source in new[] { bridge, runtime })
        {
            Assert.Contains("""Game1.GetFarmTypeID() == "MeadowlandsFarm" ? "132" : "6";""", source);
            Assert.DoesNotContain("whichFarm == 7", source);
        }
        Assert.Contains("farm_type = Game1.whichFarm", bridge);
        Assert.Contains("\"starter_gift_farm_type_\" + Game1.whichFarm", runtime);
    }

    [Fact]
    public void RuntimeUsesNativeChestActionAndVerifiesInventoryQuestAndRemoval()
    {
        var all = RuntimeHarnessSources.All;
        var source = RuntimeHarnessSources.File("ModEntry.StarterGift.cs");

        Assert.Contains("StartStarterGiftClaim(pending);", all);
        Assert.Contains("TryBuildTilePath(", source);
        Assert.Contains("active.Location.checkAction(", source);
        Assert.Contains("StarterGiftContentsMatch", source);
        Assert.Contains("StarterGiftOutputDeltaMatches", source);
        Assert.Contains("StarterGiftMovementControlGateOpen", source);
        Assert.Contains("giftPresentAfter.ToString().ToLowerInvariant()", source);
        Assert.Contains("Game1.player.hasQuest", source);
        Assert.Contains("StarterGiftReceiptMatches", source);
        Assert.DoesNotContain("dumpContents(", source);
        Assert.DoesNotContain("location.objects.Remove", source);
        Assert.DoesNotContain("Game1.player.addItem", source);
        Assert.True(RuntimeTestHarnessDispatchCatalog.IsSupported("rewards.claim_starter_gift"));
    }
}
