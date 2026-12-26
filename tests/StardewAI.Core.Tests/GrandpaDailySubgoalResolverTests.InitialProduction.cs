using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Theory]
    [InlineData("ordinary", true)]
    [InlineData("dry_crop", true)]
    [InlineData("different_seed", true)]
    [InlineData("last_start", true)]
    [InlineData("late", false)]
    [InlineData("winter_only", false)]
    [InlineData("price_unknown", false)]
    [InlineData("equal_return", false)]
    [InlineData("valuable_shipment", false)]
    [InlineData("instant_cash", false)]
    [InlineData("no_tool", false)]
    [InlineData("no_water", false)]
    [InlineData("no_energy", false)]
    [InlineData("end_of_day", false)]
    [InlineData("existing_crop", false)]
    [InlineData("reserved", false)]
    [InlineData("no_ledger", false)]
    [InlineData("wrong_slot", false)]
    [InlineData("missing_clock", false)]
    [InlineData("unknown_inventory", false)]
    [InlineData("restricted", false)]
    [InlineData("active_crop_plan", false)]
    [InlineData("no_catalog", false)]
    [InlineData("missing_projection", false)]
    [InlineData("different_owner", false)]
    [InlineData("explicit", false)]
    public void DeferredIncomeCompetesOnlyWithSupportedInitialProduction(string scenario, bool handoff)
    {
        var id = scenario == "different_seed" ? "modded-seed" : "472";
        var frame = CropWindowSnapshot(scenario switch { "late" => 24, "last_start" => 23, _ => 8 }, new
        {
            seed_id = id, grow_days = 5, seasons = new[] { scenario == "winter_only" ? "winter" : "spring" },
            harvest_min_stack = 2, harvest_unit_sale_price = scenario == "price_unknown" ? (int?)null : 16,
            needs_watering = scenario != "dry_crop", plantable_location_rule_count = scenario == "restricted" ? 1 : 0
        });
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var time = JsonNode.Parse(frame.State["time"].GetRawText())!;
        time["time"] = Field(scenario == "end_of_day" ? 1900 : 930);
        if (scenario == "missing_clock") time.AsObject().Remove("total_days");
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        var player = JsonNode.Parse(frame.State["player"].GetRawText())!;
        player["location_id"] = Field("Farm");
        player["energy"] = Field(scenario == "no_energy" ? 3 : 97);
        var seed = new { slot_index = 4, seed_id = id, item_id = id, qualified_item_id = "(O)" + id,
            stack = 3, crop_catalog_match = true, sell_to_store_price = 7 };
        player["seed_inventory"] = Field(new[] { seed });
        player["inventory"] = Field(new object[] { seed,
            new { slot_index = 0, runtime_type = scenario == "no_tool" ? "other" : "StardewValley.Tools.Hoe", stack = 1 },
            new { slot_index = 1, runtime_type = "StardewValley.Tools.WateringCan", stack = 1 } });
        if (scenario == "unknown_inventory") player["inventory"]!["status"] = "unavailable";
        if (scenario == "wrong_slot") player["seed_inventory"]!["value"]![0]!["slot_index"] = 3;
        player["watering_can_state"] = Field(new
        {
            projection_status = "exact_vanilla_power_zero", runtime_type = "StardewValley.Tools.WateringCan",
            slot_index = 1, capacity = 40, water_left = scenario is "no_water" or "dry_crop" ? 0 : 9,
            is_bottomless = false, energy_cost_per_power_zero_action = 2
        });
        if (scenario == "missing_projection") player["watering_can_state"]!["status"] = "unavailable";
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        if (scenario is "existing_crop" or "no_catalog")
        {
            var farm = JsonNode.Parse(frame.State["farm"].GetRawText())!;
            if (scenario == "no_catalog") farm.AsObject().Remove("crop_catalog");
            else farm["crops"] = Field(new[] { new { seed_id = id } });
            frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        }
        frame = SnapshotFromState(frame.State);
        frame.SaveId = new() { Status = FieldStatus.Available, Value = "test" };
        frame.PlayerId = new() { Status = FieldStatus.Available, Value = "1" };
        var ledger = new StrategyCommitmentLedger
            { PlayerId = "1", SaveId = "test", LedgerId = "test", SourceStateHash = frame.StateHash };
        if (scenario == "different_owner") ledger.PlayerId = "2";
        if (scenario == "active_crop_plan") ledger.CropPlantingCommitments = [new() { Status = "active" }];
        if (scenario == "reserved")
            ledger.MaterialReservations = [new() { Status = "active", NodeId = "player:1", SlotIndex = 4,
                QualifiedItemId = seed.qualified_item_id, Quantity = 3 }];
        var price = scenario switch { "equal_return" => 25, "valuable_shipment" => 40, _ => 4 };
        var trade = new PolicyEventCandidatePrediction
        {
            CandidateId = "trade", Available = true, AllowedNow = true, AllowedToday = true, TimelineStatus = "ready_now",
            OptionId = scenario == "instant_cash" ? "economy.sell_items" : "economy.ship_items",
            Kind = scenario == "instant_cash" ? "sell_shop_item" : "ship_inventory_item_to_bin",
            UnitPrice = price, TotalValue = price, Quantity = 1, SlotIndex = 2, QualifiedItemId = "(O)16", CanShip = true
        };
        var result = new GrandpaDailySubgoalResolver().ResolveWithBinding(frame, "grandpa.maximum_21", [trade],
            [], scenario == "no_ledger" ? null : ledger, compareInitialProduction: scenario != "explicit");
        Assert.Equal(handoff ? "planning_handoff_required" : "resolved", result.GoalResolution.Status);
        Assert.Equal("earn_money", result.GoalResolution.DirectionId);
        var ranking = new JsonObject { ["goal_resolution"] = JsonSerializer.SerializeToNode(result.GoalResolution) };
        Assert.Equal(handoff, PlanningHandoffCapture.TryReadCropProductionTeacherHandoff(ranking, out _));
        if (handoff)
        {
            Assert.Empty(result.BoundCandidates);
            Assert.True(result.GoalResolution.PlanningHandoff!.AutomaticDispatchRequired);
            Assert.Contains("farm_layout", result.GoalResolution.PlanningHandoff.RequiredSnapshotProfiles);
        }
        else Assert.Equal(trade.CandidateId, Assert.Single(result.BoundCandidates).CandidateId);
    }

    [Fact]
    public void TradeCeilingDoesNotDoubleCountSameStackOrDiscountOtherSlots()
    {
        var shipment = new PolicyEventCandidatePrediction { OptionId = "economy.ship_items",
            Kind = "ship_inventory_item_to_bin", Quantity = 1, UnitPrice = 8, SlotIndex = 3 };
        var saleRoute = new PolicyEventCandidatePrediction { OptionId = "economy.sell_items",
            Kind = "route_connector_tile", Quantity = 4, UnitPrice = 8, SlotIndex = 3 };
        Assert.Equal(32m, TeacherTradeComparison.DeferredTradeCeiling([shipment, saleRoute]));
        Assert.Equal(32m, TeacherTradeComparison.DeferredTradeCeiling([saleRoute, shipment]));
        saleRoute.SlotIndex = 6;
        Assert.Equal(40m, TeacherTradeComparison.DeferredTradeCeiling([shipment, saleRoute]));
        saleRoute.UnitPrice = 0;
        Assert.Null(TeacherTradeComparison.DeferredTradeCeiling([shipment, saleRoute]));
    }
}
