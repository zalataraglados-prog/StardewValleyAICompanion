using System.Text.Json;
using StardewAI.Core.Infrastructure;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Training;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed partial class CandidateOptionAvailabilityEvaluatorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GameMenuRecoveryUsesObservedNativeReadiness(bool ready)
    {
        var state = RecoverySnapshot(1410, true).State;
        var menus = System.Text.Json.Nodes.JsonNode.Parse(state["menus"].GetRawText())!;
        menus["active_menu"]!["value"]!["type"] = "GameMenu";
        menus["menu_specific_state"]!["value"] = JsonSerializer.SerializeToNode(new { kind = "game_menu", ready_to_close = ready });
        state["menus"] = JsonSerializer.SerializeToElement(menus);
        var snapshot = Snapshot(JsonSerializer.Serialize(state));
        var candidates = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["recovery.stabilize_day"], true).Options.Single().EventCandidates;
        var close = Assert.Single(candidates, c => c.Kind == "recovery_close_menu");
        Assert.Equal(ready, close.Available);
        if (!ready) Assert.Contains("game_menu_not_ready_to_close", close.BlockReasons);
    }
}

public sealed partial class FullShipmentContributionTests
{
    [Theory]
    [InlineData("GameMenu")]
    [InlineData("ItemGrabMenu")]
    public void ShippingWithOpenMenuNeverRanksAsReady(string type)
    {
        var snapshot = BuildSnapshot(Inventory(InventoryItem("1", "388", "(O)388", "Wood", 4, 2, 2, true, -16)), null);
        snapshot.State["menus"] = JsonSerializer.SerializeToElement(new
            { active_menu = new { status = "available", value = new { is_open = true, type } } });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["economy.ship_items"], true);
        var candidate = Assert.Single(options.Options.Single().EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("active_menu_must_be_closed_before_action", candidate.BlockReasons);
        Assert.Empty(new EventCandidateRanker().Rank(new BaselineTrainingReport(), options));
    }
}

public sealed class ShippingSummarySnapshotTests
{
    [Fact]
    public void ObservableButBusyMenuCanWaitForInput()
    {
        Assert.Empty(Check(new { kind = "shipping_summary", can_receive_input = false, current_page = 2, ok_button_present = true }));
        Assert.Equal(new[]
        {
            "shipping_summary_can_receive_input_missing",
            "shipping_summary_current_page_missing",
            "shipping_summary_ok_button_missing"
        }, Check(new { kind = "shipping_summary", can_receive_input = "false", current_page = 1.5, ok_button_present = false }));
        Assert.Equal(new[] { "shipping_summary_transparent_state_missing" }, Check(new { kind = "shop" }));
    }

    private static string[] Check(object value)
    {
        var snapshot = new SnapshotEnvelope();
        snapshot.State["menus"] = JsonSerializer.SerializeToElement(new { menu_specific_state = new { status = "available", value } });
        return ShippingSummarySnapshot.BlockReasons(snapshot);
    }
}
