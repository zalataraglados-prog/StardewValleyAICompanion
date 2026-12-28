using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using static StardewAI.Core.Tests.DailyPlanJointCalendarTests;

namespace StardewAI.Core.Tests;

public sealed class DailyPlanPrimaryGoalTests
{
    [Fact]
    public void PrimaryGoalAndOptionalWorkUseOneCalendarWithoutDroppingTheChosenGoal()
    {
        var rows = new[] { Work("optional-early", 1, 5, 905), Work("primary", 2, 10), Work("optional-fit", 3, 3) };
        var compiler = new DailyPlanCompiler();
        Assert.Equal("optional-early", compiler.CompileWithJointCalendar(rows, "legacy", 900).CandidateAudit[0].CandidateId);
        var plan = compiler.CompileWithPrimaryGoal(rows, "source", 900, [], ["primary"], availableMinutes: 60, energyBudget: 10);

        Assert.Equal(["primary", "optional-fit"], Accepted(plan));
        Assert.Contains("aggregate_calendar_window_missed", plan.CandidateAudit.Single(row => row.CandidateId == "optional-early").Reasons);
        Assert.Equal(47, plan.CandidateAudit[^1].RemainingMinutesAfter);
        Assert.Equal(6, plan.CandidateAudit[^1].RemainingEnergyAfter);
        Assert.Contains(plan.Steps[^1].Parameters, row => row.Name == "budget.candidate_start_time" && row.Value == "910");
        Assert.Equal(["primary"], plan.PrimaryCandidateIds);
    }

