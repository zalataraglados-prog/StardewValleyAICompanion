using System.Reflection;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Strategy;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.WorldModel;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    private static SnapshotEnvelope Evening(int time, bool blocked = false, bool home = false, int bed = 3)
    {
        static object F(object value) => new { value, status = "available", source = new { kind = "game_object", path = "test" },
            adapter = "test", read_at_tick = 1, confidence = 1 };
        var source = Snapshot(new { time = F(time) });
        var map = home ? "FarmHouse" : "Farm";
        source.State["player"] = JsonSerializer.SerializeToElement(new { location_id = F(map),
            tile_x = F(home ? 3 : 58), tile_y = F(home ? 9 : 16), energy = F(80.8),
            inventory = F(new[] { new { slot_index = 0, runtime_type = "StardewValley.Tools.Axe", qualified_item_id = "(T)Axe", stack = 1 } }) });
        source.State["current_location"] = JsonSerializer.SerializeToElement(new {
            map = F(new { width = 100, height = 40 }), objects = F(Array.Empty<object>()),
            terrain_features = F(home ? Array.Empty<object>() : new object[] { new { tile_x = 58, tile_y = 17,
                type = "StardewValley.TerrainFeatures.Tree", tree_clear_executor_status = "ready", expected_axe_hits_to_clear = 8,
                best_axe_upgrade_level = 0, tree_chop_tool_slot_index = 0, tree_chop_required_tool_kind = "axe",
                tree_chop_expected_tool_swings = 8, tree_chop_energy_per_swing = 1.2, tree_chop_energy_cost = 9.6 } }),
            home_context = F(new
        {
            home_available = true, home_location_id = "FarmHouse", current_location_id = map, current_location_is_home = home,
            entry_tile_x = 3, entry_tile_y = 9, bed_tile_x = bed, bed_tile_y = 8, bed_tile_has_bed = true, sleep_executor_enabled = true
        }) });
        source.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = F(new { is_open = false, type = "none" }),
            menu_specific_state = F(new { kind = "none" }), sleep_prompt_context = F(new { prompt_open = false }) });
        var wall = Enumerable.Range(0, 40).Select(tile_y => new { tile_x = 62, tile_y, collision_blocked = true }).ToArray();
        source.State["locations"] = JsonSerializer.SerializeToElement(new
        {
            collision_grid = F(new { location_id = map, width = 100, height = 40, notable_tiles = blocked ? wall : [] }),
            route_action_branch_coverage = F(new { rows = Array.Empty<object>() }),
            route_gate_context = F(new { location_id = map, action_gates = Array.Empty<object>() }),
            route_connectors = F(new { location_id = map, connectors = new[] { new { kind = "warp", tile_x = 72,
                tile_y = 16, target_location = "FarmHouse", target_x = 3, target_y = 9, resolved = true } }}),
            route_graph = F(new { edges = new object[] {
                new { kind = "warp", from_location = "Farm", from_x = 72, from_y = 16, target_location = "FarmHouse",
                    target_x = 3, target_y = 9, resolved = true },
                new { kind = "warp", from_location = "Town", from_x = 4, from_y = 12, target_location = "Farm",
                    target_x = 58, target_y = 16, resolved = true }
            } })
        });
        return source;
    }

    private static SmallModelPlanEnvelope ScheduleClose(SnapshotEnvelope source, params PolicyEventCandidatePrediction[] rows)
    {
        var time = source.State["time"].GetProperty("time").GetProperty("value").GetInt32();
        return new DailyPlanCompiler().CompileJointRequest(new DailyPlanCompileRequest
        {
            StateHash = source.StateHash, UseJointCalendar = true, PlanDayClose = true, RankedEventCandidates = rows
        }, source, time, PlannedDayClose.AvailableMinutes(time, rows), DailyPlanResourceBudget.JointEnergyBudget(source));
    }

    private static PolicyEventCandidatePrediction Chop(int ticks = 1134) => new()
    {
        OptionId = "farm.clear_land", CandidateId = "local.tree", Kind = "clear_obstacle_tile", Rank = 1,
        TileX = 58, TileY = 17, LocationId = "Farm", EstimatedTicks = ticks, EnergyCost = 10, Available = true,
        TimelineStatus = "ready_now", ExpectedEffect = "move_to_adjacent=58,16;max_tool_swings=8",
        Parameters = [new() { Name = "route_distance_tiles", Value = "0" }]
    };

    [Fact]
    public void PlannedCloseUsesCurrentPathBedAndEnergyWithoutChangingFrozenClock()
    {
        var source = Evening(1900);
        Assert.True(CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(source));
        Assert.False(CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(source, planDayClose: true));
        Assert.Equal(0, DailyPlanResourceBudget.AvailablePlanMinutes(1900, [Chop()]));
        var plan = ScheduleClose(source, Chop());
        Assert.Equal("clear_obstacle", Assert.Single(plan.Steps).Kind);
        Assert.Equal(360 - 27, Assert.Single(plan.CandidateAudit).RemainingMinutesAfter);
        Assert.Empty(ScheduleClose(Evening(1900, blocked: true), Chop()).Steps);
        var exhausted = Chop();
        exhausted.EnergyCost = 80;
        Assert.Empty(ScheduleClose(source, exhausted).Steps);
        var narrow = Chop();
        narrow.ClosesAt = 1926;
        Assert.Empty(ScheduleClose(source, narrow).Steps);
        Assert.Single(ScheduleClose(Evening(2350), Chop()).Steps);
        Assert.Empty(ScheduleClose(Evening(2350, bed: 40), Chop()).Steps);
        Assert.False(CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(Evening(1900, home: true), true));
    }

    [Theory]
    [InlineData(2450, false)]
    [InlineData(2450, true)]
    [InlineData(2559, false)]
    [InlineData(2559, true)]
    public void PlannedCloseActualHomeSelectionKeepsLastHourButNotTimeAfterCollapse(int time, bool inside)
    {
        var source = Evening(time, home: inside);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(source, ["recovery.stabilize_day"]);
        var rows = new EventCandidateRanker().Rank(new BaselineTrainingReport(), options);
        var row = Assert.Single(rows, PlannedDayClose.IsHomeAction);
        var plan = ScheduleClose(source, row);
        if (time == 2559)
        {
            Assert.Empty(plan.Steps);
            return;
        }
        Assert.Equal(inside ? "sleep" : "traverse_connector", Assert.Single(plan.Steps).Kind);
        Assert.Equal(inside ? 6 : 20, Assert.Single(plan.CandidateAudit).CandidateMinutes);
        var queue = new ActionQueueCompiler().Compile(plan, source);
        var item = Assert.Single(queue.Items);
        Assert.True(item.Status == "pending", string.Join(";", queue.CompilerDiagnostics));
        var world = new WorldModelProjector().Project(source, plan.GoalId, plan.ExecutionMode);
        var report = new TimeBudgetValidator().Validate(world, queue);
        Assert.Equal(70, report.AvailableMinutes);
        Assert.True(report.FitsRequiredPlusOptional);
        Assert.True(Dispatch(item, time, true));
        Assert.False(Dispatch(item, 2559, true));
        world.InGameTime = 2559;
        Assert.False(new TimeBudgetValidator().Validate(world, queue).FitsRequiredPlusOptional);
    }

    [Fact]
    public void PlannedCloseDistinguishesPrerequisitesFromUnownedExcursions()
    {
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("HasWorkPurpose", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool Keep(string kind, string option, params string[] primary) =>
            (bool)method.Invoke(null, [new JsonObject
            {
                ["candidate_id"] = "side", ["kind"] = kind, ["option_id"] = option
            }, primary])!;
        Assert.True(Keep("interact_endpoint", "economy.buy_supplies", "purchase"));
        Assert.True(Keep("route_connector_tile", "mail.process_letter", "purchase"));
        Assert.False(Keep("route_connector_tile", "minigame.play_prairie_king", "purchase"));
        Assert.False(Keep("route_connector_tile", "mail.process_letter"));
        Assert.True(Keep("clear_obstacle_tile", "farm.clear_land"));
    }

    [Fact]
    public async Task PlannedCloseReturnsInsteadOfFillingTimeWithArcadeTravel()
    {
        using var handler = new PrimaryRuntimeHandler { ArcadeOnly = true, ResolutionStatus = "no_actionable_direction", EmptyBinding = true };
        var result = await BuildPrimaryRuntime(handler, true, true, false, requireNativeSave: true);
        Assert.True(handler.RecoveryRequested);
        Assert.Equal("sleep", Assert.Single(result.Plan["steps"]!.AsArray())!["kind"]!.ToString());
        Assert.Equal("no_feasible_goal_or_productive_work_before_return",
            result.Ranking["global_primary_budget_recovery"]!["reason"]!.ToString());
    }

    private static bool Dispatch(ActionQueueItem item, int time, bool home) =>
        (bool)typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("PlannedDispatchFits", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [JsonSerializer.SerializeToNode(item, Json)!.AsObject(), time, home])!;

    [Fact]
    public void PlannedCloseProtectsRecordedNextDayWorkNotImaginaryCommitments()
    {
        var source = Evening(2350);
        source.State["time"] = JsonSerializer.SerializeToElement(new { time = new { status = "available", value = 2350 },
            total_days = new { status = "available", value = 2 } });
        var duty = new CropPlantingCommitment { RequiredWateringTotalDays = [3] };
        var ledger = new StrategyCommitmentLedger { CropPlantingCommitments = [duty] };
        SmallModelPlanEnvelope Plan() => new DailyPlanCompiler().CompileJointRequest(new DailyPlanCompileRequest
        {
            StateHash = source.StateHash, PlanDayClose = true, UseJointCalendar = true, RankedEventCandidates = [Chop()]
        }, source, 2350, 70, 80, ledger);
        Assert.Empty(Plan().Steps);
        duty.Status = StrategyCommitmentStatuses.Completed;
        Assert.Single(Plan().Steps);
        duty.Status = StrategyCommitmentStatuses.Active;
        duty.RequiredWateringTotalDays = [4];
        Assert.Single(Plan().Steps);
        duty.HarvestTotalDays = [3];
        Assert.Empty(Plan().Steps);
    }

    private static PolicyEventCandidatePrediction ScheduledVisit(int onward = 90)
    {
        return new PolicyEventCandidatePrediction
        {
            CandidateId = "visit", OptionId = "social.talk_npc", Kind = "route_connector_tile",
            Rank = 1, LocationId = "Farm", TileX = 72, TileY = 16, TimelineStatus = "ready_now",
            Parameters = [
                new() { Name = "connector_kind", Value = "warp" },
                new() { Name = "expected_target_location", Value = "FarmHouse" },
                new() { Name = "expected_arrival_tile_x", Value = "3" },
                new() { Name = "expected_arrival_tile_y", Value = "9" },
                new() { Name = "estimated_minutes", Value = "43" },
                new() { Name = "continuation.npc_name", Value = "Visitor" },
                new() { Name = "continuation.option_id", Value = "social.talk_npc" },
                new() { Name = "continuation.target_location", Value = "Town" },
                new() { Name = "social_route.remaining_connector_count", Value = "2" },
                new() { Name = "social_route.position_source", Value = "npcs.social_interaction.current_loaded_instance" },
                new() { Name = "social_route.projected_followup_minutes", Value = onward.ToString() },
                new() { Name = "route.projected_end_map", Value = "Town" },
                new() { Name = "route.projected_end_x", Value = "5" },
                new() { Name = "route.projected_end_y", Value = "12" }]
        };
    }

    private static SnapshotEnvelope WithVisitSchedule(string variant = "", int clock = 1900)
    {
        var source = Evening(clock);
        var schedule = new
        {
            name = "Visitor", schedule_key = "spring", schedule_loaded = variant != "unloaded",
            follow_schedule = variant != "stationary", ignore_schedule_today = variant == "ignored",
            entries = new[]
            {
                new { time = 1800, target_location_name = variant == "before" ? "Town" : "House" },
                new { time = variant == "already" ? 1900 : variant == "return" ? 2050 : 2100, target_location_name = "House" },
                new { time = variant == "return" ? 2110 : 2200,
                    target_location_name = variant == "invalid" ? "" : variant == "return" ? "Town" : "House" }
            }
        };
        source.State["npcs"] = JsonSerializer.SerializeToElement(new
        {
            schedules = new { status = variant == "unknown" ? "unavailable" : "available",
                value = variant == "duplicate" ? new[] { schedule, schedule } : new[] { schedule } }
        });
        return source;
    }

    [Theory]
    [InlineData("social.talk_npc", "")]
    [InlineData("social.gift_npc", "already")]
    public void PlannedCloseSkipsDedicatedTripWhenObservedNpcWillLeave(string option, string variant)
    {
        var source = WithVisitSchedule(variant);
        var visit = ScheduledVisit(variant == "already" ? 174 : 90);
        visit.OptionId = option;
        visit.Parameters.Single(p => p.Name == "continuation.option_id").Value = option;
        var legacy = new DailyPlanCompiler().CompileWithJointCalendar([visit], source.StateHash, 1900, availableMinutes: 360);
        Assert.Single(legacy.Steps);
        var local = Chop();
        local.Rank = 2;
        var plan = ScheduleClose(source, visit, local);
        Assert.Contains("projected_social_schedule_conflict", Assert.Single(plan.CandidateAudit, a => a.CandidateId == "visit").Reasons);
        Assert.Equal("clear_obstacle", Assert.Single(plan.Steps).Kind);
    }

    [Theory]
    [InlineData("ignored")]
    [InlineData("stationary")]
    [InlineData("unloaded")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("invalid")]
    [InlineData("return")]
    public void PlannedCloseDoesNotInferAbsenceOrNewPosition(string variant)
    {
        var step = Assert.Single(ScheduleClose(WithVisitSchedule(variant), ScheduledVisit()).Steps);
        Assert.Equal("traverse_connector", step.Kind);
        Assert.Equal("FarmHouse", step.Parameters.Single(p => p.Name == "expected_target_location").Value);
    }

    [Fact]
    public void PlannedCloseOmitsSocialVetoWithoutIdentifiableRouteAndObservation()
    {
        foreach (var key in new[] { "social_route.position_source", "route.projected_end_map",
            "continuation.npc_name", "social_route.projected_followup_minutes" })
        {
            var row = ScheduledVisit();
            row.Parameters.Single(p => p.Name == key).Value = key == "social_route.position_source"
                ? "continuation.last_observed_current_loaded_instance" : "";
            var plan = ScheduleClose(WithVisitSchedule(), row);
            Assert.DoesNotContain(plan.CandidateAudit, a => a.Reasons.Contains("projected_social_schedule_conflict"));
        }
    }

    [Fact]
    public void PlannedCloseDoesNotAssumeAnInTransitNpcWillRemainOnTheObservedMap()
    {
        var source = WithVisitSchedule();
        var npcs = JsonNode.Parse(source.State["npcs"].GetRawText())!;
        var orders = new JsonArray(new JsonObject
        {
            ["time"] = 1830, ["target_location_name"] = "House", ["route_count"] = 107,
            ["adjacent_route_pixel_distance"] = 6720, ["end_behavior"] = "visitor_sleep"
        });
        npcs["schedules"]!["value"]![0]!["entries"] = orders;
        SmallModelPlanEnvelope Visit()
        {
            source.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
            return ScheduleClose(source, ScheduledVisit());
        }
        Assert.Contains("projected_social_schedule_conflict", Assert.Single(Visit().CandidateAudit).Reasons);
        // A later return supersedes that order; a visit still needs a fresh observation.
        orders.Add(new JsonObject { ["time"] = 1840, ["target_location_name"] = "Town" });
        Assert.Single(Visit().Steps);
        orders.Add(new JsonObject { ["time"] = 1850, ["target_location_name"] = "Elsewhere" });
        Assert.Empty(Visit().Steps);
        orders.Add(new JsonObject { ["time"] = 2120, ["target_location_name"] = "Town" });
        Assert.Empty(Visit().Steps);
        orders[3]!["time"] = 2100;
        Assert.Single(Visit().Steps);
    }

    [Theory]
    [InlineData(107, true)]
    [InlineData(117, false)]
    [InlineData(118, false)]
    public void PlannedCloseEntryAtOrAfterDepartureDoesNotBuyAnotherClockStep(int onward, bool allowed)
    {
        var source = WithVisitSchedule("before", clock: 1850);
        var npcs = JsonNode.Parse(source.State["npcs"].GetRawText())!;
        npcs["schedules"]!["value"]![0]!["entries"]![1]!["time"] = 2130;
        source.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        // 18:50 + 43 + 117 reaches the map entrance at 21:30, not the NPC.
        var plan = ScheduleClose(source, ScheduledVisit(onward));
        Assert.Equal(allowed, plan.Steps.Length > 0);
        if (!allowed)
            Assert.Contains("projected_social_schedule_conflict", Assert.Single(plan.CandidateAudit).Reasons);
    }

    [Fact]
    public void PlannedCloseRechecksSocialDelayInEitherDirection()
    {
        var source = WithVisitSchedule("before");
        // Admission before 21:00 is not a promise of contact. Recheck at dispatch.
        var early = new ActionQueueCompiler().Compile(ScheduleClose(source, ScheduledVisit(76)), source);
        var item = Assert.Single(early.Items);
        Assert.Equal("pending", item.Status);
        Assert.True(Dispatch(item, 1900, false));
        Assert.False(Dispatch(item, 1901, false));
        source = WithVisitSchedule("return");
        var afterReturn = new ActionQueueCompiler().Compile(ScheduleClose(source, ScheduledVisit()), source);
        item = Assert.Single(afterReturn.Items);
        Assert.True(Dispatch(item, 1900, false));
        Assert.False(Dispatch(item, 1856, false));
    }

    [Fact]
    public void PlannedCloseRechecksIntermediateGateAtDispatch()
    {
        var source = Evening(1900);
        var row = ScheduledVisit(60);
        row.Parameters = [..row.Parameters, new() { Name = "route.earliest_first_finish_minute", Value = "1183" },
            new() { Name = "route.latest_first_finish_minute", Value = "1192" }];
        var plan = ScheduleClose(source, row);
        var queue = new ActionQueueCompiler().Compile(plan, source);
        var item = Assert.Single(queue.Items);
        Assert.True(item.Status == "pending", string.Join(";", item.BlockingReasons));
        var world = new WorldModelProjector().Project(source, plan.GoalId, plan.ExecutionMode);
        foreach (var (clock, fits) in new[] { (1859, false), (1900, true), (1909, true), (1910, false) })
        {
            world.InGameTime = clock;
            Assert.Equal(fits, Dispatch(item, clock, false));
            Assert.Equal(fits, new TimeBudgetValidator().Validate(world, queue).FitsRequiredPlusOptional);
        }
    }

    [Fact]
    public void PlannedCloseUsesEndOfOutboundTripAndOnlyDebitsFirstLeg()
    {
        var route = new PolicyEventCandidatePrediction
        {
            OptionId = "quest.accept_daily", CandidateId = "board", Kind = "route_connector_tile",
            Rank = 1, LocationId = "Farm", TileX = 80, TileY = 15, TimelineStatus = "ready_now",
            Parameters = [
                new() { Name = "connector_kind", Value = "warp" },
                new() { Name = "expected_target_location", Value = "BusStop" },
                new() { Name = "expected_arrival_tile_x", Value = "11" },
                new() { Name = "expected_arrival_tile_y", Value = "23" },
                new() { Name = "estimated_minutes", Value = "35" },
                new() { Name = "route.projected_followup_minutes", Value = "60" },
                new() { Name = "route.projected_end_map", Value = "Town" },
                new() { Name = "route.projected_end_x", Value = "5" },
                new() { Name = "route.projected_end_y", Value = "12" }]
        };
        var plan = ScheduleClose(Evening(1900), route);
        Assert.Single(plan.Steps);
        Assert.Equal(325, Assert.Single(plan.CandidateAudit).RemainingMinutesAfter);
        var reserve = int.Parse(plan.Steps[0].Parameters.Single(p => p.Name == PlannedDayClose.ReserveParameter).Value);
        Assert.Equal(60 + ConnectorRouteExecutionBudgetPolicy.RecoveryTravelGameMinutes(1) +
            ConnectorRouteExecutionBudgetPolicy.RecoveryTravelGameMinutes(14) + 2 + 6, reserve);
        Assert.Single(ScheduleClose(Evening(2230), route).Steps);
        route.Parameters[^2].Value = "95";
        Assert.Empty(ScheduleClose(Evening(2230), route).Steps);
        route.Parameters[^2].Value = "unknown";
        Assert.Empty(ScheduleClose(Evening(1900), route).Steps);
    }

    [Fact]
    public async Task PlannedCloseBackendReplacesTheClockOverrideButNotMenuRecoveryOrExplicitRequests()
    {
        using var factory = new WebApplicationFactory<global::Program>();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new BackendEndpointTests.InMemoryStrategyCommitmentRepository());
        }));
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var source = Evening(1900);
        store.Snapshots[source.StateHash] = source;
        async Task<PolicyEventCandidatePrediction[]> Rank(bool planned, bool closing = false)
        {
            using var response = await http.PostAsJsonAsync("/api/v1/planner/baseline/rank-options",
                new BaselinePredictionRequest { TrainingReport = new(), StateHash = source.StateHash,
                    GoalId = "grandpa.maximum_21", ExecutionMode = "training_singleplayer",
                    PrepareGrandpaPrerequisites = !closing, PlanDayClose = planned,
                    Candidates = closing ? [new() { OptionId = "recovery.stabilize_day",
                        Parameters = [new() { Name = "control_plane.native_save_boundary", Value = "true" }] }] : [] });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<AvailabilityAwarePolicyPredictionEnvelope>())!.RankedEventCandidates;
        }
        Assert.Contains(await Rank(false), PlannedDayClose.IsHomeAction);
        Assert.DoesNotContain(await Rank(true), PlannedDayClose.IsHomeAction);
        Assert.Equal("recovery:native_save_boundary", Assert.Single(await Rank(true, true)).CandidateId);
        var local = Chop();
        local.ClosesAt = 1930;
        using var compiled = await http.PostAsJsonAsync("/api/v1/planner/daily-plan/compile", new DailyPlanCompileRequest
        {
            UseJointCalendar = true, CompileActionQueue = true, PlanDayClose = true,
            StateHash = source.StateHash, RankedEventCandidates = [local]
        });
        compiled.EnsureSuccessStatusCode();
        var body = await compiled.Content.ReadFromJsonAsync<JsonObject>();
        var queue = body!["action_queue"]!.Deserialize<ActionQueueEnvelope>(Json)!;
        var item = Assert.Single(queue.Items);
        Assert.True(item.Status == "pending", string.Join(";", item.BlockingReasons));
        Assert.True(Dispatch(item, 1900, false));
        Assert.True(Dispatch(item, 1903, false));
        Assert.False(Dispatch(item, 1904, false));
        var late = new WorldModelProjector().Project(source, "daily.closed_loop", "training_singleplayer");
        Assert.True(new TimeBudgetValidator().Validate(late, queue).FitsRequiredPlusOptional);
        late.InGameTime = 1904;
        var stale = new TimeBudgetValidator().Validate(late, queue);
        Assert.False(stale.FitsRequiredPlusOptional);
        Assert.Contains("planned_dispatch_window_missed", stale.BlockReasons);
        Assert.False(Dispatch(item, 2450, false));
        var menus = JsonNode.Parse(source.State["menus"].GetRawText())!;
        menus["active_menu"]!["value"] = new JsonObject { ["is_open"] = true, ["type"] = "GameMenu" };
        menus["menu_specific_state"]!["value"] = new JsonObject { ["kind"] = "game_menu", ["ready_to_close"] = true };
        source.State["menus"] = JsonSerializer.SerializeToElement(menus);
        Assert.Contains(await Rank(true), row => row.Kind == "recovery_close_menu");
        menus["menu_specific_state"]!["value"]!["ready_to_close"] = false;
        source.State["menus"] = JsonSerializer.SerializeToElement(menus);
        Assert.DoesNotContain(await Rank(true), row => row.Kind == "recovery_close_menu");
        source = Evening(1920, home: true);
        store.Snapshots[source.StateHash] = source;
        Assert.DoesNotContain(await Rank(true), PlannedDayClose.IsHomeAction);
        var returning = Assert.Single(await Rank(true, true));
        Assert.Equal("recovery:native_save_boundary", returning.CandidateId);
        Assert.Equal("sleep", Assert.Single(ScheduleClose(source, returning).Steps).Kind);
    }
}
