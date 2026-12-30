using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Goals;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Theory]
    [InlineData("local", true)]
    [InlineData("none", false)]
    [InlineData("blocked", false)]
    [InlineData("unavailable", false)]
    [InlineData("gate", false)]
    [InlineData("already_watered", false)]
    [InlineData("too_late", false)]
    [InlineData("exhausted", false)]
    [InlineData("unknown_progress", false)]
    [InlineData("unknown_date", false)]
    [InlineData("inconsistent", false)]
    [InlineData("finish", false)]
    [InlineData("slack", true)]
    [InlineData("pressure", false)]
    [InlineData("last_day", false)]
    public void ProtectedFirstShipmentYieldsOnlyToFeasibleWorkWithSlack(string scenario, bool deferred)
    {
        var frame = CollectionFrame(scenario);
        var ship = CollectionRow("material", true);
        var job = DailyPlanJointCalendarTests.Work("water", 1, scenario == "too_late" ? 900 : 3);
        job.Available = true;
        job.OptionId = "farm.maintain_crops";
        if (scenario == "blocked") job.BlockReasons = ["blocked"];
        if (scenario == "unavailable") job.Available = false;
        if (scenario == "gate") job.GateReasons = ["gated"];
        if (scenario == "exhausted") job.EnergyCost = 500;
        var resolver = new GrandpaDailySubgoalResolver();
        PolicyEventCandidatePrediction[] rows = scenario == "none" ? [ship] : [ship, job];
        var decision = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", rows);
        var rebound = resolver.ApplyBindingProvenance(rows, decision);
        if (deferred)
        {
            Assert.Equal("protected_first_shipment_deferred_for_local_work", decision.GoalResolution.Reason);
            Assert.Empty(decision.BoundCandidates);
            Assert.DoesNotContain(ship, rebound);
        }
        else
        {
            Assert.Equal("complete_full_shipment", decision.GoalResolution.DirectionId);
            Assert.Contains(ship, rebound);
        }
    }

    [Theory]
    [InlineData("local", false)]
    [InlineData("finish_pair", true)]
    [InlineData("last_day", true)]
    public void OrdinaryProgressRemainsBoundAndProtectedStockCannotLeakBack(string scenario, bool includeHeld)
    {
        var frame = CollectionFrame(scenario);
        var ordinary = CollectionRow("spare", false);
        var held = CollectionRow("material", true);
        var resolver = new GrandpaDailySubgoalResolver();
        var result = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", [held, ordinary], ["earn_money"]);
        Assert.Equal("complete_full_shipment", result.GoalResolution.DirectionId);
        var rebound = resolver.ApplyBindingProvenance([ordinary, held], result);
        Assert.Contains(ordinary, rebound);
        Assert.Equal(includeHeld, rebound.Contains(held));
        Assert.Equal(includeHeld, result.GoalResolution.BoundCandidateIds.Contains(held.CandidateId));
        Assert.Equal(includeHeld, result.BoundCandidates.Any(row => row.CandidateId == held.CandidateId));
        var exact = new GrandpaDirectionDailyCandidateBinding().Bind(new()
        {
            StateHash = frame.StateHash, DirectionId = "complete_full_shipment", RankedCandidates = [held]
        }, frame);
        Assert.Equal("ready", exact.BindingStatus);
    }

    [Theory]
    [InlineData("approach", true)]
    [InlineData("open", true)]
    [InlineData("unmapped_quest", false)]
    [InlineData("changed_letter", false)]
    [InlineData("not_at_stand", false)]
    [InlineData("attachment", false)]
    [InlineData("off_map", false)]
    [InlineData("unknown_date", false)]
    [InlineData("pressure", false)]
    [InlineData("finish", false)]
    [InlineData("blocked", false)]
    [InlineData("rank_gap", false)]
    [InlineData("no_close", false)]
    [InlineData("no_map", false)]
    public void ProtectedStockCanWaitForVerifiedLocalQuestMail(string scenario, bool defer)
    {
        var frame = CollectionFrame(scenario);
        var (world, mail) = DailyPlanRouteOriginTests.QuestMailFixture(scenario);
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        foreach (var field in world.State["player"].EnumerateObject())
            player[field.Name] = JsonSerializer.SerializeToNode(field.Value);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        player["facing_direction"] = Field(0);
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var routes = JsonSerializer.SerializeToNode(world.State["locations"])!;
        routes["route_action_branch_coverage"] = Field(new
        {
            rows = new[] { new { tile_x = 8, tile_y = 0, branch = "Mailbox", route_training_blocked = false } }
        });
        frame.State["locations"] = JsonSerializer.SerializeToElement(routes);
        frame.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            map = scenario == "no_map" ? null : Field("Farm"), route_context = Field(new { })
        });
        var quests = JsonSerializer.SerializeToNode(frame.State["quests"])!;
        quests["mailbox_processing"] = JsonSerializer.SerializeToNode(world.State["quests"].GetProperty("mailbox_processing"));
        frame.State["quests"] = JsonSerializer.SerializeToElement(quests);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var ship = CollectionRow("material", true);
        ship.Rank = 1;
        mail.Rank = scenario == "rank_gap" ? 3 : 2;
        if (scenario == "blocked") mail.GateReasons = ["closed"];
        var resolver = new GrandpaDailySubgoalResolver();
        var resolution = resolver.ResolveWithBinding(frame, "grandpa.maximum_21",
            [ship, mail], [], null, planDayClose: scenario != "no_close");
        Assert.Equal(defer, resolution.GoalResolution.Reason == "protected_first_shipment_deferred_for_local_work");
        if (defer) Assert.Empty(resolution.BoundCandidates);
        else Assert.Equal("complete_full_shipment", resolution.GoalResolution.DirectionId);
        Assert.Equal(scenario == "rank_gap" ? 3 : 2, mail.Rank);
    }

    [Theory]
    [InlineData("minigame.play_prairie_king", true, true)]
    [InlineData("quest.advance", true, true)]
    [InlineData("social.talk_npc", true, true)]
    [InlineData("quest.advance", false, false)]
    public void UnboundTripsDoNotHideReadyWorkWhenComparingProtectedStock(
        string option, bool canWater, bool expected)
    {
        var frame = CollectionFrame(canWater ? "local" : "already_watered");
        var held = CollectionRow("material", true);
        held.Rank = 1;
        var trip = DailyPlanPrimaryGoalTests.Connector("trip", option, 2);
        trip.LocationId = "Farm";
        trip.Parameters.Single(p => p.Name == "expected_target_location").Value = "BusStop";
        var job = DailyPlanJointCalendarTests.Work("water", 1, 3);
        job.Available = true;
        job.OptionId = "farm.maintain_crops";
        job.Rank = 3;
        job.Score = trip.Score - 1;
        var resolver = new GrandpaDailySubgoalResolver();
        var result = resolver.ResolveWithBinding(frame, "grandpa.maximum_21",
            [held, trip, job], ["raise_friendships"], null, planDayClose: true);
        Assert.Equal(expected, result.GoalResolution.Reason == "protected_first_shipment_deferred_for_local_work");
        if (!expected) Assert.Equal("complete_full_shipment", result.GoalResolution.DirectionId);
        Assert.Equal(3, job.Rank);
    }

    [Theory]
    [InlineData("shipped", true)]
    [InlineData("different_slot", false)]
    [InlineData("different_price", false)]
    [InlineData("no_history", false)]
    [InlineData("also_released_work", false)]
    [InlineData("blocked", false)]
    [InlineData("loss", true)]
    [InlineData("break_even", false)]
    [InlineData("pressure", false)]
    [InlineData("finish", false)]
    [InlineData("last_day", false)]
    public void ProtectedShipmentComparesOnlyRetainedDailyWork(string scenario, bool defer)
    {
        var frame = CollectionFrame(scenario);
        var prior = CollectionRow("spare", false);
        prior.FullShipmentAlreadyShipped = true;
        prior.FullShipmentContributes = false;
        prior.FullShipmentCurrentShippedCount = 1;
        prior.Rank = 1;
        prior.Score = 100;
        prior.LocationId = "Farm";
        prior.SlotIndex = 4;
        prior.AvailableStack = 3;
        prior.UnitPrice = 40;
        prior.ExpectedEffect = "shipping_bin_tile=2,2";
        prior.Parameters = [new() { Name = "slot_index", Value = "4" },
            new() { Name = "expected_unit_price", Value = "40" }];
        var held = CollectionRow("material", true);
        held.Rank = 2;
        var job = DailyPlanJointCalendarTests.Work("water", 1, 3);
        job.Rank = 3;
        job.OptionId = "farm.maintain_crops";
        job.Available = true;
        if (scenario == "blocked") job.BlockReasons = ["blocked"];
        var day = new List<JsonObject>
        {
            new()
            {
                ["kind"] = "economy_shipping", ["option_id"] = prior.OptionId,
                ["qualified_item_id"] = prior.QualifiedItemId, ["quantity"] = "1",
                ["slot_index"] = scenario == "different_slot" ? "3" : "4",
                ["expected_unit_price"] = scenario == "different_price" ? "41" : "40"
            }
        };
        if (scenario == "no_history") day.Clear();
        if (scenario == "also_released_work")
            day.Add(new() { ["option_id"] = job.OptionId, ["candidate_id"] = job.CandidateId,
                ["kind"] = "unreachable_farm_target" });
        if (scenario is "loss" or "break_even")
            day[0] = new() { ["kind"] = "economy_purchase", ["option_id"] = "economy.buy_supplies",
                ["qualified_item_id"] = prior.QualifiedItemId, ["verified_purchase"] = new JsonObject
                    { ["paid"] = scenario == "loss" ? 81L : 80L, ["gained"] = 2L } };

        var resolver = new GrandpaDailySubgoalResolver();
        PolicyEventCandidatePrediction[] rows = [prior, held, job];
        var result = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", rows, ["earn_money"], null,
            planDayClose: true, localWorkSuppressions: day);
        Assert.Equal(defer, result.GoalResolution.Reason == "protected_first_shipment_deferred_for_local_work");
        if (defer) Assert.Empty(result.BoundCandidates);
        else Assert.Equal("complete_full_shipment", result.GoalResolution.DirectionId);
        Assert.Equal(3, job.Rank);
        // Suppressions are a comparison input, not authority to erase a bound sale.
        var primary = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", rows, [], null,
            planDayClose: true, localWorkSuppressions: day);
        Assert.Equal("earn_money", primary.GoalResolution.DirectionId);
        Assert.Contains(prior.CandidateId, primary.GoalResolution.BoundCandidateIds);
    }

    [Fact]
    public void OptionalComparisonDistinguishesStoreSlotAndVerifiedResaleFromOtherSales()
    {
        static PolicyEventCandidatePrediction Sale(string id, string shop, int slot, int price) => new()
        {
            CandidateId = id, OptionId = "economy.sell_items", Kind = "sell_shop_item",
            SlotIndex = slot, ShopId = shop, QualifiedItemId = "(O)16", UnitPrice = price
        };
        PolicyEventCandidatePrediction[] candidates =
        [
            Sale("sold", "SeedShop", 0, 40), Sale("other_slot", "SeedShop", 1, 40),
            Sale("other_store", "FishShop", 0, 40), Sale("loss", "SeedShop", 2, 39)
        ];
        JsonObject[] day =
        [
            new() { ["kind"] = "economy_sale", ["option_id"] = "economy.sell_items",
                ["shop_id"] = "SeedShop", ["slot_index"] = "0", ["qualified_item_id"] = "(O)16" },
            new() { ["kind"] = "economy_purchase", ["option_id"] = "economy.buy_supplies",
                ["qualified_item_id"] = "(O)16", ["verified_purchase"] = new JsonObject
                    { ["paid"] = 80L, ["gained"] = 2L } }
        ];
        var retained = DailyObjectiveFilter.RetainForComparison(candidates, day);
        Assert.Equal(["other_slot", "other_store"], retained.Select(row => row.CandidateId));
        Assert.Same(candidates, DailyObjectiveFilter.RetainForComparison(candidates, []));
    }

    private static PolicyEventCandidatePrediction CollectionRow(string id, bool held) => new()
    {
        CandidateId = "ship:" + id, OptionId = "economy.ship_items", Kind = "ship_inventory_item_to_bin",
        Available = true, AllowedNow = true, AllowedToday = true, TimelineStatus = "ready_now", CanShip = true,
        QualifiedItemId = "(O)" + id, Quantity = 1, FullShipmentKnown = true, FullShipmentEligible = true,
        FullShipmentAlreadyShipped = false, FullShipmentContributes = true, FullShipmentCurrentShippedCount = 0,
        Parameters = held ? [new() { Name = "teacher_first_shipment_only", Value = "true" }] : []
    };

    private static SnapshotEnvelope CollectionFrame(string scenario)
    {
        var frame = GrandpaSnapshot();
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        player["tile_x"] = Field(1);
        player["tile_y"] = Field(2);
        player["inventory"] = Field(new[] { new { slot_index = 0, runtime_type = "StardewValley.Tools.WateringCan" } });
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            crops = Field(new[] { new { tile_x = 1, tile_y = 1, needs_watering = scenario != "already_watered" } })
        });
        frame.State["locations"] = JsonSerializer.SerializeToElement(new
            { collision_grid = Field(new { width = 8, height = 8, notable_tiles = new object[0] }) });
        frame.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = false }) });
        var missing = scenario switch { "finish" => 1, "finish_pair" => 2, _ => 8 };
        const int end = GrandpaEvaluationGoalDefinition.InitialEvaluationTotalDayExclusive;
        var day = scenario switch
        {
            "slack" => end - missing - 1, "pressure" => end - missing, "last_day" => end - 1, _ => 0
        };
        var time = JsonSerializer.SerializeToNode(frame.State["time"])!;
        time["total_days"] = JsonSerializer.SerializeToNode(new
            { status = scenario == "unknown_date" ? "unavailable" : "available", value = day });
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        var progress = JsonSerializer.SerializeToNode(frame.State["world_progress"])!;
        progress["full_shipment_progress"] = JsonSerializer.SerializeToNode(new
        {
            status = scenario == "unknown_progress" ? "unavailable" : "available",
            value = new { eligible_item_count = 8, shipped_eligible_item_count = scenario == "inconsistent" ? 1 : 8 - missing,
                missing_item_count = missing }
        });
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }
}