    [Theory]
    [InlineData(10, 2, "aggregate_time_budget_exceeded")]
    [InlineData(60, 2, "aggregate_energy_budget_exceeded")]
    public void OptionalWorkCannotSpendThePrimaryTimeOrEnergyAgain(int minutes, int energy, string reason)
    {
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [Work("optional", 1, 3), Work("primary", 2, 10)], "source", 900, [], ["primary"],
            availableMinutes: minutes, energyBudget: energy);
        Assert.Equal(["primary"], Accepted(plan));
        Assert.Contains(reason, plan.CandidateAudit.Single(row => row.CandidateId == "optional").Reasons);
    }

    [Fact]
    public void BlockedPrimaryAlternativeDoesNotRejectAnotherValidAlternative()
    {
        var blocked = Work("blocked", 1, 1); blocked.TimelineStatus = "blocked";
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [blocked, Work("optional", 2, 1), Work("ready", 3, 1)], "source", 900, [], ["ready", "blocked"]);
        Assert.Equal(["ready", "optional"], Accepted(plan));
        Assert.Equal(["blocked", "ready"], plan.PrimaryCandidateIds);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("blocked")]
    [InlineData("budget")]
    [InlineData("unsupported")]
    public void OptionalWorkDoesNotReplaceAnUnscheduledPrimaryGoal(string fault)
    {
        var primary = Work("primary", 2, fault == "budget" ? 100 : 1);
        if (fault == "blocked") primary.TimelineStatus = "blocked";
        if (fault == "unsupported") primary.Kind = "not-supported";
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [Work("optional", 1, 1), primary], "source", 900, [], fault == "empty" ? [] : ["primary"], availableMinutes: 5);
        Assert.Empty(plan.Steps);
        Assert.Contains("primary_goal_work_not_scheduled", plan.CandidateAudit.Single(row => row.CandidateId == "optional").Reasons);
    }

    [Fact]
    public void OriginalRequiredWorkStillPrecedesPrimaryAndOptionalWork()
    {
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [Work("optional", 1, 1), Work("primary", 2, 1), Work("required", 3, 1)], "source", 900,
            ["required"], ["primary"], availableMinutes: 10, energyBudget: 10);
        Assert.Equal(["required", "primary", "optional"], Accepted(plan));
        Assert.Equal(7, plan.CandidateAudit[^1].RemainingMinutesAfter);
    }

    [Fact]
    public void PrimaryWaitKeepsTheOriginalFreshSourceBarrier()
    {
        var primary = Work("primary", 2, 1);
        primary.TimelineStatus = "deferred"; primary.NextOpenTime = 1000; primary.ScheduledWaitCost = 1200;
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal([Work("optional", 1, 1), primary], "source", 900, [], ["primary"]);
        Assert.Equal("wait_ticks", Assert.Single(plan.Steps).Kind);
        Assert.Contains("rolling_horizon_fresh_replan_barrier", plan.CandidateAudit.Single(row => row.CandidateId == "optional").Reasons);
    }

    [Fact]
    public void ReadyMailboxUsesOnlyTheSharedExitBeforeTheFishShopOpens()
    {
        var (shop, mail) = MorningRoutes();
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [shop, mail], "source", 600, [], ["shop"], availableMinutes: 400, energyBudget: 10);

        Assert.Equal(["shop"], plan.PrimaryCandidateIds);
        Assert.Equal(["mail"], Accepted(plan));
        var exit = Assert.Single(plan.Steps);
        Assert.Equal("traverse_connector", exit.Kind);
        Assert.Contains(exit.Parameters, p => p.Name == "continuation.option_id" && p.Value == "mail.process_letter");
        Assert.Equal(365, plan.CandidateAudit[^1].RemainingMinutesAfter);
        Assert.Contains("shared_route_before_primary_opening", plan.CandidateAudit[0].Reasons);
    }

    [Theory]
    [InlineData("different_tile")]
    [InlineData("different_arrival")]
    [InlineData("different_destination")]
    [InlineData("indirect_mail")]
    [InlineData("missing_identity")]
    [InlineData("different_duration")]
    [InlineData("short_window")]
    [InlineData("long_suffix")]
    [InlineData("entrance")]
    [InlineData("blocked")]
    [InlineData("extra_gate")]
    [InlineData("late")]
    [InlineData("budget")]
    [InlineData("required")]
    [InlineData("not_typed")]
    public void MailDoesNotBypassGatesOrReplaceACommittedTrip(string fault)
    {
        var (shop, mail) = MorningRoutes();
        if (fault == "different_tile") mail.TileX++;
        if (fault == "different_arrival") mail.Parameters.Single(p => p.Name == "expected_arrival_tile_x").Value = "20";
        if (fault == "different_destination") mail.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        if (fault == "indirect_mail") mail.Parameters.Single(p => p.Name == "continuation.target_location").Value = "Town";
        if (fault == "missing_identity") mail.Parameters.Single(p => p.Name == "continuation.mail_id").Value = "";
        if (fault == "different_duration") mail.Parameters.Single(p => p.Name == "estimated_minutes").Value = "1";
        if (fault == "short_window") shop.ClosesAt = 930;
        if (fault == "long_suffix")
            shop.Parameters = [..shop.Parameters, new() { Name = "route.projected_followup_minutes", Value = "186" }];
        if (fault == "entrance") shop.Parameters.Single(p => p.Name == "continuation.target_location").Value = "Farm";
        if (fault == "blocked") mail.AllowedNow = false;
        if (fault == "extra_gate") shop.GateReasons = ["shop_entrance_not_open_yet", "locked"];
        if (fault == "not_typed") shop.QualifiedItemId = "(O)390";
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [shop, mail], "source", fault == "late" ? 850 : 600, fault == "required" ? ["shop"] : [],
            ["shop"], availableMinutes: fault == "budget" ? 214 : 400, energyBudget: 10);
        Assert.Equal("wait_ticks", Assert.Single(plan.Steps).Kind);
        Assert.Equal(["shop"], Accepted(plan));
    }

    [Theory]
    [InlineData("purchase", 800, "wait_ticks", "820")]
    [InlineData("purchase", 820, "traverse_connector", null)]
    [InlineData("sale", 840, "traverse_connector", null)]
    [InlineData("owner", 800, "wait_ticks", "820")]
    [InlineData("owner_and_door", 820, "traverse_connector", null)]
    [InlineData("endpoint", 840, "traverse_connector", null)]
    [InlineData("unknown_owner", 840, "wait_ticks", "900")]
    [InlineData("unknown_time", 840, "wait_ticks", "900")]
    [InlineData("closed_door", 840, "wait_ticks", "900")]
    [InlineData("gate_unknown", 840, "wait_ticks", "900")]
    [InlineData("last_hop", 840, "wait_ticks", "900")]
    [InlineData("other_gate", 840, "wait_ticks", "900")]
    public void OnlyProvenPublicTravelCanOverlapAStoreWait(string scenario, int time, string action, string? until)
    {
        var (shop, _) = MorningRoutes();
        shop.OptionId = scenario == "sale" ? "economy.sell_items" : "economy.buy_supplies";
        shop.Parameters.Single(p => p.Name == "continuation.option_id").Value = shop.OptionId;
        shop.Parameters = [..shop.Parameters.Where(p => !p.Name.Contains("crab_pot")),
            new() { Name = "continuation.shop_id", Value = shop.ShopId },
            new() { Name = "shop_route.intermediate_warp_open", Value = scenario == "gate_unknown" ? "" : "true" }];
        shop.ScheduledStartTime = 900;
        if (scenario == "owner") shop.GateReasons = ["shop_owner_service_window_not_open_yet"];
        if (scenario == "owner_and_door") shop.GateReasons = ["shop_entrance_not_open_yet", "shop_owner_service_window_not_open_yet"];
        if (scenario == "endpoint") shop.GateReasons = ["shop_endpoint_not_open_yet"];
        if (scenario == "unknown_owner") shop.GateReasons = ["shop_owner_schedule_not_exact"];
        if (scenario == "unknown_time") shop.GateReasons = [];
        if (scenario == "closed_door") shop.Parameters.Single(p => p.Name == "connector_kind").Value = "locked_door_warp";
        if (scenario == "last_hop") shop.Parameters.Single(p => p.Name == "expected_target_location").Value = shop.ShopId;
        if (scenario == "other_gate") shop.GateReasons = ["shop_entrance_not_open_yet", "shop_owner_missing"];
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [shop, Work("other", 2, 5)], "source", time, [], ["shop"], availableMinutes: 90);
        var step = Assert.Single(plan.Steps);
        Assert.Equal(action, step.Kind);
        Assert.Equal(until, step.Parameters.SingleOrDefault(p => p.Name == "route_wait_until_time")?.Value);
        Assert.False(shop.AllowedNow);
        Assert.Equal(900, shop.NextOpenTime);
    }

    [Theory]
    [InlineData("sale", "traverse_connector", "mail.process_letter")]
    [InlineData("purchase", "traverse_connector", "mail.process_letter")]
    [InlineData("unknown_owner", "wait_ticks", "economy.sell_items")]
    [InlineData("unproven", "wait_ticks", "economy.sell_items")]
    [InlineData("different_exit", "wait_ticks", "economy.sell_items")]
    [InlineData("late", "traverse_connector", "economy.sell_items")]
    public void SharedMailDeparturePreservesTheDeferredTradeAndItsRealLocation(string scenario, string kind, string objective)
    {
        var (shop, mail) = MorningRoutes();
        var purchase = scenario == "purchase";
        shop.OptionId = purchase ? "economy.buy_supplies" : "economy.sell_items";
        shop.ShopId = "Carpenter";
        shop.QualifiedItemId = "(O)390";
        shop.ScheduledStartTime = shop.EffectiveOpenTime = 900;
        shop.GateReasons = ["shop_entrance_not_open_yet", "shop_owner_service_window_not_open_yet"];
        shop.Parameters.Single(p => p.Name == "continuation.option_id").Value = shop.OptionId;
        shop.Parameters.Single(p => p.Name == "continuation.target_location").Value = "ScienceHouse";
        shop.Parameters = [..shop.Parameters.Where(p => !p.Name.Contains("crab_pot")),
            new() { Name = "continuation.shop_id", Value = shop.ShopId },
            new() { Name = (purchase ? "purchase" : "sale") + "_route.remaining_connector_count", Value = "4" },
            new() { Name = "shop_route.intermediate_warp_open", Value = scenario == "unproven" ? "" : "true" }];
        if (scenario == "unknown_owner") shop.GateReasons = [..shop.GateReasons, "shop_owner_schedule_not_exact"];
        if (scenario == "different_exit") mail.TileX++;
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [shop, mail], "source", scenario == "late" ? 850 : 600, [], ["shop"], availableMinutes: 400);

        Assert.Equal(["shop"], plan.PrimaryCandidateIds);
        var step = Assert.Single(plan.Steps);
        Assert.Equal(kind, step.Kind);
        Assert.Equal(objective, step.Parameters.Single(p => p.Name == "continuation.option_id").Value);
        Assert.Equal([objective == "mail.process_letter" ? "mail" : "shop"], Accepted(plan));
        Assert.False(shop.AllowedNow);
        Assert.Equal(900, shop.NextOpenTime);
    }

    [Fact]
    public void FreshLootReopensOptionalDestinationsButKeepsLocalWorkAndExplicitDepartures()
    {
        var pickup = Work("pickup", 1, 4);
        pickup.Kind = "collect_spawned_object";
        pickup.OptionId = "foraging.collect_spawned_objects";
        pickup.QualifiedItemId = "(O)723";
        pickup.ExpectedEffect = "spawned_object_stand_tile=1,2;qualified_item_id=(O)723";
        var exit = Connector("return", "economy.ship_items", 2);
        exit.LocationId = "Farm";
        exit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        var another = Connector("mail", "mail.process_letter", 3);
        another.LocationId = "Farm";
        another.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        var local = Work("local", 4, 2);
        var compiler = new DailyPlanCompiler();

        var plan = compiler.CompileWithPrimaryGoal([pickup, exit, another, local], "source", 930,
            [], ["pickup"], availableMinutes: 90);
        Assert.Equal(["pickup", "local"], Accepted(plan));
        foreach (var row in plan.CandidateAudit.Where(row => row.CandidateId is "return" or "mail"))
        {
            Assert.Contains("departure_recheck_after_collection", row.Reasons);
            Assert.Equal(row.RemainingMinutesBefore, row.RemainingMinutesAfter);
        }
        var committed = compiler.CompileWithPrimaryGoal([pickup, exit], "source", 930,
            ["pickup"], ["return"], availableMinutes: 90);
        Assert.Equal(["pickup", "return"], Accepted(committed));
        var unchanged = compiler.CompileWithPrimaryGoal([local, exit], "source", 930,
            [], ["local"], availableMinutes: 90);
        Assert.Equal(["local", "return"], Accepted(unchanged));
    }

    [Fact]
    public void StarterGiftRetainsLocalWorkAndCommittedTravelButNotAnOptionalTrip()
    {
        var gift = Work("gift", 1, 5);
        gift.OptionId = "rewards.claim_starter_gift";
        gift.Kind = "claim_starter_gift";
        gift.LocationId = "FarmHouse";
        gift.ExpectedEffect = "starter_gift_outputs_added_to_inventory=true;fresh_snapshot_replan_required=true";
        var exit = Connector("visit", "quest.advance", 2);
        var local = Work("local", 3, 2);
        local.LocationId = gift.LocationId;
        var compiler = new DailyPlanCompiler();

        var plan = compiler.CompileWithPrimaryGoal([gift, exit, local], "source", 600,
            [], ["gift"], availableMinutes: 90, energyBudget: 10);
        Assert.Equal(["gift", "local"], Accepted(plan));
        var skipped = Assert.Single(plan.CandidateAudit, a => a.CandidateId == "visit");
        Assert.Contains("departure_recheck_after_collection", skipped.Reasons);
        Assert.Equal(skipped.RemainingMinutesBefore, skipped.RemainingMinutesAfter);
        Assert.Equal(skipped.RemainingEnergyBefore, skipped.RemainingEnergyAfter);
        Assert.Equal(["gift", "visit"], Accepted(compiler.CompileWithPrimaryGoal(
            [gift, exit], "source", 600, ["gift"], ["visit"])));
        Assert.Equal(["gift", "visit"], Accepted(compiler.CompileWithPrimaryGoal(
            [gift, exit], "source", 600, ["gift", "visit"], ["gift"])));
        Assert.Equal(["gift", "visit"], Accepted(compiler.CompileWithJointCalendar([gift, exit], "source", 600)));
    }

    [Theory]
    [InlineData("community_center.donate_bundle_items", "claim_community_center_bundle_reward", "", true)]
    [InlineData("rewards.claim_adventure_guild_reward", "claim_adventure_guild_reward", "", true)]
    [InlineData("rewards.claim_prize_ticket", "claim_prize_ticket", "collect_pending_ticket", true)]
    [InlineData("rewards.claim_prize_ticket", "claim_prize_ticket", "redeem_prize", false)]
    [InlineData("quest.claim_reward", "claim_quest_reward", "", false)]
    public void OnlyDefiniteInventoryRewardsReopenOptionalTravel(string option, string kind, string stage, bool recheck)
    {
        var reward = Work("reward", 1, 5);
        reward.OptionId = option;
        reward.Kind = kind;
        if (stage.Length > 0)
            reward.Parameters = [new() { Name = "prize_ticket_stage", Value = stage }];
        var exit = Connector("visit", "quest.advance", 2);
        exit.LocationId = reward.LocationId;
        exit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [reward, exit], "source", 1000, [], ["reward"], availableMinutes: 90);
        Assert.Equal(recheck ? ["reward"] : new[] { "reward", "visit" }, Accepted(plan));
        Assert.Equal(recheck, plan.CandidateAudit[^1].Reasons.Contains("departure_recheck_after_collection"));
    }

    [Fact]
    public void LastBaitReopensOptionalTravelButNotLocalWorkOrCommittedTravel()
    {
        var bait = Work("bait", 1, 6);
        bait.OptionId = "fishing.collect_crab_pots";
        bait.Kind = "load_crab_pot_bait";
        bait.Parameters = [new() { Name = "expected_stack_before", Value = "1" }];
        var exit = Connector("board", "quest.accept_special_order", 2);
        exit.LocationId = "Farm";
        exit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        var local = Work("local", 3, 2);
        var compiler = new DailyPlanCompiler();

        var plan = compiler.CompileWithPrimaryGoal([bait, exit, local], "source", 940,
            [], ["bait"], availableMinutes: 90);
        Assert.Equal(["bait", "local"], Accepted(plan));
        var skipped = plan.CandidateAudit.Single(row => row.CandidateId == "board");
        Assert.Contains("departure_recheck_after_slot_release", skipped.Reasons);
        Assert.Equal(skipped.RemainingMinutesBefore, skipped.RemainingMinutesAfter);
        var committed = compiler.CompileWithPrimaryGoal([bait, exit], "source", 940,
            ["bait"], ["board"], availableMinutes: 90);
        Assert.Equal(["bait", "board"], Accepted(committed));

        bait.Parameters[0].Value = "2";
        Assert.Equal(["bait", "board"], Accepted(compiler.CompileWithPrimaryGoal(
            [bait, exit], "source", 940, [], ["bait"], availableMinutes: 90)));
    }

    [Theory]
    [InlineData("community_center.donate_bundle_items", "donate_community_center_item")]
    [InlineData("museum.donate_items", "donate_museum_item")]
    [InlineData("island.field_office_donate", "donate_field_office_piece")]
    public void OnlyDonationsThatEmptyTheSourceSlotReopenOptionalTravel(string option, string kind)
    {
        var donation = Work("donation", 1, 2);
        donation.OptionId = option;
        donation.Kind = kind;
        donation.Parameters = [new() { Name = "expected_stack_after", Value = "0" }];
        var exit = Connector("exit", "mail.process_letter", 2);
        exit.LocationId = "Farm";
        exit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        string[] Selected() => Accepted(new DailyPlanCompiler().CompileWithPrimaryGoal(
            [donation, exit], "source", 940, [], ["donation"], availableMinutes: 90));

        Assert.Equal(["donation"], Selected());
        donation.Parameters[0].Value = "1";
        Assert.Equal(["donation", "exit"], Selected());
    }

    [Fact]
    public void IndependentGoalsReserveTheSamePhysicalDepartureOnceWithoutClaimingOtherGoals()
    {
        var first = Connector("leave", "mail.process_letter", 1);
        var other = Connector("other", "economy.ship_items", 2);
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [first, other], "source", 930, [], ["leave"], availableMinutes: 90);
        Assert.Equal(["leave"], Accepted(plan));
        Assert.Contains("shared_departure_recheck_after_arrival", plan.CandidateAudit[^1].Reasons);
        Assert.Equal(55, plan.CandidateAudit[^1].RemainingMinutesAfter);
        other.Parameters.Single(p => p.Name == "expected_arrival_tile_x").Value = "65";
        var distinct = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [first, other], "source", 930, [], ["leave"], availableMinutes: 90);
        Assert.Equal(["leave"], Accepted(distinct));
        Assert.Contains("departure_source_map_changed", distinct.CandidateAudit[^1].Reasons);
        other.LocationId = "Farm";
        other.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        var onward = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [first, other], "source", 930, [], ["leave"], availableMinutes: 90);
        Assert.Equal(["leave", "other"], Accepted(onward));
    }

    [Fact]
    public void SharedTripDoesNotBackfillFreedSpaceWithWorkOnTheMapJustLeft()
    {
        var sale = Connector("sell", "economy.sell_items", 1);
        var next = Connector("more", "economy.sell_items", 2);
        var local = Work("local", 3, 10);
        local.LocationId = sale.LocationId;
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            [sale, next, local, Work("arrival", 4, 5)], "state", 930, [], ["sell", "more"],
            maxCandidates: 2, availableMinutes: 90);
        Assert.Equal(["sell", "arrival"], Accepted(plan));
        Assert.Contains("departure_source_map_changed", plan.CandidateAudit[2].Reasons);
        Assert.Equal(50, plan.CandidateAudit[^1].RemainingMinutesAfter);
    }

    [Theory]
    [InlineData("community_center.donate_bundle_items", "continuation.inventory_slot_index")]
    [InlineData("museum.donate_items", "continuation.inventory_slot_index")]
    [InlineData("island.field_office_donate", "continuation.inventory_slot_index")]
    [InlineData("social.gift_npc", "continuation.slot_index")]
    [InlineData("quest.advance", "continuation.slot_index")]
    public void RoutedConsumptionCompetesWithShippingEvenWhenTheArrivalIsReachable(string option, string slot)
    {
        var consume = Connector("consume", option, 1);
        consume.Parameters = [..consume.Parameters, new() { Name = slot, Value = "11" }];
        var ship = Connector("ship", "economy.ship_items", 2);
        ship.LocationId = "Farm";
        ship.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        ship.Parameters = [..ship.Parameters, new() { Name = "continuation.slot_index", Value = "11" }];
        var compiler = new DailyPlanCompiler();
        var plan = compiler.CompileWithJointCalendar([consume, ship], "source", 930);
        Assert.Equal(["consume"], Accepted(plan));
        Assert.Contains("daily_plan_inventory_slot_already_reserved", plan.CandidateAudit[^1].Reasons);
        ship.Parameters[^1].Value = "12";
        Assert.Equal(["consume", "ship"], Accepted(compiler.CompileWithJointCalendar([consume, ship], "source", 930)));
    }

    [Theory]
    [InlineData("place_for_missing_species")]
    [InlineData("service_existing_crab_pot")]
    public void PlacementDestinationsDoNotSpendTheSameExitFourTimes(string purpose)
    {
        var routes = new[] { "Beach", "Marsh", "Pond", "Farm" }.Select((target, i) =>
        {
            var row = Connector(target, "fishing.collect_crab_pots", i + 1);
            row.Parameters = [.. row.Parameters,
                new() { Name = "continuation.crab_pot_route_purpose", Value = purpose },
                new() { Name = "continuation.crab_pot_target_location", Value = target }];
            return row;
        }).ToArray();
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(
            routes, "source", 930, [], routes.Select(r => r.CandidateId).ToArray(), availableMinutes: 400);
        Assert.Equal(["Beach"], Accepted(plan));
        Assert.Single(plan.Steps);
        Assert.Equal(365, plan.CandidateAudit[^1].RemainingMinutesAfter);
        Assert.All(plan.CandidateAudit.Skip(1), a => Assert.Contains("rolling_horizon_fresh_replan_barrier", a.Reasons));
    }

    private static (PolicyEventCandidatePrediction Shop, PolicyEventCandidatePrediction Mail) MorningRoutes()
    {
        var shop = Connector("shop", "fishing.collect_crab_pots", 1);
        shop.ShopId = "FishShop";
        shop.QualifiedItemId = "(O)710";
        shop.TimelineStatus = "deferred";
        shop.AllowedNow = false;
        shop.NextOpenTime = 900;
        shop.ScheduledWaitCost = 10800;
        shop.ClosesAt = 1700;
        shop.GateReasons = ["shop_entrance_not_open_yet"];
        shop.Parameters = [.. shop.Parameters,
            new() { Name = "continuation.target_location", Value = "FishShop" },
            new() { Name = "continuation.crab_pot_supply_kind", Value = "crab_pot" },
            new() { Name = "crab_pot_supply_route.remaining_connector_count", Value = "5" }];
        var mail = Connector("mail", "mail.process_letter", 2);
        mail.Parameters = [.. mail.Parameters,
            new() { Name = "continuation.target_location", Value = "Farm" },
            new() { Name = "continuation.mail_id", Value = "Jodi" },
            new() { Name = "continuation.mail_data_sha256", Value = new string('a', 64) }];
        return (shop, mail);
    }

    internal static PolicyEventCandidatePrediction Connector(string id, string option, int rank) => new()
    {
        CandidateId = id, OptionId = option, Kind = "route_connector_tile", Rank = rank,
        LocationId = "FarmHouse", TileX = 3, TileY = 12, EstimatedTicks = 1440,
        Available = true, AllowedNow = true, AllowedToday = true, TimelineStatus = "ready_now",
        Parameters =
        [
            new() { Name = "connector_kind", Value = "warp" },
            new() { Name = "route.connector_resolved", Value = "true" },
            new() { Name = "expected_target_location", Value = "Farm" },
            new() { Name = "expected_arrival_tile_x", Value = "64" },
            new() { Name = "expected_arrival_tile_y", Value = "15" },
            new() { Name = "estimated_minutes", Value = "35" },
            new() { Name = "continuation.option_id", Value = option }
        ]
    };

    [Fact]
    public void PrimaryAndOptionalPlantingShareTheOriginalSeedReservation()
    {
        var primary = Seed("primary", 2, 2);
        var optional = Seed("optional", 1, 1);
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal([optional, primary], "source", 900, [], ["primary"]);
        Assert.Equal(["primary"], Accepted(plan));
        Assert.Contains(plan.CandidateAudit.Single(row => row.CandidateId == "optional").Reasons,
            reason => reason.Contains("reserved", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("absent")]
    [InlineData("blank")]
    public void PrimaryBindingsMustIdentifyTheirMaterializedSource(string fault)
    {
        string[] ids = fault switch { "duplicate" => ["primary", "primary"], "absent" => ["absent"], _ => [""] };
        Assert.Throws<ArgumentException>(() => new DailyPlanCompiler().CompileWithPrimaryGoal([Work("primary", 1, 1)], "source", 900, [], ids));
    }

    [Fact]
    public void DefaultWireAndBothExistingPublicOverloadsRemainUnchanged()
    {
        Assert.False(JsonSerializer.SerializeToElement(new DailyPlanCompileRequest()).TryGetProperty("primary_candidate_ids", out _));
        Assert.False(JsonSerializer.SerializeToElement(new SmallModelPlanEnvelope()).TryGetProperty("primary_candidate_ids", out _));
        Assert.Equal([8, 9], typeof(DailyPlanCompiler).GetMethods().Where(method => method.Name == "CompileWithJointCalendar")
            .Select(method => method.GetParameters().Length).OrderBy(count => count));
    }

    private static string[] Accepted(SmallModelPlanEnvelope plan) =>
        plan.CandidateAudit.Where(row => row.Decision == "accepted").Select(row => row.CandidateId).ToArray();

    private static PolicyEventCandidatePrediction Seed(string id, int rank, int x) => new()
    {
        CandidateId = id, Kind = "plant_seed_tile", Rank = rank, TimelineStatus = "ready_now", Score = 100 - rank,
        LocationId = "Farm", TileX = x, TileY = 1, ItemId = "472", QualifiedItemId = "(O)472", SlotIndex = 0, Quantity = 1,
        ExpectedEffect = "current_location.planting_context[" + x + ",1].has_crop=true;player.seed_inventory[472].stack_decreases;seed_id=472;adjusted_grow_days=4;days_remaining_in_season=20;expected_first_harvest_value=35",
        EstimatedTicks = 60
    };
}
