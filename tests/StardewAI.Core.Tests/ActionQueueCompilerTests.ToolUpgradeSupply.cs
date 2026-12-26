using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class ActionQueueCompilerTests
{
    private static StrategyCommitmentLedger UpgradeLedger(SnapshotEnvelope snapshot, int gold, int slot,
        int first, int second = 0, bool reverse = false, bool cancelled = false, bool orderKnown = true)
    {
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value,
            source = new { kind = "game_object", path = "test" }, adapter = "test", read_at_tick = 1, confidence = 1 })!;
        snapshot.SaveId = new() { Status = FieldStatus.Available, Value = "Farm" };
        snapshot.PlayerId = new() { Status = FieldStatus.Available, Value = "123" };
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["money"]!["value"] = 2020;
        player["shop_currency_balances"] = Field(new
        {
            schema_version = "shop_currency_balances.v1",
            projection_status = "complete_locked_base_1.6.15_shop_menu_currency_domain",
            supported_currency_ids = NativeShopCurrencies.All.Select(c => c.Id),
            rows = NativeShopCurrencies.All.Select(c => new
                { currency_id = c.Id, currency_key = c.Key, balance = c.Id == NativeShopCurrencies.Money ? 2020 : 0 })
        });
        var slots = new List<object>
        {
            new { slot_index = 1, qualified_item_id = "(T)Axe", item_id = "Axe", stack = 1 },
            new { slot_index = 2, qualified_item_id = "(O)334", item_id = "334", stack = first }
        };
        if (second > 0) slots.Add(new { slot_index = 3, qualified_item_id = "(O)334", item_id = "334", stack = second });
        var inventory = player["inventory"]!["value"]!.AsArray();
        foreach (var item in slots) inventory.Add(JsonSerializer.SerializeToNode(item));
        var projection = player["tool_upgrade"]!["value"]!;
        projection["money_before"] = 2020;
        if (projection["next_axe_upgrade"] is JsonNode detail)
        {
            detail["money_available"] = 2020;
            detail["trade_item_available"] = first + second;
            if (orderKnown)
                detail["trade_item_native_stacks"] = JsonSerializer.SerializeToNode(
                    (reverse ? inventory.Skip(2).Reverse() : inventory.Skip(2))
                        .Select(i => new { slot_index = (int)i!["slot_index"]!, stack = (int)i["stack"]! }));
        }
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        farm["material_inventory_graph"] = Field(new
        {
            schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
            inventory_nodes = new object[]
            {
                new { node_id = "player:123", inventory_kind = "player_inventory", owner_player_id = 123,
                    supply_state = "available", actor_use_authorized = true, slots },
                new { node_id = "box", inventory_kind = "chest", supply_state = "available", actor_use_authorized = true,
                    slots = new[] { new { slot_index = 0, qualified_item_id = "(O)334", stack = 99 } } }
            }
        });
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snapshot.State["time"] = JsonSerializer.SerializeToElement(new { time = Field(1000), total_days = Field(100) });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var status = cancelled ? StrategyCommitmentStatuses.Cancelled : StrategyCommitmentStatuses.Active;
        return new StrategyCommitmentLedger
        {
            SaveId = "Farm", PlayerId = "123", LedgerId = "ledger:upgrade", Revision = 2, SourceStateHash = "earlier",
            CurrencyReservations = gold == 0 ? [] : [new() { ReservationId = "payment", OwnerPlayerId = 123,
                SourceDecisionId = "payment", GoalId = "other", Purpose = "shop", CurrencyId = 0,
                CurrencyKey = "money", Amount = gold, Status = status }],
            MaterialReservations = slot < 0 ? [] : [new() { ReservationId = "metal", NodeId = slot == 0 ? "box" : "player:123",
                SlotIndex = slot, QualifiedItemId = slot == 1 ? "(T)Axe" : "(O)334", Quantity = 1,
                Purpose = "other", Status = status }]
        };
    }

    private static void UpgradeRoute(SnapshotEnvelope snapshot, int time, int close, bool unrestricted)
    {
        var locations = JsonSerializer.SerializeToNode(snapshot.State["locations"])!;
        var connector = new { kind = "warp", tile_x = 10, tile_y = 13, target_location = "Town",
            target_x = 10, target_y = 12, resolved = true };
        locations["route_connectors"]!["value"]!["connectors"] = JsonSerializer.SerializeToNode(new[] { connector });
        locations["route_graph"]!["value"]!["edges"] = JsonSerializer.SerializeToNode(new object[]
        {
            new { kind = "warp", from_location = "Farm", from_x = 10, from_y = 13, target_location = "Town",
                target_x = 10, target_y = 12, resolved = true },
            new { kind = "locked_door_warp", from_location = "Town", from_x = 30, from_y = 12,
                target_location = "Blacksmith", target_x = 5, target_y = 19, resolved = true,
                gate = new { effective_open_time = 900, effective_close_time = close, allowed_on_capture_date = true,
                    allowed_now = unrestricted || time < close, time_unrestricted_on_capture_date = unrestricted } }
        });
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["tool_upgrade"]!["value"]!["service_status"] = "route_to_blacksmith_required";
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        snapshot.State["time"] = JsonSerializer.SerializeToElement(new
        {
            time = new { status = "available", value = time }, total_days = new { status = "available", value = 100 }
        });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToolUpgradeRouteHonorsTheProjectedDoorAndRechecksBeforeDeparture(bool claim)
    {
        using var fixture = TruffleReserveFixture.Create("adult_pig_open", includePendingTruffleOil: true,
            currentLocation: "Farm", farmResourceClumpStatus: "blocked_required_axe_upgrade_missing",
            toolUpgradeStage: claim ? "route_to_blacksmith_tool_claim" : "route_to_blacksmith_tool_upgrade");
        var s = fixture.Snapshot;
        var ledger = UpgradeLedger(s, 21, 2, 5);
        OptionAvailabilityEnvelope Options(int time, int close, bool unrestricted = false, StrategyCommitmentLedger? l = null)
        {
            UpgradeRoute(s, time, close, unrestricted);
            Assert.True(fixture.TryBuild(out var parameters, out _, out var reason), reason);
            return new CandidateOptionAvailabilityEvaluator().Evaluate(s,
                [new OptionAvailabilityCandidate { OptionId = "fishing.catch_fish", Parameters = parameters }],
                includeExecutorCalibrationOptions: true, commitmentLedger: l);
        }
        static bool CanDepart(OptionAvailabilityEnvelope options) =>
            options.Options.Single().EventCandidates.Any(c => c.Kind == "route_connector_tile" && c.Available);
        Assert.Equal(claim, CanDepart(Options(1000, 1600, l: ledger)));
        var early = Options(1000, 1600);
        Assert.True(CanDepart(early), string.Join(";", early.Options.Single().EventCandidates.SelectMany(c => c.BlockReasons)));
        var ranked = new EventCandidateRanker().Rank(new(), early);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash);
        var compiler = new ActionQueueCompiler();
        var initial = compiler.Compile(plan, s);
        Assert.Equal("pending", initial.Status);
        Assert.Equal(claim ? "pending" : "blocked", compiler.Compile(plan, s, ledger).Status);
        var trip = Assert.Single(initial.Items, i => i.OptionId == "executor.traverse_connector");
        var service = new ActionQueueDispatchReadinessService();
        Assert.Equal(claim, service.Evaluate(initial, trip, ledger, s.StateHash, s).Ready);
        ledger.MaterialReservations = [];
        var cashOnly = service.Evaluate(initial, trip, ledger, s.StateHash, s);
        Assert.Equal(claim, cashOnly.Ready);
        if (!claim) Assert.Contains("tool_upgrade_money_reserved", cashOnly.BlockingReasons);
        var minutes = Assert.Single(plan.Steps).EstimatedMinutes!.Value +
            int.Parse(Assert.Single(ranked).Parameters.Single(p => p.Name == "route.projected_followup_minutes").Value);
        Assert.True(CanDepart(Options(1000, GameClockBudgetPolicy.AddClockMinutes(1000, minutes + 1))));
        Assert.False(CanDepart(Options(1000, GameClockBudgetPolicy.AddClockMinutes(1000, minutes))));
        var expired = Options(1900, 1600);
        Assert.False(CanDepart(expired));
        var afterClose = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), expired), s.StateHash);
        Assert.DoesNotContain(compiler.Compile(afterClose, s).Items,
            item => item.OptionId == "executor.traverse_connector" && item.Status == "pending");
        var stale = new DailyPlanCompiler().Compile(ranked, s.StateHash);
        Assert.Contains("tool_upgrade_route_or_gate_window_drifted",
            compiler.Compile(stale, s).Items.SelectMany(i => i.BlockingReasons));
        var exception = Options(1900, 1600, unrestricted: true);
        Assert.True(CanDepart(exception));
        var allowed = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), exception), s.StateHash);
        Assert.Equal("pending", compiler.Compile(allowed, s).Status);
    }

    [Theory]
    [InlineData(20, -1, 5, 0, false, true)]
    [InlineData(21, -1, 5, 0, false, false)]
    [InlineData(40, -1, 5, 0, false, false)]
    [InlineData(0, 2, 5, 0, false, false)]
    [InlineData(0, 2, 6, 0, false, true)]
    [InlineData(0, 1, 5, 0, false, false)]
    [InlineData(0, 0, 5, 0, false, true)]
    [InlineData(0, 2, 1, 5, false, false)]
    [InlineData(0, 2, 1, 5, true, true)]
    [InlineData(0, 3, 2, 4, false, true)]
    [InlineData(0, 3, 2, 4, true, false)]
    [InlineData(40, 2, 5, 0, false, true, true)]
    [InlineData(0, 2, 6, 0, false, true, false, false)]
    [InlineData(0, 2, 1, 5, true, false, false, false)]
    public void ToolUpgradeProtectsAvailableMoneyAndNativeConsumption(int gold, int slot, int first, int second,
        bool reverse, bool allowed, bool cancelled = false, bool orderKnown = true)
    {
        using var fixture = TruffleReserveFixture.Create("adult_pig_open", includePendingTruffleOil: true,
            currentLocation: "Blacksmith", farmResourceClumpStatus: "blocked_required_axe_upgrade_missing",
            toolUpgradeStage: "submit_next_axe_upgrade");
        var snapshot = fixture.Snapshot;
        var ledger = UpgradeLedger(snapshot, gold, slot, first, second, reverse, cancelled, orderKnown);
        Assert.True(fixture.TryBuild(out var parameters, out _, out var reason), reason);
        OptionAvailabilityEnvelope Options(StrategyCommitmentLedger? l) => new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, [new OptionAvailabilityCandidate { OptionId = "fishing.catch_fish", Parameters = parameters }],
                includeExecutorCalibrationOptions: true, commitmentLedger: l);
        var before = Options(null);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), before), snapshot.StateHash);
        var compiler = new ActionQueueCompiler();
        var initial = compiler.Compile(plan, snapshot);
        Assert.Equal("pending", initial.Status);
        var submit = Assert.Single(initial.Items, i => i.OptionId == "executor.submit_tool_upgrade");
        Assert.Equal(allowed, new ActionQueueDispatchReadinessService()
            .Evaluate(initial, submit, ledger, snapshot.StateHash, snapshot).Ready);
        var fresh = Options(ledger);
        Assert.Equal(allowed, fresh.Options.Single().EventCandidates.Any(c => c.Available && c.Kind == "submit_tool_upgrade"));
        var reranked = new EventCandidateRanker().Rank(new(), fresh);
        Assert.Equal(allowed, reranked.Any(c => c.Kind == "submit_tool_upgrade"));
        Assert.Equal(allowed ? "pending" : "blocked", compiler.Compile(plan, snapshot, ledger).Status);
    }

    [Fact]
    public void ToolUpgradeRebindsNativeStackOrder()
    {
        using var fixture = TruffleReserveFixture.Create("adult_pig_open", includePendingTruffleOil: true,
            currentLocation: "Blacksmith", farmResourceClumpStatus: "blocked_required_axe_upgrade_missing",
            toolUpgradeStage: "submit_next_axe_upgrade");
        var snapshot = fixture.Snapshot;
        var ledger = UpgradeLedger(snapshot, 20, 2, 1, 5, reverse: true);
        Assert.True(fixture.TryBuild(out var parameters, out _, out var reason), reason);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            [new OptionAvailabilityCandidate { OptionId = "fishing.catch_fish", Parameters = parameters }],
            includeExecutorCalibrationOptions: true, commitmentLedger: ledger);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), options), snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot, ledger);
        Assert.Equal("pending", queue.Status);
        var binding = Assert.Single(plan.Steps).Parameters.Single(p => p.Name == "tool_upgrade_trade_stacks_json");
        Assert.Equal(3, JsonNode.Parse(binding.Value)![0]!["slot_index"]!.GetValue<int>());
        Assert.Equal(binding.Value, Assert.Single(queue.Items).NormalizedCommand.Parameters
            .Single(p => p.Name == "tool_upgrade_trade_stacks_json").Value);
        ledger.SaveId = "different";
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, snapshot, ledger).Status);
        ledger.SaveId = "Farm";
        binding.Value = "[]";
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, snapshot, ledger).Status);
    }

    internal static (SnapshotEnvelope State, StrategyCommitmentLedger Ledger) WoodsUpgradeState(bool claim)
    {
        using var fixture = TruffleReserveFixture.Create("adult_pig_open", includePendingTruffleOil: true,
            currentLocation: "Blacksmith", farmResourceClumpStatus: "blocked_required_axe_upgrade_missing",
            toolUpgradeStage: claim ? "claim_ready_axe_upgrade" : "submit_next_axe_upgrade");
        var snapshot = fixture.Snapshot;
        var ledger = UpgradeLedger(snapshot, 21, 2, 5);
        var locations = JsonSerializer.SerializeToNode(snapshot.State["locations"])!;
        locations["secret_woods_access"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new { schema_version = "secret_woods_access.v1", projection_status = "complete_live_native_contract",
                status = "requires_steel_axe" } });
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        return (snapshot, ledger);
    }
}

