using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class CandidateOptionAvailabilityEvaluatorTests
{
    [Fact]
    public void BuySuppliesFailsClosedWhenExecutorEligibilityIsFalse()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuySnapshot(entryOverride: """
              {
                "item_id":"472",
                "qualified_item_id":"(O)472",
                "price":20,
                "stock":2147483647,
                "infinite_stock":true,
                "can_buy_item":true,
                "can_afford_one_with_currency":true,
                "can_afford_one_with_trade_item":true,
                "could_inventory_accept":true,
                "executor_purchase_enabled":false
              }
            """), new[] { "economy.buy_supplies" })
            .Options[0];

        Assert.False(option.Available);
        Assert.True(option.ReadEligible);
        Assert.Equal("unbound", option.BindingStatus);
        Assert.Equal("not_evaluated", option.CompileStatus);
        Assert.False(option.PreviewOnly);
        Assert.DoesNotContain("purchase_executor_disabled", option.BlockingReasons);
        Assert.Contains("no_value_available_purchase_candidates", option.BlockingReasons);
        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.False(candidate.Available);
        Assert.Contains(
            "purchase_candidate_not_executor_enabled",
            candidate.BlockReasons);
        Assert.Equal("buy_shop_item", candidate.Kind);
        Assert.Equal("(O)472", candidate.QualifiedItemId);
        Assert.Equal(20, candidate.UnitPrice);
    }

    [Fact]
    public void BuySuppliesProjectsBoundedMechanicalWaitWhileShopMenuSafetyTimerIsActive()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuySnapshot(entryOverride: """
              {
                "item_id":"472",
                "qualified_item_id":"(O)472",
                "price":20,
                "stock":2147483647,
                "infinite_stock":true,
                "can_buy_item":true,
                "can_afford_one_with_currency":true,
                "can_afford_one_with_trade_item":true,
                "could_inventory_accept":true,
                "executor_purchase_enabled":false,
                "executor_block_reasons":["shop_menu_safety_timer_active"]
              }
            """, safetyTimer: 234), new[] { "economy.buy_supplies" })
            .Options[0];

        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.True(candidate.Available);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "runtime.shop_menu_safety_wait_ticks" &&
            parameter.Value == "17");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.option_id" &&
            parameter.Value == "economy.buy_supplies");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.qualified_item_id" &&
            parameter.Value == "(O)472");
    }

    [Fact]
    public void BuySuppliesUsesPreviewToCompileOneRollingShopRouteBeforeMenuOpens()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuyPreviewSnapshot("""
              {
                "item_id":"378",
                "qualified_item_id":"(O)378",
                "display_name":"Copper Ore",
                "price":150,
                "stock":2147483647,
                "infinite_stock":true,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """), new[] { "economy.buy_supplies" })
            .Options[0];

        Assert.False(option.Available);
        Assert.True(option.ReadEligible);
        Assert.Equal("unbound", option.BindingStatus);
        Assert.Equal("not_evaluated", option.CompileStatus);
        Assert.False(option.PreviewOnly);
        Assert.DoesNotContain("menus.shop_stock", option.MissingStateFactors);
        Assert.DoesNotContain("no_value_available_purchase_candidates", option.BlockingReasons);
        Assert.Empty(option.EconomicCandidates);
        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available);
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Equal("Blacksmith", candidate.ShopId);
        Assert.Equal("(O)378", candidate.QualifiedItemId);
        Assert.Equal(150, candidate.UnitPrice);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.option_id" &&
            parameter.Value == "economy.buy_supplies");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.shop_id" &&
            parameter.Value == "Blacksmith");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.qualified_item_id" &&
            parameter.Value == "(O)378");

        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.1",
                CurrentTime = 900,
                Options = new[] { option }
            }));
        var routeStep = Assert.Single(new DailyPlanCompiler()
            .Compile(new[] { ranked }, "state.1")
            .Steps);
        Assert.Equal("traverse_connector", routeStep.Kind);
        Assert.Contains(routeStep.Parameters, parameter =>
            parameter.Name == "continuation.shop_id" &&
            parameter.Value == "Blacksmith");
    }

    [Fact]
    public void BuySuppliesExcludesKnownClosedShopBeforeRouteRanking()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuyPreviewSnapshot("""
              {
                "item_id":"378",
                "qualified_item_id":"(O)378",
                "display_name":"Copper Ore",
                "price":150,
                "stock":2147483647,
                "infinite_stock":true,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """, endpointAllowed: false), new[] { "economy.buy_supplies" })
            .Options[0];

        Assert.Empty(option.EconomicCandidates);
        var gate = Assert.Single(option.EventCandidates);
        Assert.False(gate.Available);
        Assert.False(gate.AllowedToday);
        Assert.Equal("purchase_service_gate", gate.Kind);
        Assert.Contains(
            "shop_endpoint_direct_time_gate_blocked",
            gate.BlockReasons);
        Assert.Contains(
            "no_value_available_purchase_candidates",
            option.BlockingReasons);
        Assert.Empty(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.1",
                CurrentTime = 900,
                Options = new[] { option }
            }));
    }

    [Fact]
    public void BuySuppliesRetainsRouteWhenShopEntranceOpensLaterToday()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuyPreviewSnapshot("""
              {
                "item_id":"378",
                "qualified_item_id":"(O)378",
                "display_name":"Copper Ore",
                "price":150,
                "stock":2147483647,
                "infinite_stock":true,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """, routeGraphExtra: """
              ,{"kind":"locked_door_warp","from_location":"Town","from_x":1,"from_y":1,"target_location":"Blacksmith","target_x":3,"target_y":4,"resolved":true,"gate":{"allowed_now":false,"allowed_on_capture_date":true,"time_allowed":false,"friendship_allowed":true,"festival_closed":false,"seed_shop_wednesday_closed":false,"effective_open_time":1000,"close_time":1700,"unresolved_reason":null}}
            """, currentTime: 600), new[] { "economy.buy_supplies" })
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available);
        Assert.False(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Equal(1000, candidate.NextOpenTime);
        Assert.Equal(1000, candidate.EffectiveOpenTime);
        Assert.Equal(1700, candidate.ClosesAt);
        Assert.Equal(14400, candidate.WaitCost);
        Assert.Contains("shop_entrance_not_open_yet", candidate.GateReasons);
        Assert.DoesNotContain(
            "no_value_available_purchase_candidates",
            option.BlockingReasons);

        var scheduled = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.0600",
                CurrentTime = 600,
                Options = new[] { option }
            }));
        Assert.Equal("deferred", scheduled.TimelineStatus);
        Assert.Equal(1000, scheduled.ScheduledStartTime);
        Assert.Contains("candidate_deferred_until_open", scheduled.TimelineReasons);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(610, 700)]
    public void BuySuppliesUsesNativeEntranceOverrideWithoutRemovingCounterHours(
        int? counterOpen, int? counterClose)
    {
        const int currentTime = 620;
        var ownerAtCounter = """
            ,"direct_time_allowed":true,"owner_service_status":{"owner_required":true,"owner_npc":"Pierre","in_service_area":true}
            """;
        var endpoint = counterOpen.HasValue
            ? ownerAtCounter + $$""","open_time":{{counterOpen}},"close_time":{{counterClose}}"""
            : ownerAtCounter;
        var snapshot = BuyPreviewSnapshot("""
            {
              "item_id":"472",
              "qualified_item_id":"(O)472",
              "display_name":"Parsnip Seeds",
              "price":20,
              "stock":2147483647,
              "infinite_stock":true,
              "currency_balance":500,
              "executor_purchase_preview_enabled":true,
              "executor_block_reasons":[]
            }
            """, endpointExtra: endpoint, routeGraphExtra: """
            ,{"kind":"locked_door_warp","from_location":"Town","from_x":1,"from_y":1,"target_location":"SeedShop","target_x":3,"target_y":4,"resolved":true,"gate":{"allowed_now":true,"allowed_on_capture_date":true,"time_unrestricted_on_capture_date":true,"time_allowed":true,"friendship_allowed":true,"effective_open_time":900,"close_time":2100}}
            """, currentTime: currentTime, shopId: "SeedShop");
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "economy.buy_supplies" });
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.True(candidate.Available);
        Assert.True(candidate.AllowedNow);
        Assert.Null(candidate.NextOpenTime);
        Assert.Equal(counterOpen, candidate.EffectiveOpenTime);
        Assert.Equal(counterClose, candidate.ClosesAt);

        var ranked = Assert.Single(new EventCandidateRanker().Rank(new(), availability));
        var plan = new DailyPlanCompiler().CompileWithJointCalendar(
            new[] { ranked }, snapshot.StateHash, currentTime);
        Assert.Equal("accepted", Assert.Single(plan.CandidateAudit).Decision);
        Assert.Equal("traverse_connector", Assert.Single(plan.Steps).Kind);
    }

    [Fact]
    public void GuildNoticeBlocksTheTripBeforeLeavingForAnOtherwiseOpenCounter()
    {
        var snapshot = BuyPreviewSnapshot("""
            {"item_id":"0","qualified_item_id":"(W)0","display_name":"Rusty Sword",
             "price":50,"stock":1,"currency_balance":500,
             "executor_purchase_preview_enabled":true,"executor_block_reasons":[]}
            """, currentTime: 1410, shopId: "AdventureShop");
        var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!.AsObject();
        var edges = locations["route_graph"]!["value"]!["edges"]!.AsArray();
        locations["route_connectors"]!["value"]!["connectors"]![0]!["target_location"] = "Mountain";
        edges[0]!["target_location"] = "Mountain";
        edges[1]!["from_location"] = "AdventureGuild";
        edges.Add(JsonNode.Parse("""
            {"kind":"locked_door_warp","from_location":"Mountain","from_x":76,"from_y":8,
             "target_location":"AdventureGuild","target_x":6,"target_y":19,"resolved":true,
             "gate":{"allowed_now":false,"allowed_on_capture_date":false,"time_allowed":true,
                     "adventure_guild_notice":true,"effective_open_time":1400,"close_time":2600}}
            """));
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var blocked = Assert.Single(evaluator.Evaluate(snapshot, ["economy.buy_supplies"]).Options[0].EventCandidates);
        Assert.False(blocked.AllowedToday);
        Assert.Null(blocked.NextOpenTime);
        Assert.Contains("adventure_guild_notice", blocked.BlockReasons);

        var gate = edges[2]!["gate"]!;
        gate["adventure_guild_notice"] = false;
        gate["allowed_now"] = true;
        gate["allowed_on_capture_date"] = true;
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var open = Assert.Single(evaluator.Evaluate(snapshot, ["economy.buy_supplies"]).Options[0].EventCandidates);
        Assert.True(open.AllowedNow);
        Assert.Equal("route_connector_tile", open.Kind);
    }

    [Theory]
    [InlineData(600, true)]
    [InlineData(1410, true)]
    [InlineData(600, false)]
    [InlineData(1410, false)]
    public void GuildNoticeIsNotAnOpeningTimeOrATownKeyOverride(int time, bool notice)
    {
        var snapshot = RouteConnectorSnapshot(routeTrainingBlocked: false, targetLocation: "AdventureGuild", currentTime: time);
        var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!.AsObject();
        locations["route_connectors"]!["value"]!["connectors"]![0]!["kind"] = "locked_door_warp";
        locations["route_action_branch_coverage"]!["value"]!["rows"]![0]!["branch"] = "LockedDoorWarp";
        locations["route_gate_context"]!["value"]!["action_gates"] = JsonSerializer.SerializeToNode(new[]
        {
            new
            {
                kind = "locked_door_warp", tile_x = 12, tile_y = 10, target_location = "AdventureGuild",
                allowed_now = !notice && time >= 1400, time_unrestricted_on_capture_date = notice,
                adventure_guild_notice = notice, allowed_on_capture_date = !notice, effective_open_time = 1400, close_time = 2600
            }
        });
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var row = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["exploration.visit_location"]).Options[0].EventCandidates);
        Assert.Equal(!notice, row.AllowedToday);
        Assert.Equal(!notice && time >= 1400, row.AllowedNow);
        Assert.Equal(!notice && time < 1400 ? 1400 : (int?)null, row.NextOpenTime);
        Assert.Equal(notice, row.GateReasons.Contains("route_gate_adventure_guild_notice"));
    }

    [Fact]
    public void BuySuppliesExcludesFishShopGoneFishingDoorForTheWholeCaptureDate()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuyPreviewSnapshot("""
              {
                "item_id":"BambooPole",
                "qualified_item_id":"(T)BambooPole",
                "display_name":"Bamboo Pole",
                "price":500,
                "stock":1,
                "infinite_stock":false,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """, routeGraphExtra: """
              ,{"kind":"locked_door_warp","from_location":"Beach","from_x":30,"from_y":33,"target_location":"FishShop","target_x":5,"target_y":9,"resolved":true,"gate":{"allowed_now":false,"allowed_on_capture_date":false,"time_unrestricted_on_capture_date":true,"time_allowed":true,"friendship_allowed":true,"festival_closed":false,"seed_shop_wednesday_closed":false,"fish_shop_gone_fishing_closed":true,"effective_open_time":900,"close_time":1700,"unresolved_reason":null}}
            """, shopId: "FishShop"), new[] { "economy.buy_supplies" })
            .Options[0];

        var gate = Assert.Single(option.EventCandidates);
        Assert.False(gate.Available);
        Assert.False(gate.AllowedNow);
        Assert.False(gate.AllowedToday);
        Assert.Null(gate.NextOpenTime);
        Assert.Contains("fish_shop_gone_fishing_closed", gate.BlockReasons);
        Assert.Empty(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.fish-shop-day-one",
                CurrentTime = 900,
                Options = new[] { option }
            }));
    }

    [Fact]
    public void BuySuppliesRetainsRouteWhenEndpointAndEntranceOpenLaterToday()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuyPreviewSnapshot("""
              {
                "item_id":"378",
                "qualified_item_id":"(O)378",
                "display_name":"Copper Ore",
                "price":150,
                "stock":2147483647,
                "infinite_stock":true,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """, endpointAllowed: false, endpointExtra:
                ",\"direct_time_gate_known\":true,\"direct_time_allowed\":false,\"open_time\":1000,\"close_time\":1700",
                routeGraphExtra: """
              ,{"kind":"locked_door_warp","from_location":"Town","from_x":1,"from_y":1,"target_location":"Blacksmith","target_x":3,"target_y":4,"resolved":true,"gate":{"allowed_now":false,"allowed_on_capture_date":true,"time_allowed":false,"friendship_allowed":true,"festival_closed":false,"seed_shop_wednesday_closed":false,"effective_open_time":1100,"close_time":1600,"unresolved_reason":null}}
            """), new[] { "economy.buy_supplies" })
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available);
        Assert.True(candidate.AllowedToday);
        Assert.Equal(1100, candidate.NextOpenTime);
        Assert.Equal(1100, candidate.EffectiveOpenTime);
        Assert.Equal(1600, candidate.ClosesAt);
        Assert.Contains("shop_endpoint_not_open_yet", candidate.GateReasons);
        Assert.Contains("shop_entrance_not_open_yet", candidate.GateReasons);
        Assert.DoesNotContain(
            "shop_endpoint_direct_time_gate_blocked",
            candidate.BlockReasons);
    }

    [Fact]
    public void BuySuppliesExcludesRemoteDialogueShopWhenRuntimeOwnerIsNotAtCounter()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuyPreviewSnapshot("""
              {
                "item_id":"378",
                "qualified_item_id":"(O)378",
                "display_name":"Copper Ore",
                "price":150,
                "stock":2147483647,
                "infinite_stock":true,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """, endpointAllowed: false, endpointExtra:
                ",\"direct_time_allowed\":true,\"owner_service_status\":{\"owner_required\":true,\"owner_npc\":\"Clint\",\"owner_found\":false,\"in_service_area\":false,\"block_reason\":\"owner_npc_not_in_current_location\"}"),
                new[] { "economy.buy_supplies" })
            .Options[0];

        var gate = Assert.Single(option.EventCandidates);
        Assert.False(gate.Available);
        Assert.False(gate.AllowedToday);
        Assert.Contains("owner_npc_not_in_current_location", gate.BlockReasons);
        Assert.DoesNotContain("shop_endpoint_direct_time_gate_blocked", gate.BlockReasons);
        Assert.Empty(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.owner-away",
                CurrentTime = 1850,
                Options = new[] { option }
            }));
    }

    [Fact]
    public void BuySuppliesExcludesDialogueShopWhenNativeScheduleHasNoServiceWindowToday()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuyPreviewSnapshot("""
              {
                "item_id":"178",
                "qualified_item_id":"(O)178",
                "display_name":"Hay",
                "price":50,
                "stock":2147483647,
                "infinite_stock":true,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """, endpointAllowed: false, endpointExtra:
                ",\"direct_time_allowed\":true,\"parsed\":{\"kind\":\"dialogue_shop\",\"shop_id\":\"AnimalShop\",\"owner_npc\":\"Marnie\",\"owner_service_area\":{\"x\":10,\"y\":13,\"width\":5,\"height\":3}},\"owner_service_status\":{\"owner_required\":true,\"owner_npc\":\"Marnie\",\"owner_found\":false,\"in_service_area\":false,\"block_reason\":\"owner_npc_not_in_current_location\"}",
                routeGraphExtra: AnimalShopEntranceGate(),
                currentTime: 700,
                shopId: "AnimalShop",
                npcScheduleState: LoadedOwnerScheduleState(700, """
                  {
                    "time":810,
                    "target_location_name":"SeedShop",
                    "target_tile_x":11,
                    "target_tile_y":20,
                    "facing_direction":2,
                    "end_behavior":null,
                    "end_message":null,
                    "route_count":0,
                    "adjacent_route_pixel_distance":0
                  },
                  {
                    "time":1200,
                    "target_location_name":"AnimalShop",
                    "target_tile_x":24,
                    "target_tile_y":15,
                    "facing_direction":3,
                    "end_behavior":null,
                    "end_message":null,
                    "route_count":0,
                    "adjacent_route_pixel_distance":0
                  }
                """)), new[] { "economy.buy_supplies" })
            .Options[0];

        var gate = Assert.Single(option.EventCandidates);
        Assert.False(gate.Available);
        Assert.False(gate.AllowedToday);
        Assert.Contains(
            "shop_owner_has_no_service_window_today",
            gate.BlockReasons);
        Assert.Empty(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.marnie-monday",
                CurrentTime = 700,
                Options = new[] { option }
            }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuySuppliesDefersDialogueShopToExactFutureOwnerServiceWindow(bool viaFarm)
    {
        var snapshot = BuyPreviewSnapshot("""
              {
                "item_id":"178",
                "qualified_item_id":"(O)178",
                "display_name":"Hay",
                "price":50,
                "stock":2147483647,
                "infinite_stock":true,
                "currency_balance":500,
                "executor_purchase_preview_enabled":true,
                "executor_block_reasons":[]
              }
            """, endpointAllowed: false, endpointExtra:
                ",\"direct_time_allowed\":true,\"parsed\":{\"kind\":\"dialogue_shop\",\"shop_id\":\"AnimalShop\",\"owner_npc\":\"Marnie\",\"owner_service_area\":{\"x\":10,\"y\":13,\"width\":5,\"height\":3}},\"owner_service_status\":{\"owner_required\":true,\"owner_npc\":\"Marnie\",\"owner_found\":false,\"in_service_area\":false,\"block_reason\":\"owner_npc_not_in_current_location\"}",
                routeGraphExtra: AnimalShopEntranceGate(),
                currentTime: 700,
                shopId: "AnimalShop",
                npcScheduleState: LoadedOwnerScheduleState(700, """
                  {
                    "time":900,
                    "target_location_name":"AnimalShop",
                    "target_tile_x":12,
                    "target_tile_y":14,
                    "facing_direction":2,
                    "end_behavior":null,
                    "end_message":null,
                    "route_count":0,
                    "adjacent_route_pixel_distance":0
                  },
                  {
                    "time":1600,
                    "target_location_name":"Forest",
                    "target_tile_x":1,
                    "target_tile_y":1,
                    "facing_direction":3,
                    "end_behavior":null,
                    "end_message":null,
                    "route_count":0,
                    "adjacent_route_pixel_distance":0
                  }
                """));
        if (viaFarm)
        {
            var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!.AsObject();
            locations["route_graph"]!["value"]!["edges"]![0]!["target_location"] = "Farm";
            locations["route_connectors"]!["value"]!["connectors"]![0]!["target_location"] = "Farm";
            snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        }
        var option = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "economy.buy_supplies" }).Options[0];
        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available);
        Assert.False(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Equal(900, candidate.NextOpenTime);
        Assert.Equal(900, candidate.EffectiveOpenTime);
        Assert.Equal(1600, candidate.ClosesAt);
        Assert.Contains("shop_entrance_not_open_yet", candidate.GateReasons);
        Assert.Equal(viaFarm, candidate.Parameters.Any(p => p.Name == "shop_route.intermediate_warp_open" && p.Value == "true"));
        Assert.Contains(
            "shop_owner_service_window_not_open_yet",
            candidate.GateReasons);
        Assert.DoesNotContain(
            "shop_owner_has_no_service_window_today",
            candidate.BlockReasons);
    }

    [Fact]
    public void BuySuppliesDoesNotChooseRouteWhoseTailReentersCurrentLocation()
    {
        var snapshot = BuyPreviewOscillationSnapshot();
        var routeCandidates = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" })
            .Options[0]
            .EventCandidates;
        Assert.Contains(routeCandidates, candidate =>
            candidate.Available &&
            candidate.Kind == "clear_obstacle_tile" &&
            candidate.Parameters.Any(parameter =>
                parameter.Name == "route_repair.expected_target_location" &&
                parameter.Value == "BusStop"));

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "economy.buy_supplies" })
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.Equal("clear_obstacle_tile", candidate.Kind);
        Assert.Equal("purchase:AnimalShop:(BC)45:route:Farm:1,0", candidate.CandidateId);
        Assert.True(candidate.Available);
        Assert.Empty(candidate.BlockReasons);
        Assert.DoesNotContain("Backwoods", candidate.CandidateId, StringComparison.Ordinal);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "route_repair.expected_target_location" &&
            parameter.Value == "BusStop");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "purchase_route.remaining_connector_count" &&
            parameter.Value == "3");
    }

    private static SnapshotEnvelope BuyPreviewOscillationSnapshot()
    {
        return Snapshot("""
        {
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "season": {"value":"spring","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "money": {"value":10000,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "seed_inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm": {
            "crop_catalog": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "shops": {"value":{"stores_closed_for_festival":false,"shops":[{"shop_id":"AnimalShop","stock_preview":{"kind":"shop_stock_preview","shop_id":"AnimalShop","entries":[{"item_id":"45","qualified_item_id":"(BC)45","display_name":"Barn","price":6000,"stock":1,"infinite_stock":false,"currency_balance":10000,"executor_purchase_preview_enabled":true,"executor_block_reasons":[]}]}}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "collision_grid": {"value":{"location_id":"Farm","width":4,"height":2,"notable_tiles":[{"tile_x":1,"tile_y":0,"collision_blocked":true},{"tile_x":1,"tile_y":1,"collision_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_connectors": {"value":{"location_id":"Farm","connectors":[{"kind":"warp","tile_x":0,"tile_y":1,"target_location":"Backwoods","target_x":0,"target_y":0,"resolved":true},{"kind":"warp","tile_x":3,"tile_y":0,"target_location":"BusStop","target_x":0,"target_y":0,"resolved":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_graph": {"value":{"edges":[
              {"kind":"warp","from_location":"Farm","from_x":0,"from_y":1,"target_location":"Backwoods","target_x":0,"target_y":0,"resolved":true},
              {"kind":"warp","from_location":"Backwoods","from_x":0,"from_y":0,"target_location":"Farm","target_x":0,"target_y":1,"resolved":true},
              {"kind":"warp","from_location":"Farm","from_x":3,"from_y":0,"target_location":"BusStop","target_x":0,"target_y":0,"resolved":true},
              {"kind":"warp","from_location":"BusStop","from_x":0,"from_y":0,"target_location":"Town","target_x":0,"target_y":0,"resolved":true},
              {"kind":"building_door","from_location":"Town","from_x":0,"from_y":0,"target_location":"AnimalShop","target_x":0,"target_y":0,"resolved":true},
              {"kind":"shop_endpoint","from_location":"AnimalShop","from_x":1,"from_y":1,"shop_id":"AnimalShop","action_type":"AnimalShop","allowed_now":true,"resolved":false}
            ]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "map": {"value":{"id":"Farm"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "objects": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "terrain_features": {"value":[{"tile_x":1,"tile_y":0,"type":"Grass"},{"tile_x":1,"tile_y":1,"type":"Grass"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "shop_action_tiles": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """);
    }

    [Fact]
    public void BuySuppliesBlocksWhenNoShopStockEntryPassesValueGates()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(BuySnapshot(entryOverride: """
              {
                "item_id":"472",
                "qualified_item_id":"(O)472",
                "price":20,
                "stock":0,
                "infinite_stock":false,
                "can_buy_item":true,
                "can_afford_one_with_currency":false,
                "can_afford_one_with_trade_item":true,
                "could_inventory_accept":true,
                "executor_purchase_enabled":false
              }
            """), new[] { "economy.buy_supplies" })
            .Options[0];

        Assert.False(option.Available);
        Assert.Equal("blocked", option.Status);
        Assert.Contains("no_value_available_purchase_candidates", option.BlockingReasons);
        Assert.Contains("shop_item_out_of_stock", option.BlockingReasons);
        Assert.Contains("insufficient_currency_for_purchase", option.BlockingReasons);
        Assert.DoesNotContain("purchase_executor_disabled", option.BlockingReasons);
        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("shop_item_out_of_stock", candidate.BlockReasons);
    }

    [Fact]
    public void SellItemsAvailableWhenUnprotectedInventoryCandidateExists()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellSnapshot(inventoryItemOverride: """
              {
                "slot_index":0,
                "qualified_item_id":"(O)24",
                "stack":3,
                "category":-75,
                "can_be_shipped":true,
                "sell_to_store_price":35,
                "sale_price":35,
                "protected_from_auto_sell":false,
                "auto_sell_protection_reasons":[],
                "is_empty":false
              }
            """), new[] { "economy.sell_items" })
            .Options[0];

        Assert.False(option.Available);
        Assert.True(option.ReadEligible);
        Assert.Equal("unbound", option.BindingStatus);
        Assert.Equal("not_evaluated", option.CompileStatus);
        Assert.False(option.PreviewOnly);
        Assert.DoesNotContain("no_value_available_sell_candidates", option.BlockingReasons);
        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.True(candidate.Available);
        Assert.Equal("sell_shop_item", candidate.Kind);
        Assert.Equal(0, candidate.SlotIndex);
        Assert.False(candidate.CanShip);
        Assert.True(candidate.CanShopSell);
        Assert.Equal("SeedShop", candidate.ShopId);
        Assert.Equal(35, candidate.UnitPrice);
        Assert.Equal(105, candidate.TotalValue);
    }

    [Fact]
    public void SellItemsUsesTransparentShopTagsToCompileRollingRouteBeforeMenuOpens()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellPreviewSnapshot("""
              {
                "slot_index":0,
                "item_id":"24",
                "qualified_item_id":"(O)24",
                "display_name":"Parsnip",
                "stack":3,
                "category":-75,
                "context_tags":["category_vegetable","item_parsnip"],
                "sell_to_store_price":35,
                "protected_from_auto_sell":false,
                "auto_sell_protection_reasons":[],
                "is_empty":false
              }
            """), new[] { "economy.sell_items" })
            .Options[0];

        Assert.Empty(option.EconomicCandidates);
        Assert.DoesNotContain(
            "no_value_available_sell_candidates",
            option.BlockingReasons);
        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available);
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Equal("SeedShop", candidate.ShopId);
        Assert.Equal(0, candidate.SlotIndex);
        Assert.Equal("(O)24", candidate.QualifiedItemId);
        Assert.Equal(3, candidate.Quantity);
        Assert.Equal(35, candidate.UnitPrice);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.option_id" &&
            parameter.Value == "economy.sell_items");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.slot_index" &&
            parameter.Value == "0");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.expected_unit_price" &&
            parameter.Value == "35");

        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.sell.1",
                CurrentTime = 900,
                Options = new[] { option }
            }));
        var routeStep = Assert.Single(new DailyPlanCompiler()
            .Compile(new[] { ranked }, "state.sell.1")
            .Steps);
        Assert.Equal("traverse_connector", routeStep.Kind);
        Assert.Contains(routeStep.Parameters, parameter =>
            parameter.Name == "sale_route.remaining_connector_count");
        Assert.Contains(routeStep.Parameters, parameter =>
            parameter.Name == "continuation.expected_unit_price" &&
            parameter.Value == "35");
    }

    [Theory]
    [InlineData(0, 900, 6)]
    [InlineData(0, 1000, 2)]
    [InlineData(null, 900, 2)]
    [InlineData(500, 900, 2)]
    public void ShopPrefersEquivalentPublicDoorButDoesNotInferAccess(int? secondMinimum, int secondOpen, int expectedX)
    {
        var snapshot = SellPreviewSnapshot("""
            {"slot_index":0,"item_id":"24","qualified_item_id":"(O)24","stack":3,"category":-75,
             "context_tags":["category_vegetable"],"sell_to_store_price":35,
             "protected_from_auto_sell":false,"auto_sell_protection_reasons":[],"is_empty":false}
            """);
        var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!.AsObject();
        var edges = locations["route_graph"]!["value"]!["edges"]!.AsArray();
        edges.RemoveAt(0);
        var connectors = locations["route_connectors"]!["value"]!["connectors"]!.AsArray();
        connectors.Clear();
        var gates = new JsonArray();
        foreach (var x in new[] { 2, 6 })
        {
            var minimum = x == 2 ? 500 : secondMinimum;
            var open = x == 2 ? 900 : secondOpen;
            var gate = new
            {
                kind = "locked_door_warp", tile_x = x, tile_y = 3, target_location = "SeedShop",
                target_x = x, target_y = 4, npc_name = minimum > 0 ? "Resident" : null, min_friendship = minimum,
                effective_open_time = open, close_time = 2000, allowed_now = open == 900, time_allowed = open == 900,
                friendship_allowed = true, allowed_on_capture_date = true, festival_closed = false
            };
            gates.Add(JsonSerializer.SerializeToNode(gate));
            connectors.Add(JsonSerializer.SerializeToNode(new { gate.kind, gate.tile_x, gate.tile_y,
                gate.target_location, gate.target_x, gate.target_y, resolved = true }));
            edges.Add(JsonSerializer.SerializeToNode(new { gate.kind, from_location = "FarmHouse",
                from_x = x, from_y = 3, gate.target_location, gate.target_x, gate.target_y, resolved = true, gate }));
        }
        locations["route_gate_context"] = new JsonObject { ["value"] = new JsonObject { ["action_gates"] = gates } };
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var route = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "economy.sell_items" }).Options[0].EventCandidates);
        Assert.Equal(expectedX, route.TileX);
        Assert.Contains(route.Parameters, p => p.Name == "expected_arrival_tile_x" && p.Value == expectedX.ToString());
    }

    [Fact]
    public void SellItemsExcludesClosedShopBeforeRouteRanking()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellPreviewSnapshot("""
              {
                "slot_index":0,
                "item_id":"24",
                "qualified_item_id":"(O)24",
                "display_name":"Parsnip",
                "stack":3,
                "category":-75,
                "context_tags":["category_vegetable"],
                "sell_to_store_price":35,
                "protected_from_auto_sell":false,
                "auto_sell_protection_reasons":[],
                "is_empty":false
              }
            """, endpointAllowed: false), new[] { "economy.sell_items" })
            .Options[0];

        var gate = Assert.Single(option.EventCandidates);
        Assert.False(gate.Available);
        Assert.Equal("sale_service_gate", gate.Kind);
        Assert.Contains(
            "shop_endpoint_direct_time_gate_blocked",
            gate.BlockReasons);
        Assert.Contains(
            "no_value_available_sell_candidates",
            option.BlockingReasons);
    }

    [Fact]
    public void SellContinuationRebindsExactStackAfterShopMenuOpens()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellSnapshot("""
              {
                "slot_index":0,
                "item_id":"24",
                "qualified_item_id":"(O)24",
                "display_name":"Parsnip",
                "stack":3,
                "category":-75,
                "context_tags":["category_vegetable"],
                "sell_to_store_price":35,
                "protected_from_auto_sell":false,
                "auto_sell_protection_reasons":[],
                "is_empty":false
              }
            """), new[]
            {
                Candidate(
                    "economy.sell_items",
                    Parameter("continuation.option_id", "economy.sell_items"),
                    Parameter("continuation.shop_id", "SeedShop"),
                    Parameter("continuation.qualified_item_id", "(O)24"),
                    Parameter("continuation.slot_index", "0"),
                    Parameter("continuation.quantity", "3"),
                    Parameter("continuation.expected_unit_price", "35"))
            })
            .Options[0];

        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.True(candidate.Available);
        Assert.Equal("SeedShop", candidate.ShopId);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.expected_unit_price" &&
            parameter.Value == "35");

        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = "state.sell.menu",
                CurrentTime = 900,
                Options = new[] { option }
            }));
        var plan = new DailyPlanCompiler().Compile(
            new[] { ranked },
            "state.sell.menu");
        Assert.Equal("sell_shop_item", plan.Steps[0].Kind);
        Assert.Contains(plan.Steps[0].Parameters, parameter =>
            parameter.Name == "continuation.expected_unit_price" &&
            parameter.Value == "35");
    }

    [Fact]
    public void SellItemsRejectsShopWithNoCategoryOrTagAcceptance()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellSnapshot(
                inventoryItemOverride: """
                  {
                    "slot_index":0,
                    "qualified_item_id":"(O)24",
                    "stack":3,
                    "category":-75,
                    "context_tags":["item_parsnip"],
                    "sell_to_store_price":35,
                    "protected_from_auto_sell":false,
                    "auto_sell_protection_reasons":[],
                    "is_empty":false
                  }
                """,
                sellContextOverride: """
                  {"kind":"shop_sell_context","shop_id":"SeedShop","currency":0,"read_only":false,"safety_timer":0,"held_item_present":false,"storage_shop":false,"sell_percentage":1.0,"custom_on_sell_present":false,"categories_to_sell":[],"tag_groups_to_sell":[]}
                """), new[] { "economy.sell_items" })
            .Options[0];

        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.False(candidate.Available);
        Assert.False(candidate.CanShopSell);
        Assert.Contains("item_not_accepted_by_active_shop", candidate.BlockReasons);
    }

    [Fact]
    public void SellItemsUsesAllTagsAndNativeSellPercentage()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellSnapshot(
                inventoryItemOverride: """
                  {
                    "slot_index":0,
                    "item_id":"24",
                    "qualified_item_id":"(O)24",
                    "stack":3,
                    "category":-75,
                    "context_tags":["item_parsnip","color_yellow"],
                    "sell_to_store_price":35,
                    "protected_from_auto_sell":false,
                    "auto_sell_protection_reasons":[],
                    "is_empty":false
                  }
                """,
                sellContextOverride: """
                  {"kind":"shop_sell_context","shop_id":"TagShop","currency":0,"read_only":false,"safety_timer":0,"held_item_present":false,"storage_shop":false,"sell_percentage":0.5,"custom_on_sell_present":false,"categories_to_sell":[],"tag_groups_to_sell":[["item_parsnip","color_yellow"]]}
                """), new[] { "economy.sell_items" })
            .Options[0];

        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.True(candidate.Available);
        Assert.True(candidate.CanShopSell);
        Assert.Equal("TagShop", candidate.ShopId);
        Assert.Equal(17, candidate.UnitPrice);
        Assert.Equal(51, candidate.TotalValue);
    }

    [Fact]
    public void SellItemsBlocksWhenInventoryCandidatesAreProtected()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellSnapshot(inventoryItemOverride: """
              {
                "slot_index":0,
                "qualified_item_id":"(O)24",
                "stack":3,
                "category":-75,
                "can_be_shipped":true,
                "sell_to_store_price":35,
                "sale_price":35,
                "protected_from_auto_sell":true,
                "auto_sell_protection_reasons":["special_item"],
                "is_empty":false
              }
            """), new[] { "economy.sell_items" })
            .Options[0];

        Assert.False(option.Available);
        Assert.Equal("blocked", option.Status);
        Assert.Contains("no_value_available_sell_candidates", option.BlockingReasons);
        Assert.Contains("inventory_item_protected_from_auto_sell", option.BlockingReasons);
        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("inventory_item_protected_from_auto_sell", candidate.BlockReasons);
    }

    [Fact]
    public void SellItemsRejectsLegacyUnprotectedPlantableSeedProjection()
    {
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(SellSnapshot(
                inventoryItemOverride: """
                  {
                    "slot_index":0,
                    "item_id":"472",
                    "qualified_item_id":"(O)472",
                    "stack":15,
                    "category":-74,
                    "can_be_shipped":true,
                    "sell_to_store_price":10,
                    "sale_price":10,
                    "protected_from_auto_sell":false,
                    "auto_sell_protection_reasons":[],
                    "is_empty":false
                  }
                """,
                seedInventoryOverride: """
                  [{"slot_index":0,"item_id":"472","qualified_item_id":"(O)472","stack":15,"seed_id":"472","crop_catalog_match":true}]
                """), new[] { "economy.sell_items" })
            .Options[0];

        Assert.False(option.Available);
        Assert.Contains(
            "plantable_seed_requires_explicit_surplus_authorization",
            option.BlockingReasons);
        var candidate = Assert.Single(option.EconomicCandidates);
        Assert.False(candidate.Available);
        Assert.Contains(
            "plantable_seed_requires_explicit_surplus_authorization",
            candidate.BlockReasons);
    }

    [Fact]
    public void BoundRouteCandidateReusesCompilerTargetBranchGate()
    {
        var snapshot = Snapshot("""
        {
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "tile_x": {"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"width":20,"height":40,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"unsupported_for_route_training_count":1,"rows":[{"tile_x":12,"tile_y":34,"branch":"SkullDoor","route_training_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[]
            {
                Candidate("exploration.visit_location",
                    Parameter("target_tile_x", "12"),
                    Parameter("target_tile_y", "34"))
            })
            .Options[0];

        Assert.False(option.Available);
        Assert.Equal("blocked", option.Status);
        Assert.Contains("unsupported_route_action_branch_at_target", option.BlockingReasons);
        Assert.DoesNotContain("route_executor_disabled", option.BlockingReasons);
        Assert.DoesNotContain("queue_global_compiler_block", option.BlockingReasons);
    }

    [Fact]
    public void VisitLocationEmitsRouteConnectorEventCandidatesFromTransparentConnectors()
    {
        var snapshot = RouteConnectorSnapshot(routeTrainingBlocked: false);

        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" });
        var option = availability.Options[0];

        Assert.False(option.Available);
        Assert.True(option.ReadEligible);
        Assert.Equal("unbound", option.BindingStatus);
        Assert.Equal("not_evaluated", option.CompileStatus);
        Assert.False(option.PreviewOnly);
        Assert.DoesNotContain("route_executor_disabled", option.BlockingReasons);
        var candidate = Assert.Single(option.EventCandidates);
        Assert.Equal(
            "route:Farm:12,10:warp:to=Town:arrival=1,2",
            candidate.CandidateId);
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.True(candidate.Available);
        Assert.Equal("Farm", candidate.LocationId);
        Assert.Equal(12, candidate.TileX);
        Assert.Equal(10, candidate.TileY);
        Assert.Equal("player.tile=12,10;route_source_location=Farm;route_connector=warp;expected_target_location=Town;route_connector_resolved=true;route_training_scope=exact_current_cross_location_connector;fresh_snapshot_replan_required=true;expected_arrival_tile=1,2", candidate.ExpectedEffect);
        var expectedTicks =
            ConnectorRouteExecutionBudgetPolicy.EstimatedTicks(1);
        Assert.Equal(expectedTicks, candidate.EstimatedTicks);
        Assert.Empty(candidate.BlockReasons);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "execution_option_id" && parameter.Value == "executor.traverse_connector");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "connector_kind" && parameter.Value == "warp");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_target_location" && parameter.Value == "Town");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_arrival_tile_x" && parameter.Value == "1");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_arrival_tile_y" && parameter.Value == "2");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "estimated_ticks" &&
            parameter.Value == expectedTicks.ToString());
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "route.source_location_id" &&
            parameter.Value == "Farm");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "route.snapshot_policy" &&
            parameter.Value == "one_connector_then_fresh_snapshot");

        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            availability,
            "daily.closed_loop"));
        Assert.Equal("exploration.visit_location", ranked.OptionId);
        var plan = new DailyPlanCompiler().Compile(
            new[] { ranked },
            snapshot.StateHash,
            "daily.closed_loop");
        var step = Assert.Single(plan.Steps);
        Assert.Equal("traverse_connector", step.Kind);
        Assert.Contains(step.Parameters, parameter =>
            parameter.Name == "route.training_scope" &&
            parameter.Value == "exact_current_cross_location_connector");
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.traverse_connector", item.OptionId);
        Assert.Contains(item.NormalizedCommand.Parameters, parameter =>
            parameter.Name == "route.snapshot_policy" &&
            parameter.Value == "one_connector_then_fresh_snapshot");
    }

    [Fact]
    public void VisitLocationDefersOrdinaryWarpUntilActiveFestivalEnds()
    {
        var snapshot = RouteConnectorSnapshot(
            routeTrainingBlocked: false,
            activeFestivalTransitClosed: true);

        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" });
        var option = availability.Options[0];
        var candidate = Assert.Single(option.EventCandidates);

        Assert.False(candidate.Available);
        Assert.Equal("windowed_route_connector", candidate.AvailabilityClass);
        Assert.False(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Equal(1410, candidate.NextOpenTime);
        Assert.Equal(1410, candidate.EffectiveOpenTime);
        Assert.Equal(2600, candidate.ClosesAt);
        Assert.Contains(
            "route_gate_active_festival_ordinary_transit_closed",
            candidate.GateReasons);
        Assert.Contains(
            "connector_active_festival_transit_closed",
            candidate.BlockReasons);

        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            availability,
            "daily.closed_loop"));
        Assert.Equal("deferred", ranked.TimelineStatus);
        Assert.Equal(1410, ranked.ScheduledStartTime);
        var plan = new DailyPlanCompiler().Compile(
            new[] { ranked },
            snapshot.StateHash,
            "daily.closed_loop");
        Assert.Equal("wait_ticks", Assert.Single(plan.Steps).Kind);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.wait_ticks", Assert.Single(queue.Items).OptionId);
    }

    [Fact]
    public void VisitLocationRollsMorningFestivalWaitUntilTheTransitGateOpens()
    {
        var snapshot = RouteConnectorSnapshot(
            routeTrainingBlocked: false,
            activeFestivalTransitClosed: true,
            currentTime: 640);

        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" });
        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            availability,
            "daily.closed_loop"));

        Assert.Equal("deferred", ranked.TimelineStatus);
        Assert.Equal(1410, ranked.ScheduledStartTime);
        Assert.Equal(27000, ranked.ScheduledWaitCost);
        var plan = new DailyPlanCompiler().Compile(
            new[] { ranked },
            snapshot.StateHash,
            "daily.closed_loop");
        var wait = Assert.Single(plan.Steps);
        Assert.Equal("wait_ticks", wait.Kind);
        Assert.Equal(600, wait.WaitTicks);
        Assert.Contains(
            "rolling_horizon_wait_then_refresh_snapshot",
            Assert.Single(plan.CandidateAudit).Reasons);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.wait_ticks", Assert.Single(queue.Items).OptionId);
        Assert.Empty(new EventCandidateTimelineScheduler().Schedule(
            new[] { ranked },
            640,
            maxWaitTicks: 21600));
    }

    [Fact]
    public void VisitLocationFailsClosedForUnresolvedOrSameLocationConnector()
    {
        foreach (var snapshot in new[]
        {
            RouteConnectorSnapshot(
                routeTrainingBlocked: false,
                resolved: false),
            RouteConnectorSnapshot(
                routeTrainingBlocked: false,
                targetLocation: "Farm")
        })
        {
            var option = new CandidateOptionAvailabilityEvaluator()
                .Evaluate(snapshot, new[] { "exploration.visit_location" })
                .Options[0];
            var candidate = Assert.Single(option.EventCandidates);

            Assert.False(candidate.Available);
            Assert.Contains(candidate.BlockReasons, reason =>
                reason is "route_connector_unresolved" or
                    "route_connector_cross_location_target_required");
            Assert.Contains(
                "no_available_route_connector_candidates",
                option.BlockingReasons);
        }
    }

    [Fact]
    public void RouteConnectorEventCandidateKeepsCompilerBlockReasonsAtCandidateLevel()
    {
        var snapshot = RouteConnectorSnapshot(routeTrainingBlocked: true);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" })
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("unsupported_route_action_branch_at_target", candidate.BlockReasons);
        Assert.DoesNotContain("queue_global_compiler_block", candidate.BlockReasons);
        Assert.Equal("blocked", option.Status);
        Assert.Contains("no_available_route_connector_candidates", option.BlockingReasons);
        Assert.Contains("unsupported_route_action_branch_at_target", option.BlockingReasons);
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    public void RouteConnectorUsesNativeTimeOverrideWithoutIgnoringHardGates(
        bool allowedNow, bool timeUnrestricted, bool festivalClosed, bool removeNominalWindow)
    {
        var snapshot = RouteConnectorSnapshot(routeTrainingBlocked: false, targetLocation: "SeedShop", currentTime: 600);
        var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!.AsObject();
        locations["route_connectors"]!["value"]!["connectors"]![0]!["kind"] = "locked_door_warp";
        locations["route_action_branch_coverage"]!["value"]!["rows"]![0]!["branch"] = "LockedDoorWarp";
        locations["route_gate_context"]!["value"]!["action_gates"] = JsonSerializer.SerializeToNode(new[]
        {
            new
            {
                kind = "locked_door_warp", tile_x = 12, tile_y = 10, target_location = "SeedShop",
                allowed_now = allowedNow, time_unrestricted_on_capture_date = timeUnrestricted,
                effective_open_time = 900, close_time = 2100, festival_closed = festivalClosed
            }
        });
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var candidate = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" }).Options[0].EventCandidates);

        Assert.Equal(allowedNow, candidate.AllowedNow);
        Assert.Equal(removeNominalWindow ? null : 900, candidate.EffectiveOpenTime);
        Assert.Equal(removeNominalWindow ? null : 2100, candidate.ClosesAt);
        if (festivalClosed) Assert.False(candidate.AllowedToday);
    }

    [Fact]
    public void VisitLocationEmitsRouteRepairClearObstacleCandidateWhenConnectorTileIsClearable()
    {
        var snapshot = Snapshot("""
        {
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "objects": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "terrain_features": {"value":[{"tile_x":12,"tile_y":10,"type":"Grass"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "map": {"value":{"id":"Farm"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"Farm","width":20,"height":20,"notable_tiles":[{"tile_x":12,"tile_y":10,"collision_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_connectors": {"value":{"location_id":"Farm","connector_count":1,"connectors":[{"kind":"warp","tile_x":12,"tile_y":10,"target_location":"Town","target_x":1,"target_y":2,"resolved":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[{"tile_x":12,"tile_y":10,"branch":"Warp","route_training_blocked":false}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" })
            .Options[0];

        Assert.False(option.Available);
        Assert.True(option.ReadEligible);
        Assert.Equal("unbound", option.BindingStatus);
        Assert.Equal("not_evaluated", option.CompileStatus);
        Assert.DoesNotContain("route_executor_disabled", option.BlockingReasons);
        var route = Assert.Single(option.EventCandidates, candidate => candidate.Kind == "route_connector_tile");
        Assert.False(route.Available);
        Assert.Contains("route_path_target_blocked_by_collision_grid", route.BlockReasons);
        var repair = Assert.Single(option.EventCandidates, candidate => candidate.Kind == "clear_obstacle_tile");
        Assert.True(repair.Available);
        Assert.Equal("route_repair_clearable_obstacle", repair.AvailabilityClass);
        Assert.StartsWith("route-repair:route:Farm:12,10:warp:to=Town:arrival=1,2:clear:Farm:12,10:grass", repair.CandidateId);
        Assert.Equal("route_repair_for=route:Farm:12,10:warp:to=Town:arrival=1,2;route_repair_expected_target_location=Town;fresh_snapshot_replan_required=true;move_to_adjacent=11,10;current_location.obstacle[12,10]=clear;clear_kind=grass;source=Grass;max_tool_swings=8", repair.ExpectedEffect);
        Assert.Contains(repair.Parameters, parameter =>
            parameter.Name == "route_repair.snapshot_policy" &&
            parameter.Value == "clear_one_obstacle_then_fresh_snapshot");

        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            new CandidateOptionAvailabilityEvaluator().Evaluate(
                snapshot,
                new[] { "exploration.visit_location" }),
            "daily.closed_loop"));
        Assert.Equal("clear_obstacle_tile", ranked.Kind);
        var plan = new DailyPlanCompiler().Compile(
            new[] { ranked },
            snapshot.StateHash,
            "daily.closed_loop");
        Assert.Contains(plan.Steps, step =>
            step.Kind == "clear_obstacle" &&
            step.Parameters.Any(parameter =>
                parameter.Name == "route_repair.candidate_id"));
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Contains(queue.Items, item =>
            item.OptionId == "executor.clear_obstacle" &&
            item.NormalizedCommand.Parameters.Any(parameter =>
                parameter.Name == "route_repair.snapshot_policy"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VisitLocationEmitsRouteRepairClearObstacleCandidateWhenPathSegmentIsClearable(bool missingToolShortcut)
    {
        var snapshot = Snapshot("""
        {
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "objects": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "terrain_features": {"value":[{"tile_x":1,"tile_y":0,"type":"Grass"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "map": {"value":{"id":"Farm"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"Farm","width":4,"height":1,"notable_tiles":[{"tile_x":1,"tile_y":0,"collision_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_connectors": {"value":{"location_id":"Farm","connector_count":1,"connectors":[{"kind":"warp","tile_x":3,"tile_y":0,"target_location":"Town","target_x":1,"target_y":2,"resolved":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[{"tile_x":3,"tile_y":0,"branch":"Warp","route_training_blocked":false}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """);

        if (missingToolShortcut)
        {
            var location = JsonNode.Parse(snapshot.State["current_location"].GetRawText())!.AsObject();
            location["objects"]!["value"] = JsonNode.Parse("""
                [{"tile_x":1,"tile_y":0,"qualified_item_id":"(O)294","name":"Twig","clear_kind":"twig","clear_obstacle_executor_status":"blocked_required_axe_missing"}]
                """);
            location["terrain_features"]!["value"] = JsonNode.Parse("""
                [{"tile_x":1,"tile_y":1,"type":"Grass"},{"tile_x":2,"tile_y":1,"type":"Grass"}]
                """);
            snapshot.State["current_location"] = JsonSerializer.SerializeToElement(location);
            var locations = JsonNode.Parse(snapshot.State["locations"].GetRawText())!.AsObject();
            locations["collision_grid"]!["value"]!["height"] = 2;
            locations["collision_grid"]!["value"]!["notable_tiles"]!.AsArray().Add(JsonNode.Parse("""
                {"tile_x":1,"tile_y":1,"collision_blocked":true}
                """));
            locations["collision_grid"]!["value"]!["notable_tiles"]!.AsArray().Add(JsonNode.Parse("""
                {"tile_x":2,"tile_y":1,"collision_blocked":true}
                """));
            snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        }

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" })
            .Options[0];

        var route = Assert.Single(option.EventCandidates, candidate => candidate.Kind == "route_connector_tile");
        Assert.False(route.Available);
        Assert.Contains("route_path_blocked_by_collision_grid", route.BlockReasons);
        var repair = Assert.Single(option.EventCandidates, candidate => candidate.Kind == "clear_obstacle_tile");
        Assert.True(repair.Available);
        if (missingToolShortcut)
        {
            Assert.EndsWith(":clear:Farm:1,1:grass", repair.CandidateId, StringComparison.Ordinal);
            return;
        }
        Assert.StartsWith("route-repair:route:Farm:3,0:warp:to=Town:arrival=1,2:clear:Farm:1,0:grass", repair.CandidateId);
        Assert.Equal("route_repair_for=route:Farm:3,0:warp:to=Town:arrival=1,2;route_repair_expected_target_location=Town;fresh_snapshot_replan_required=true;move_to_adjacent=0,0;current_location.obstacle[1,0]=clear;clear_kind=grass;source=Grass;max_tool_swings=8", repair.ExpectedEffect);
    }

    [Fact]
    public void ClearObstacleCandidateIsBlockedWhenTransparentEnergyIsInsufficient()
    {
        var snapshot = Snapshot("""
        {
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "objects": {"value":[{"tile_x":1,"tile_y":0,"qualified_item_id":"(O)343","name":"Stone"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "terrain_features": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "map": {"value":{"id":"Farm"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"Farm","width":4,"height":1,"notable_tiles":[{"tile_x":1,"tile_y":0,"collision_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.clear_obstacle" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        Assert.Equal("blocked", option.Status);
        var candidate = Assert.Single(option.EventCandidates);
        Assert.False(candidate.Available);
        Assert.Equal(2, candidate.EnergyCost);
        Assert.Contains("insufficient_energy_for_clear_obstacle", candidate.BlockReasons);
        Assert.Contains("no_available_clear_obstacle_candidates", option.BlockingReasons);
    }

    [Fact]
    public void VisitLocationDoesNotEmitRouteRepairCandidateWhenClearEnergyBudgetIsInsufficient()
    {
        var snapshot = Snapshot("""
        {
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "objects": {"value":[{"tile_x":1,"tile_y":0,"qualified_item_id":"(O)343","name":"Stone"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "terrain_features": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "map": {"value":{"id":"Farm"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"Farm","width":4,"height":1,"notable_tiles":[{"tile_x":1,"tile_y":0,"collision_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_connectors": {"value":{"location_id":"Farm","connector_count":1,"connectors":[{"kind":"warp","tile_x":3,"tile_y":0,"target_location":"Town","target_x":1,"target_y":2,"resolved":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[{"tile_x":3,"tile_y":0,"branch":"Warp","route_training_blocked":false}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "exploration.visit_location" })
            .Options[0];

        Assert.Single(option.EventCandidates, candidate => candidate.Kind == "route_connector_tile");
        Assert.DoesNotContain(option.EventCandidates, candidate => candidate.Kind == "clear_obstacle_tile");
    }

    [Fact]
    public void ClearObstacleCandidateIsBlockedWhenItWouldExceedDayTimeBudget()
    {
        var snapshot = Snapshot("""
        {
          "time": {
            "time": {"value":2559,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "objects": {"value":[{"tile_x":1,"tile_y":0,"qualified_item_id":"(O)343","name":"Stone"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "terrain_features": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "map": {"value":{"id":"Farm"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"Farm","width":4,"height":1,"notable_tiles":[{"tile_x":1,"tile_y":0,"collision_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.clear_obstacle" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("clear_obstacle_would_exceed_day_time_budget", candidate.BlockReasons);
        Assert.Contains("no_available_clear_obstacle_candidates", option.BlockingReasons);
    }

    [Fact]
    public void BoundInteractCandidateReusesCompilerMissingTargetGate()
    {
        var snapshot = InteractSnapshot(menuOpen: false, branch: "OpenShop", blocked: false);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { Candidate("executor.interact") }, includeExecutorCalibrationOptions: true)
            .Options[0];

        Assert.False(option.Available);
        Assert.Equal("blocked", option.Status);
        Assert.Equal("unbound", option.BindingStatus);
        Assert.Equal("not_evaluated", option.CompileStatus);
        Assert.DoesNotContain("interact_target_tile_required", option.BlockingReasons);
        Assert.DoesNotContain("interact_executor_disabled", option.BlockingReasons);
        Assert.DoesNotContain("queue_global_compiler_block", option.BlockingReasons);
    }

    [Fact]
    public void ValidBoundInteractCandidateIsAvailable()
    {
        var snapshot = InteractSnapshot(menuOpen: false, branch: "OpenShop", blocked: false);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[]
            {
                Candidate("executor.interact",
                    Parameter("target_tile_x", "11"),
                    Parameter("target_tile_y", "10"),
                    Parameter("interaction_kind", "map_action"),
                    Parameter("expected_action_type", "OpenShop"))
            }, includeExecutorCalibrationOptions: true)
            .Options[0];

        Assert.True(option.Available);
        Assert.Equal("bound", option.BindingStatus);
        Assert.Equal("ready", option.CompileStatus);
        Assert.False(option.PreviewOnly);
        Assert.True(option.ExecutorEnabled);
        Assert.DoesNotContain("interact_executor_disabled", option.BlockingReasons);
        Assert.DoesNotContain("interact_expected_action_type_mismatch", option.BlockingReasons);
        Assert.DoesNotContain("queue_global_compiler_block", option.BlockingReasons);
    }

    [Fact]
    public void InteractOptionEmitsEndpointCandidatesWithMoveToAdjacentPreview()
    {
        var snapshot = InteractEndpointSnapshot(menuOpen: false, branch: "OpenShop", routeTrainingBlocked: false);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        Assert.False(option.Available);
        Assert.Equal("unbound", option.Status);
        Assert.Equal("unbound", option.BindingStatus);
        Assert.Equal("not_evaluated", option.CompileStatus);
        Assert.DoesNotContain("interact_target_tile_required", option.BlockingReasons);
        Assert.DoesNotContain("interact_executor_disabled", option.BlockingReasons);
        var candidate = Assert.Single(option.EventCandidates);
        Assert.Equal("interact:Town:11,10:OpenShop:SeedShop", candidate.CandidateId);
        Assert.Equal("interact_endpoint", candidate.Kind);
        Assert.Empty(candidate.BlockReasons);
        Assert.True(candidate.Available);
        Assert.Equal("Town", candidate.LocationId);
        Assert.Equal(11, candidate.TileX);
        Assert.Equal(10, candidate.TileY);
        Assert.Equal("move_to_adjacent=10,10;preview_interact=OpenShop", candidate.ExpectedEffect);
        Assert.Equal(30, candidate.EstimatedTicks);
    }

    [Theory]
    [InlineData("Carpenter", 11, 9)]
    [InlineData("Carpenter", 10, 10)]
    [InlineData("AnimalShop", 12, 10)]
    [InlineData("Blacksmith", 11, 9)]
    public void DialogueCounterRequiresCustomerSideEvenWhenOtherSideIsCloser(
        string branch, int playerX, int playerY)
    {
        var snapshot = InteractEndpointSnapshot(false, branch, false, branch,
            parsed: "\"parsed\":{\"kind\":\"dialogue_shop\",\"shop_id\":\"" + branch + "\"}",
            playerX: playerX, playerY: playerY);
        var candidate = CounterInteraction(snapshot);
        Assert.True(candidate.Available);
        Assert.Equal("move_to_adjacent=11,11;preview_interact=" + branch, candidate.ExpectedEffect);
    }

    [Fact]
    public void CounterWithOnlyWrongSidesReachableHasNoCandidateStand()
    {
        var snapshot = InteractEndpointSnapshot(false, "Carpenter", false, "Carpenter",
            parsed: "\"parsed\":{\"kind\":\"dialogue_shop\",\"shop_id\":\"Carpenter\"}",
            notableTiles: """[{"tile_x":11,"tile_y":11,"collision_blocked":true,"native_collision_blocked":true}]""");
        var candidate = CounterInteraction(snapshot);
        Assert.False(candidate.Available);
        Assert.Contains("interact_no_adjacent_route_stand_tile", candidate.BlockReasons);
    }

    [Theory]
    [InlineData("down", 11, 9, "10,10")]
    [InlineData("up", 11, 11, "10,10")]
    [InlineData("right", 10, 10, "11,9")]
    [InlineData("left", 12, 10, "11,9")]
    [InlineData("down", 10, 10, "10,10")]
    [InlineData("", 11, 9, "11,9")]
    public void OpenShopUsesNativeDirectionalHalfPlane(string direction, int x, int y, string expected)
    {
        var snapshot = InteractEndpointSnapshot(false, "OpenShop", false, "OpenShop SeedShop " + direction,
            parsed: "\"parsed\":{\"kind\":\"open_shop\",\"shop_id\":\"SeedShop\",\"required_direction\":\"" + direction + "\"}",
            playerX: x, playerY: y,
            notableTiles: """[{"tile_x":11,"tile_y":10,"collision_blocked":true,"native_collision_blocked":true}]""");
        Assert.Equal("move_to_adjacent=" + expected + ";preview_interact=OpenShop",
            CounterInteraction(snapshot).ExpectedEffect);
    }

    private static EventCandidate CounterInteraction(SnapshotEnvelope snapshot) =>
        Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0].EventCandidates);

    [Fact]
    public void LegacyBuyEndpointRoutesFromAboveToANativeLegalStand()
    {
        var snapshot = InteractEndpointSnapshot(
            menuOpen: false,
            branch: "Buy",
            routeTrainingBlocked: false,
            action: "Buy Fish",
            parsed: "\"parsed\":{\"kind\":\"legacy_buy\",\"shop_id\":\"FishShop\"}",
            playerX: 11,
            playerY: 9);

        var candidate = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0].EventCandidates);

        Assert.True(candidate.Available);
        Assert.Equal("move_to_adjacent=10,10;preview_interact=Buy", candidate.ExpectedEffect);
    }

    [Fact]
    public void InteractOptionEmitsJojaShopEndpointCandidate()
    {
        var snapshot = InteractEndpointSnapshot(
            menuOpen: false,
            branch: "JojaShop",
            routeTrainingBlocked: false,
            action: "JojaShop",
            parsed: "\"parsed\":{\"kind\":\"joja_shop\",\"shop_id\":\"Joja\"}");

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available);
        Assert.Equal("interact:Town:11,10:JojaShop:Joja", candidate.CandidateId);
        Assert.Equal("move_to_adjacent=10,10;preview_interact=JojaShop", candidate.ExpectedEffect);
        Assert.DoesNotContain("interact_expected_action_type_mismatch", candidate.BlockReasons);
    }

    [Fact]
    public void InteractOptionEmitsDialogueShopEndpointCandidateWithOwnerPresent()
    {
        var snapshot = InteractEndpointSnapshot(
            menuOpen: false,
            branch: "AnimalShop",
            routeTrainingBlocked: false,
            action: "AnimalShop",
            parsed: "\"parsed\":{\"kind\":\"dialogue_shop\",\"shop_id\":\"AnimalShop\",\"owner_npc\":\"Marnie\",\"owner_service_area\":{\"x\":9,\"y\":8,\"width\":5,\"height\":3},\"dialogue_key\":\"Marnie\",\"shop_response_key\":\"Supplies\"}",
            ownerServiceStatus: "\"owner_service_status\":{\"owner_required\":true,\"owner_npc\":\"Marnie\",\"owner_found\":true,\"owner_tile_x\":11,\"owner_tile_y\":9,\"in_service_area\":true,\"block_reason\":null}",
            npcPositions: "[{\"name\":\"Marnie\",\"location_id\":\"AnimalShop\",\"tile_x\":11,\"tile_y\":9}]");

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available);
        Assert.Equal("interact:Town:11,10:AnimalShop:AnimalShop", candidate.CandidateId);
        Assert.Equal("move_to_adjacent=11,11;preview_interact=AnimalShop", candidate.ExpectedEffect);
        Assert.DoesNotContain("interact_expected_action_type_mismatch", candidate.BlockReasons);
        Assert.DoesNotContain("interact_shop_owner_npc_not_at_service_counter", candidate.BlockReasons);
    }

    [Fact]
    public void InteractOptionBlocksDialogueShopEndpointWhenOwnerNpcAbsent()
    {
        var snapshot = InteractEndpointSnapshot(
            menuOpen: false,
            branch: "Carpenter",
            routeTrainingBlocked: false,
            action: "Carpenter",
            parsed: "\"parsed\":{\"kind\":\"dialogue_shop\",\"shop_id\":\"Carpenter\",\"owner_npc\":\"Robin\",\"owner_service_area\":{\"x\":6,\"y\":17,\"width\":5,\"height\":3},\"dialogue_key\":\"carpenter\",\"shop_response_key\":\"Shop\"}",
            ownerServiceStatus: "\"owner_service_status\":{\"owner_required\":true,\"owner_npc\":\"Robin\",\"owner_found\":true,\"owner_tile_x\":21,\"owner_tile_y\":4,\"in_service_area\":false,\"block_reason\":\"owner_npc_not_at_service_counter\"}",
            npcPositions: "[{\"name\":\"Robin\",\"location_id\":\"ScienceHouse\",\"tile_x\":21,\"tile_y\":4}]");

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("interact_shop_owner_npc_not_at_service_counter", candidate.BlockReasons);
        Assert.DoesNotContain("interact_expected_action_type_mismatch", candidate.BlockReasons);
        Assert.Equal("blocked", option.Status);
        Assert.Contains("no_available_interact_endpoint_candidates", option.BlockingReasons);
        Assert.Contains("interact_shop_owner_npc_not_at_service_counter", option.BlockingReasons);
    }

    [Fact]
    public void InteractOptionBlocksShopEndpointWhenServiceTimeStatusDisallows()
    {
        var snapshot = InteractEndpointSnapshot(
            menuOpen: false,
            branch: "OpenShop",
            routeTrainingBlocked: false,
            serviceTimeStatus: "\"service_time_status\":{\"current_time\":800,\"time_gate_known\":true,\"open_time\":900,\"close_time\":1700,\"time_allowed\":false,\"allowed_now\":false,\"block_reasons\":[\"shop_not_open_yet\"]}");

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("interact_shop_service_time_blocked", candidate.BlockReasons);
        Assert.Equal("blocked", option.Status);
        Assert.Equal("windowed_available", candidate.AvailabilityClass);
        Assert.False(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Equal(900, candidate.NextOpenTime);
        Assert.Equal(900, candidate.EffectiveOpenTime);
        Assert.Equal(1700, candidate.ClosesAt);
        Assert.Equal(3600, candidate.WaitCost);
        Assert.Contains("shop_not_open_yet", candidate.GateReasons);
        Assert.Contains("interact_shop_service_time_blocked", candidate.GateReasons);
        Assert.Contains("no_available_interact_endpoint_candidates", option.BlockingReasons);
    }


    [Fact]
    public void InteractEndpointCandidateBlocksWhenMenuIsOpenAndBranchBlocked()
    {
        var snapshot = InteractEndpointSnapshot(menuOpen: true, branch: "SkullDoor", routeTrainingBlocked: true);

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "executor.interact" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("interact_menu_must_be_clear", candidate.BlockReasons);
        Assert.Contains("interact_unsupported_action_branch_at_target", candidate.BlockReasons);
        Assert.Contains("interact_expected_action_type_mismatch", candidate.BlockReasons);
    }

    private static string AnimalShopEntranceGate() => """
      ,{"kind":"locked_door_warp","from_location":"Farm","from_x":32,"from_y":15,"target_location":"AnimalShop","target_x":13,"target_y":24,"resolved":true,"gate":{"allowed_now":false,"allowed_on_capture_date":true,"time_allowed":false,"friendship_allowed":true,"festival_closed":false,"seed_shop_wednesday_closed":false,"fish_shop_gone_fishing_closed":false,"effective_open_time":900,"close_time":1600,"unresolved_reason":null}}
    """;

    private static string LoadedOwnerScheduleState(
        int currentTime,
        string entries) => $$"""
        ,"npcs": {
          "schedule_catalog": {
            "value": {
              "current_selection_context": {
                "capture_total_days": 1,
                "game_time": {{currentTime}},
                "real_milliseconds_per_game_ten_minutes": 7000
              }
            },
            "status":"available"
          },
          "schedules": {
            "value": [
              {
                "name":"Marnie",
                "schedule_key":"Mon",
                "follow_schedule":true,
                "ignore_schedule_today":false,
                "schedule_loaded":true,
                "entries":[{{entries}}]
              }
            ],
            "status":"available"
          }
        }
        """;

}
