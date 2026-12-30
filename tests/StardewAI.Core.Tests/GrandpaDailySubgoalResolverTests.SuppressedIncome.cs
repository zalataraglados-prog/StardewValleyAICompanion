using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Theory]
    [InlineData("shipped", true)]
    [InlineData("stale_route", false)]
    [InlineData("remaining_sale", false)]
    [InlineData("loss", true)]
    [InlineData("break_even", false)]
    [InlineData("other_slot", false)]
    [InlineData("other_price", false)]
    [InlineData("remaining_trade", false)]
    [InlineData("ordinary_exclusion", false)]
    [InlineData("not_teacher", false)]
    [InlineData("no_history", false)]
    [InlineData("no_ledger", false)]
    [InlineData("active_owner", false)]
    [InlineData("reserved", false)]
    [InlineData("stale_stack", false)]
    [InlineData("unknown_maturity", false)]
    [InlineData("wrong_season", false)]
    [InlineData("occupied", false)]
    [InlineData("no_route", false)]
    [InlineData("dry_can", false)]
    [InlineData("low_energy", false)]
    [InlineData("return_time", false)]
    [InlineData("not_farm", false)]
    public void SuppressedIncomeCanOnlyRequestLayoutForProvenFallback(string scenario, bool expected)
    {
        var (local, ledger) = TeacherLocalPlantingFixture.Source(scenario);
        var frame = CropWindowSnapshot(10, new
        {
            seed_id = "472", grow_days = 5, seasons = new[] { scenario == "wrong_season" ? "winter" : "spring" },
            harvest_min_stack = 1, harvest_unit_sale_price = 30, needs_watering = true,
            plantable_location_rule_count = 0, is_raised = false, is_paddy_crop = false, harvest_method = "Grab"
        });
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var state = JsonSerializer.SerializeToNode(frame.State)!;
        var player = state["player"]!;
        var seed = local.State["player"].GetProperty("seed_inventory").GetProperty("value")[0];
        var packet = JsonSerializer.SerializeToNode(seed)!;
        packet["sell_to_store_price"] = 5;
        player["seed_inventory"] = Field(new[] { seed });
        player["inventory"] = Field(new object[] { packet,
            new { slot_index = 0, runtime_type = "StardewValley.Tools.Hoe", stack = 1 },
            new { slot_index = 1, runtime_type = "StardewValley.Tools.WateringCan", stack = 1 } });
        player["location_id"] = Field(scenario == "not_farm" ? "BusStop" : "Farm");
        player["tile_x"] = Field(4);
        player["tile_y"] = Field(6);
        player["energy"] = Field(scenario == "low_energy" ? 1 : 100);
        player["watering_can_state"] = Field(new
        {
            projection_status = "exact_vanilla_power_zero", runtime_type = "StardewValley.Tools.WateringCan",
            slot_index = 1, capacity = 40, water_left = scenario == "dry_can" ? 0 : 20,
            is_bottomless = false, energy_cost_per_power_zero_action = 2
        });
        state["time"]!["time"] = Field(scenario == "return_time" ? 1900 : 800);
        state["farm"]!["material_inventory_graph"] = JsonSerializer.SerializeToNode(local.State["farm"].GetProperty("material_inventory_graph"));
        state["locations"] = JsonSerializer.SerializeToNode(local.State["locations"]);
        if (scenario == "no_route") state["locations"]!.AsObject().Remove("collision_grid");
        state["current_location"] = JsonSerializer.SerializeToNode(local.State["current_location"]);
        state["current_location"]!["crops"] = new JsonObject { ["status"] = "available", ["value"] = new JsonArray() };
        if (scenario == "occupied")
            foreach (var tile in state["current_location"]!["planting_context"]!["value"]!["hoe_dirt_tiles"]!.AsArray())
                tile!["has_crop"] = true;
        frame = SnapshotFromState(state.Deserialize<Dictionary<string, JsonElement>>()!);
        frame.SaveId = local.SaveId;
        frame.PlayerId = local.PlayerId;
        ledger.SourceStateHash = frame.StateHash;
        if (scenario == "reserved")
            ledger.MaterialReservations = [new() { Status = "active", NodeId = "player:1", SlotIndex = 2,
                QualifiedItemId = "(O)472", Quantity = 2 }];

        var sold = scenario == "stale_route";
        var trade = new PolicyEventCandidatePrediction
        {
            CandidateId = "prior", Available = true, AllowedNow = true, AllowedToday = true, TimelineStatus = "ready_now",
            OptionId = sold ? "economy.sell_items" : "economy.ship_items",
            Kind = sold ? "route_connector_tile" : "ship_inventory_item_to_bin", ShopId = sold ? "shop" : "",
            UnitPrice = 50, TotalValue = 50, Quantity = 1, SlotIndex = 3, QualifiedItemId = "(O)16", CanShip = true,
            Parameters = [Parameter("slot_index", "3"), Parameter("expected_unit_price", "50")]
        };
        JsonObject[] history = [new()
        {
            ["kind"] = sold ? "economy_sale" : "economy_shipping", ["option_id"] = trade.OptionId,
            ["qualified_item_id"] = trade.QualifiedItemId, ["shop_id"] = trade.ShopId,
            ["slot_index"] = scenario == "other_slot" ? "4" : "3", ["expected_unit_price"] = scenario == "other_price" ? "51" : "50"
        }];
        if (scenario == "no_history") history = [];
        if (scenario is "loss" or "break_even")
            history[0] = new() { ["kind"] = "economy_purchase", ["option_id"] = "economy.buy_supplies",
                ["qualified_item_id"] = trade.QualifiedItemId, ["verified_purchase"] = new JsonObject
                    { ["paid"] = scenario == "loss" ? 101L : 100L, ["gained"] = 2L } };
        var rows = new List<PolicyEventCandidatePrediction> { trade };
        if (scenario is "remaining_trade" or "remaining_sale")
        {
            var other = JsonSerializer.SerializeToNode(trade)!.Deserialize<PolicyEventCandidatePrediction>()!;
            other.CandidateId = "other";
            other.QualifiedItemId = "(O)18";
            other.SlotIndex = 4;
            if (scenario == "remaining_sale")
            {
                other.OptionId = "economy.sell_items";
                other.Kind = "sell_shop_item";
                other.ShopId = "shop";
            }
            other.Parameters = [Parameter("slot_index", "4"), Parameter("expected_unit_price", "50")];
            rows.Add(other);
        }
        var resolver = new GrandpaDailySubgoalResolver();
        var primary = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", rows.ToArray(), [], ledger,
            compareInitialProduction: true, planDayClose: true, localWorkSuppressions: history);
        if (sold) Assert.Empty(primary.GoalResolution.BoundCandidateIds);
        else Assert.Contains("prior", primary.GoalResolution.BoundCandidateIds);
        var result = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", rows.ToArray(), ["earn_money"],
            scenario == "no_ledger" ? null : ledger, compareInitialProduction: scenario != "not_teacher",
            planDayClose: true, localWorkSuppressions: history, reviewSuppressedIncome: scenario != "ordinary_exclusion");
        var ranking = new JsonObject { ["goal_resolution"] = JsonSerializer.SerializeToNode(result.GoalResolution) };
        Assert.Equal(expected, PlanningHandoffCapture.TryReadCropProductionTeacherHandoff(ranking, out _));
        Assert.Empty(result.BoundCandidates);
        Assert.Equal(frame.StateHash, result.GoalResolution.SourceStateHash);
        if (expected) Assert.Equal(["farm_layout"], result.GoalResolution.PlanningHandoff!.RequiredSnapshotProfiles);
    }
}