public sealed partial class MasterAnglerMainlineTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SecretWoodsToolUpgradeRespectsOnlySubmissionSpending(bool claim)
    {
        using var fish = CreateFixture("Woods:0", targetLocation: "Woods", currentTime: 1000);
        var (s, ledger) = ActionQueueCompilerTests.WoodsUpgradeState(claim);
        foreach (var key in new[] { "time", "world_progress", "fishing" })
            s.State[key] = fish.Before.State[key];
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        foreach (var key in new[] { "skills_detail", "movement_timing_context" })
            player[key] = JsonSerializer.SerializeToNode(fish.Before.State["player"].GetProperty(key));
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.GameVersion = fish.Before.GameVersion;
        // Synthetic route evidence for the fishing intent, separate from the local counter action.
        var route = JsonSerializer.SerializeToNode(BuildSnapshot(false, currentLocation: "Blacksmith").State["locations"])!;
        route["route_graph"]!["value"]!["edges"]![0]!["target_location"] = "Woods";
        var maps = route["social_route_date_evidence"]!["value"]!["locations"]!;
        maps[0] = RouteLocationEvidence("Blacksmith", 40, 40);
        maps[1] = RouteLocationEvidence("Woods", 10, 10);
        var locations = JsonSerializer.SerializeToNode(s.State["locations"])!;
        foreach (var key in new[] { "route_graph", "social_route_date_evidence" })
            locations[key] = route[key]!.DeepClone();
        s.State["locations"] = JsonSerializer.SerializeToElement(locations);

        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        OptionAvailabilityEnvelope Options(StrategyCommitmentLedger? l) => new CandidateOptionAvailabilityEvaluator()
            .Evaluate(s, [new OptionAvailabilityCandidate { OptionId = "fishing.catch_fish", Parameters = fish.Parameters }],
                includeExecutorCalibrationOptions: true, commitmentLedger: l);
        var original = Options(null);
        var candidate = Assert.Single(Assert.Single(original.Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal(claim ? "claim_tool_upgrade" : "submit_tool_upgrade", candidate.Kind);
        Assert.Equal(claim, Assert.Single(Options(ledger).Options.Single().EventCandidates).Available);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), original), s.StateHash);
        var baseline = new ActionQueueCompiler().Compile(plan, s);
        Assert.True(baseline.Status == "pending", string.Join(";", baseline.Items.SelectMany(i => i.BlockingReasons)));
        Assert.Equal(claim ? "pending" : "blocked", new ActionQueueCompiler().Compile(plan, s, ledger).Status);
    }
}
