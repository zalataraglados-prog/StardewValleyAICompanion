using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class MiningReachDepthIngressTests
{
    [Fact]
    public void OnlyUnscopedTeacherCanBindMineApproachAsPreparation()
    {
        var snapshot = ReturningMiner();
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var scoped = evaluator.EvaluateForAutonomousRuntimePlanning(
            snapshot, new[] { "mining.reach_depth" }, prepareSkullKey: true);
        Assert.DoesNotContain(scoped.Options.Single().EventCandidates, row => row.Available);
        var broad = evaluator.EvaluateForAutonomousRuntimePlanning(
            snapshot, Array.Empty<string>(), prepareSkullKey: true);
        var candidate = Assert.Single(new EventCandidateRanker().Rank(new(), broad)
            .Where(row => row.OptionId == "mining.reach_depth"));
        var request = new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "obtain_skull_key",
            RankedCandidates = new[] { candidate }
        };
        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(request, snapshot);
        Assert.True(result.BindingStatus == "ready", string.Join(";", result.BlockReasons));
        var approach = Assert.Single(result.BoundCandidates);
        Assert.Contains(approach.Parameters, p => p.Name == "grandpa_binding_stage" &&
            p.Value == "preparation_not_realized_goal_progress");
        Assert.DoesNotContain(approach.Parameters, p => p.Name == "required_postcondition");
        var refresh = evaluator.Evaluate(snapshot, new[]
        {
            new OptionAvailabilityCandidate { OptionId = approach.OptionId, Parameters = approach.Parameters }
        });
        var step = Assert.Single(Assert.Single(refresh.Options).EventCandidates);
        Assert.Equal(approach.CandidateId, step.CandidateId);
        AssertParameter(step, "continuation.target_depth", "120");
        var optional = candidate.Parameters.Single(p => p.Name == "continuation.latest_exit_time");
        optional.Value = "2300";
        Assert.Equal("blocked", binding.Bind(request, snapshot).BindingStatus);
        optional.Value = "";
        candidate.Parameters = candidate.Parameters.Append(optional).ToArray();
        Assert.Equal("blocked", binding.Bind(request, snapshot).BindingStatus);
        candidate.Parameters = candidate.Parameters.Where(p => p.Name != optional.Name).ToArray();
        Assert.Equal("blocked", binding.Bind(request, snapshot).BindingStatus);
    }

    [Theory]
    [InlineData(true, 6, true)]
    [InlineData(false, 0, true)]
    [InlineData(false, 6, false)]
    public void NoUnjustifiedMineTrip(bool hasKey, int depth, bool pickaxe)
    {
        var snapshot = ReturningMiner(hasKey, depth, pickaxe);
        var broad = new CandidateOptionAvailabilityEvaluator()
            .EvaluateForAutonomousRuntimePlanning(snapshot, Array.Empty<string>(), prepareSkullKey: true);
        Assert.DoesNotContain(broad.Options.Single(o => o.OptionId == "mining.reach_depth")
            .EventCandidates, c => c.Available);
    }

    [Fact]
    public void DaytimeRescuePreemptsMineTripWithoutTurningOrdinaryLowEnergyIntoBedtime()
    {
        var snapshot = ReturningMiner();
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        player["energy"]!["value"] = 2;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        Assert.False(CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(snapshot));
        player["health"]!["value"] = 10;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var options = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            snapshot, Array.Empty<string>(), prepareSkullKey: true);
        Assert.Equal("recovery.stabilize_day", Assert.Single(options.Options).OptionId);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void ScytheDoesNotReplaceSwordAndSupplyApproachMustRebindTheExactSlot(int free, bool hasFood)
    {
        var snapshot = ReturningMiner();
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        player["inventory"]!["value"]![1]!["context_tags"] = new JsonArray("category_tool", "item_scythe");
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var graph = new MaterialInventoryGraph
        {
            PlayerId = 1,
            InventoryNodes = new[]
            {
                new MaterialInventoryNode { NodeId = "player:1", InventoryKind = "player_inventory", LocationId = "Mountain",
                    SupplyState = "available", Capacity = free + 2, ActorUseAuthorized = true,
                    Slots = new[] { new MaterialInventorySlot { SlotIndex = 0, Stack = 1, QualifiedItemId = "(T)Pickaxe" },
                        new MaterialInventorySlot { SlotIndex = 1, Stack = 1, QualifiedItemId = "(W)47" } } },
                new MaterialInventoryNode { NodeId = "box", InventoryKind = "chest", LocationId = "Farm",
                    SupplyState = "available", ActorUseAuthorized = true, Capacity = 36,
                    Slots = new[] { new MaterialInventorySlot { SlotIndex = 25, QualifiedItemId = "(W)0", Stack = 1,
                        RuntimeType = "StardewValley.Tools.MeleeWeapon", MaximumStackSize = 1, ContextTags = new[] { "category_weapon" } } } }
            },
            AccessPoints = new[] { new MaterialInventoryAccessPoint { NodeId = "box", LocationId = "Farm",
                TileX = 5, TileY = 2, ActorUseAuthorized = true, AccessKind = "placed_chest", SpecialChestType = "None" } }
        };
        if (hasFood)
            graph.InventoryNodes[1].Slots = graph.InventoryNodes[1].Slots.Append(new MaterialInventorySlot
            {
                SlotIndex = 6, Stack = 5, MaximumStackSize = 999, QualifiedItemId = "(O)153",
                RuntimeType = "StardewValley.Object", Edibility = 5, EdibilityProjectionStatus = "exact_object_edibility"
            }).ToArray();
        player["inventory"]!["value"]!.AsArray().RemoveAt(2);
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["locations"] = Snapshot("Mountain", "Farm", "Farm").State["locations"];
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(new { material_inventory_graph = new { status = "available", value = graph } });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var broad = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, Array.Empty<string>(), prepareSkullKey: true);
        Assert.DoesNotContain(broad.Options.Single(o => o.OptionId == "mining.reach_depth").EventCandidates, c => c.Available);
        var transfers = broad.Options.Single(o => o.OptionId == "inventory.transfer_item").EventCandidates;
        if (!hasFood || free < 2)
        {
            Assert.Empty(transfers);
            return;
        }
        var approach = Assert.Single(transfers);
        Assert.True(approach.Available, string.Join(";", approach.BlockReasons));
        AssertParameter(approach, "source_slot_index", "25");
        AssertParameter(approach, "qualified_item_id", "(W)0");
        var request = new OptionAvailabilityCandidate { OptionId = "inventory.transfer_item", Parameters = approach.Parameters };
        var ranker = new EventCandidateRanker();
        var refreshed = Assert.Single(ranker.Rank(new(), evaluator.Evaluate(snapshot, new[] { request })));
        Assert.Equal(approach.CandidateId, refreshed.CandidateId);
        var plan = new DailyPlanCompiler().Compile(new[] { refreshed }, snapshot.StateHash);
        Assert.Equal("traverse_connector", Assert.Single(plan.Steps).Kind);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snapshot).Status);
        request.Parameters.Single(p => p.Name == "source_slot_index").Value = "21";
        Assert.Empty(ranker.Rank(new(), evaluator.Evaluate(snapshot, new[] { request })));
    }

    private static SnapshotEnvelope MinerByChest(bool alternative)
    {
        var snapshot = ReturningMiner();
        var farm = MaterialTransferTestFixture.Snapshot(false);
        foreach (var section in new[] { "locations", "current_location", "menus" })
            snapshot.State[section] = farm.State[section];
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        foreach (var field in new[] { "tile_x", "tile_y", "location_id" })
            player[field] = JsonNode.Parse(farm.State["player"].GetProperty(field).GetRawText());
        var inventory = player["inventory"]!["value"]!.AsArray();
        inventory.RemoveAt(1);
        inventory[0]!["slot_index"] = 0;
        inventory[0]!["qualified_item_id"] = "(T)Pickaxe";
        inventory[1]!["slot_index"] = 1;
        inventory.Add(new JsonObject { ["slot_index"] = 2, ["qualified_item_id"] = "(O)390", ["stack"] = 40 });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        Assert.True(MaterialTransferIntentBinder.TryReadGraph(farm, out var graph));
        var nodes = graph!.InventoryNodes;
        nodes[0].Slots = [..nodes[0].Slots,
            new() { SlotIndex = 0, Stack = 1, MaximumStackSize = 1, QualifiedItemId = "(T)Pickaxe",
                RuntimeType = "StardewValley.Tools.Pickaxe" },
            new() { SlotIndex = 1, Stack = 1, MaximumStackSize = 999, QualifiedItemId = "(O)153",
                RuntimeType = "StardewValley.Object", Edibility = 5, EdibilityProjectionStatus = "exact_object_edibility" }];
        foreach (var chest in nodes.Skip(1).Take(alternative ? 2 : 1))
            chest.Slots = [..chest.Slots, new() { SlotIndex = 25, QualifiedItemId = "(W)0", Stack = 1,
                RuntimeType = "StardewValley.Tools.MeleeWeapon", MaximumStackSize = 1, ContextTags = ["category_weapon"] }];
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(new
            { material_inventory_graph = new { status = "available", value = graph } });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    [Theory]
    [InlineData("chest:Farm:4,5", 0, false, false, null)]
    [InlineData("player:1", 2, false, true, null)]
    [InlineData("chest:Farm:4,5", 25, false, false, null)]
    [InlineData("chest:Farm:4,5", 0, false, true, "chest:Farm:8,5")]
    [InlineData("chest:Farm:4,5", 0, true, false, "chest:Farm:4,5")]
    [InlineData("player:1", 2, true, false, "chest:Farm:4,5")]
    public void MineSupplyCanOnlyOfferDispatchableUnpreparedTransfers(string node, int slot, bool cancelled,
        bool alternative, string? expected)
    {
        var s = MinerByChest(alternative);
        var ledger = new StrategyCommitmentLedger { LedgerId = "supplies", SourceStateHash = s.StateHash };
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        PolicyEventCandidatePrediction[] Offers() => new EventCandidateRanker().Rank(new(),
            evaluator.EvaluateForAutonomousRuntimePlanning(s, [], ledger, prepareSkullKey: true))
            .Where(c => c.OptionId == "inventory.transfer_item").ToArray();
        SmallModelPlanEnvelope Plan(PolicyEventCandidatePrediction row) =>
            new DailyPlanCompiler().Compile([row], s.StateHash);
        var compiler = new ActionQueueCompiler();
        var original = Assert.Single(Offers());
        var plan = Plan(original);
        var queue = compiler.Compile(plan, s, ledger);
        Assert.Equal("pending", queue.Status);
        var transfer = Assert.Single(queue.Items, i => i.OptionId == "executor.transfer_material");
        var dispatch = new ActionQueueDispatchReadinessService();
        Assert.True(dispatch.Evaluate(queue, transfer, ledger, s.StateHash).Ready);
        Assert.False(dispatch.Evaluate(queue, transfer, ledger, "changed").Ready);
        ledger.Revision++;
        ledger.MaterialReservations = [new()
        {
            ReservationId = "other", SourceDecisionId = "other", NodeId = node, SlotIndex = slot,
            QualifiedItemId = slot == 25 ? "(W)0" : "(O)390", Quantity = 1, OwnerPlayerId = 1,
            Status = cancelled ? StrategyCommitmentStatuses.Cancelled : StrategyCommitmentStatuses.Active
        }];
        if (!cancelled)
        {
            Assert.Contains("dispatch_material_transfer_preparation_binding_drifted",
                dispatch.Evaluate(queue, transfer, ledger, s.StateHash).BlockingReasons);
            Assert.Equal("blocked", compiler.Compile(plan, s, ledger).Status);
            var request = new OptionAvailabilityCandidate { OptionId = original.OptionId, Parameters = original.Parameters };
            Assert.Empty(new EventCandidateRanker().Rank(new(), evaluator.Evaluate(s, [request], commitmentLedger: ledger)));
        }
        var offers = Offers();
        if (expected is null) { Assert.Empty(offers); return; }
        var selected = Assert.Single(offers);
        Assert.Contains(selected.Parameters, p => p.Name == "source_node_id" && p.Value == expected);
        var next = compiler.Compile(Plan(selected), s, ledger);
        Assert.Equal("pending", next.Status);
        Assert.True(dispatch.Evaluate(next, next.Items.Single(i => i.OptionId == "executor.transfer_material"),
            ledger, s.StateHash).Ready);
    }

    private static SnapshotEnvelope ReturningMiner(bool hasKey = false, int depth = 6, bool pickaxe = true)
    {
        var snapshot = GrandpaDirectionDailyCandidateBindingTests.GrandpaSnapshot();
        snapshot.State["locations"] = Snapshot("Mountain", "Mine", "Mine").State["locations"];
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        JsonObject Field(JsonNode value) => new() { ["value"] = value, ["status"] = "available" };
        player["location_id"] = Field("Mountain");
        player["tile_x"] = Field(4);
        player["tile_y"] = Field(5);
        player["has_skull_key"] = Field(hasKey);
        player["current_mine_level"] = Field(0);
        player["deepest_mine_level"] = Field(depth);
        player["energy"] = Field(100);
        player["health"] = Field(100);
        player["inventory"] = Field(pickaxe
            ? new JsonArray(new JsonObject { ["runtime_type"] = "StardewValley.Tools.Pickaxe", ["stack"] = 1 },
                new JsonObject { ["runtime_type"] = "StardewValley.Tools.MeleeWeapon", ["stack"] = 1,
                    ["context_tags"] = new JsonArray("category_weapon") },
                new JsonObject { ["slot_index"] = 2, ["qualified_item_id"] = "(O)153", ["stack"] = 1 })
            : new JsonArray());
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(new
        {
            material_inventory_graph = new { status = "available", value = new MaterialInventoryGraph
            {
                Status = "available",
                InventoryNodes = new[] { new MaterialInventoryNode
                {
                    InventoryKind = "player_inventory", SupplyState = "available", ActorUseAuthorized = true,
                    Slots = new[] { new MaterialInventorySlot { SlotIndex = 2, QualifiedItemId = "(O)153",
                        RuntimeType = "StardewValley.Object", Edibility = 5, Stack = 1, EdibilityProjectionStatus = "exact_object_edibility" } }
                } }
            } }
        });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    [Fact]
    public void MineLobbyCompilesNativeFloorOneConnectorThenPreservesDepthIntent()
    {
        var snapshot = Snapshot(
            "Mine",
            "UndergroundMine1",
            "UndergroundMine1");
        var option = Evaluate(snapshot, "100", "ordinary_mines");

        var candidate = Assert.Single(option.EventCandidates);
        Assert.True(candidate.Available, string.Join("|", candidate.BlockReasons));
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Equal("Mine", candidate.LocationId);
        Assert.Equal("ordinary_mine_ingress_route_step", candidate.AvailabilityClass);
        AssertParameter(candidate, "connector_kind", "action_warp");
        AssertParameter(candidate, "expected_target_location", "UndergroundMine1");
        AssertParameter(candidate, "continuation.option_id", "mining.reach_depth");
        AssertParameter(candidate, "continuation.target_depth", "100");
        AssertParameter(candidate, "continuation.target_location_family", "ordinary_mines");

        var ranked = Assert.Single(new EventCandidateRanker().Rank(
            new(),
            new OptionAvailabilityEnvelope
            {
                StateHash = snapshot.StateHash,
                CurrentTime = 900,
                Options = new[] { option }
            }));
        var plan = new DailyPlanCompiler().Compile(
            new[] { ranked },
            snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("traverse_connector", step.Kind);
        AssertParameter(step, "continuation.target_depth", "100");

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.traverse_connector", item.OptionId);
        AssertParameter(
            item.NormalizedCommand,
            "expected_target_location",
            "UndergroundMine1");
    }

    [Fact]
    public void RemoteLocationUsesExistingRouteToMineBeforeFloorOneEntry()
    {
        var snapshot = Snapshot("Mountain", "Mine", "Mine");
        var candidate = Assert.Single(
            Evaluate(snapshot, "60", "ordinary_mines").EventCandidates);

        Assert.True(candidate.Available, string.Join("|", candidate.BlockReasons));
        Assert.Equal("Mountain", candidate.LocationId);
        AssertParameter(candidate, "expected_target_location", "Mine");
        AssertParameter(candidate, "continuation.target_depth", "60");
    }

    [Fact]
    public void MineIngressRejectsWrongMineFamily()
    {
        var candidate = Assert.Single(
            Evaluate(
                Snapshot("Mine", "UndergroundMine1", "UndergroundMine1"),
                "100",
                "skull_cavern")
            .EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains(
            "target_location_family_mismatch_current_mine",
            candidate.BlockReasons);
    }

    [Fact]
    public void MineIngressFailsClosedWhenTransparentEdgeTargetsWrongFloor()
    {
        var candidate = Assert.Single(
            Evaluate(
                Snapshot("Mine", "UndergroundMine2", "UndergroundMine2"),
                "100",
                "ordinary_mines")
            .EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains(
            "ordinary_mine_floor_one_entry_unavailable",
            candidate.BlockReasons);
    }

    private static SnapshotEnvelope Shaft(int depth, string risk, int? chestX = null, bool acquired = false,
        string family = "ordinary_mines") =>
        MineElevatorMainlineTests.Floor(depth, false, risk, root =>
        {
            var mining = root["mining"]!;
            var mine = mining["current_mine"]!["value"]!;
            mine["mine_kind"] = family;
            mine["is_skull_cavern"] = family == "skull_cavern";
            mine["is_quarry_mine"] = family == "quarry_mine";
            mine["mine_area"] = family == "skull_cavern" ? 121 : family == "quarry_mine" ? 77377 : 0;
            root["player"]!["has_skull_key"] = new JsonObject
            {
                ["status"] = "available", ["value"] = acquired || family == "skull_cavern"
            };
            root["current_location"]!["mine_elevator_action_tiles"]!["value"] = new JsonArray();
            if (family == "skull_cavern")
                mining["tiles"]!["value"]!["exits"]![0]!["expected_destination"] =
                    JsonSerializer.SerializeToNode(new { location_id = "SkullCave", tile_x = 3, tile_y = 4 });
            var goals = mining["floor_objectives"]!["value"]!;
            goals["skull_key_applicable"] = depth == 120 && !acquired;
            goals["skull_key_acquired"] = acquired;
            goals["skull_key_reward_chests"] = chestX.HasValue
                ? JsonSerializer.SerializeToNode(new[] { new { tile_x = chestX.Value, tile_y = 5, contains_skull_key = true,
                    special_item_which = 4, interaction_kind = "overlay_object", expected_action_type = "SkullKeyChest" } })
                : new JsonArray();
        });

    private static ActionQueueItem ShaftCommand(SnapshotEnvelope snapshot, string family, int target, bool limits)
    {
        var parameters = new List<SmallModelActionParameter>
        {
            Parameter("target_location_family", family), Parameter("target_depth", target.ToString())
        };
        if (limits)
        {
            parameters.Add(Parameter("latest_exit_time", "2400"));
            parameters.Add(Parameter("minimum_reserve_health", "20"));
            parameters.Add(Parameter("minimum_reserve_energy", "10"));
        }
        var option = family == "skull_cavern" ? "mining.reach_depth" : "mining.obtain_skull_key";
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            new[] { new OptionAvailabilityCandidate { OptionId = option, Parameters = parameters.ToArray() } }, true);
        var candidate = Assert.Single(Assert.Single(available.Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.True(queue.Status == "pending", string.Join(";", item.BlockingReasons));
        return item;
    }

    [Theory]
    [InlineData(130, "unbounded", "executor.descend_ladder")]
    [InlineData(130, "day", "executor.descend_ladder")]
    [InlineData(130, "time", "executor.exit_mine")]
    [InlineData(130, "energy", "executor.exit_mine")]
    [InlineData(130, "health", "executor.exit_mine")]
    [InlineData(125, "unbounded", "executor.exit_mine")]
    [InlineData(125, "day", "executor.exit_mine")]
    [InlineData(125, "time", "executor.exit_mine")]
    [InlineData(125, "energy", "executor.exit_mine")]
    [InlineData(125, "health", "executor.exit_mine")]
    public void LoadedSkullCavernKeepsFloorDecision(int target, string risk, string expected)
    {
        var item = ShaftCommand(Shaft(125, risk, family: "skull_cavern"), "skull_cavern", target, risk != "unbounded");
        Assert.Equal(expected, item.OptionId);
    }

    [Theory]
    [InlineData(125, "skull_cavern", "ordinary_mines", "target_location_family_mismatch_current_mine")]
    [InlineData(77377, "quarry_mine", "quarry_mine", "quarry_mine_uses_acquire_golden_scythe_objective")]
    public void ForeignFloorNeverRoutesToOrdinaryLobby(int depth, string family, string requested, string reason)
    {
        var result = Evaluate(Shaft(depth, "", family: family), "50", requested);
        Assert.False(result.Available);
        Assert.Contains(reason, Assert.Single(result.EventCandidates).BlockReasons);
    }

    [Theory]
    [InlineData("Mine", "UndergroundMine1")]
    [InlineData("Mountain", "Mine")]
    public void ExplicitDeadlineBlocksIngressButDoesNotInventAClosingHour(string from, string to)
    {
        var snapshot = Snapshot(from, to, to);
        foreach (var clock in new[] { 1200, 2400 })
        {
            snapshot.State["time"] = JsonSerializer.SerializeToElement(new { time = new { status = "available", value = clock } });
            snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
            var available = Evaluate(snapshot, "37", "ordinary_mines");
            Assert.Equal(clock < 2400, Assert.Single(available.EventCandidates).Available);
        }
    }

    [Theory]
    [InlineData("time")]
    [InlineData("energy")]
    [InlineData("health")]
    public void KeyNotYetClaimedDoesNotOverrideSafety(string risk)
    {
        foreach (var (level, chest) in new (int, int?)[] { (119, null), (120, 3), (120, 8), (120, null) })
        {
            var item = ShaftCommand(Shaft(level, risk, chest), "ordinary_mines", 120, true);
            Assert.Equal("executor.exit_mine", item.OptionId);
            Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "mining_step_reason" &&
                p.Value.StartsWith("retreat_", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("time")]
    [InlineData("health")]
    [InlineData("energy")]
    public void EntryRecompilationCannotOutliveExplicitSafetyLimits(string risk)
    {
        SnapshotEnvelope At(bool unsafeNow)
        {
            var s = Snapshot("Mine", "UndergroundMine1", "UndergroundMine1");
            var player = JsonSerializer.SerializeToNode(s.State["player"])!;
            player["health"] = JsonSerializer.SerializeToNode(new { status = "available", value = unsafeNow && risk == "health" ? 20 : 21 });
            player["energy"]!["value"] = unsafeNow && risk == "energy" ? 10 : 10.5;
            s.State["player"] = JsonSerializer.SerializeToElement(player);
            s.State["time"] = JsonSerializer.SerializeToElement(new
            {
                time = new { status = "available", value = unsafeNow && risk == "time" ? 1620 : 1500 }
            });
            s.StateHash = SnapshotHash.ComputeStateHash(s.State);
            return s;
        }

        var request = new OptionAvailabilityCandidate
        {
            OptionId = "mining.reach_depth",
            Parameters =
            [
                Parameter("target_depth", "37"), Parameter("target_location_family", "ordinary_mines"),
                Parameter("latest_exit_time", "1620"), Parameter("minimum_reserve_health", "20"),
                Parameter("minimum_reserve_energy", "10")
            ]
        };
        var before = At(false);
        var after = At(true);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var options = evaluator.Evaluate(before, new[] { request });
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), options), before.StateHash);
        var compiler = new ActionQueueCompiler();
        Assert.Equal("pending", compiler.Compile(plan, before).Status);
        Assert.False(Assert.Single(evaluator.Evaluate(after, new[] { request }).Options.Single().EventCandidates).Available);
        plan.StateHash = after.StateHash;
        var blocked = compiler.Compile(plan, after);
        Assert.Contains(Assert.Single(blocked.Items).BlockingReasons, reason => reason.StartsWith("mine_ingress_", StringComparison.Ordinal));
    }

    [Fact]
    public void SkullKeyStillRequiresClaimBeforeTheSuccessfulExit()
    {
        var claim = ShaftCommand(Shaft(120, "time", 3), "ordinary_mines", 120, false);
        Assert.Equal("executor.interact", claim.OptionId);
        var approach = ShaftCommand(Shaft(120, "day", 8), "ordinary_mines", 120, true);
        Assert.Equal("executor.move_to_tile", approach.OptionId);
        var exit = ShaftCommand(Shaft(120, "time", acquired: true), "ordinary_mines", 120, true);
        Assert.Equal("executor.exit_mine", exit.OptionId);
        Assert.Contains(exit.NormalizedCommand.Parameters, p => p.Name == "mining_step_reason" &&
            p.Value == "skull_key_acquired_exit_ordinary_mines");
    }

    private static OptionAvailability Evaluate(
        SnapshotEnvelope snapshot,
        string targetDepth,
        string targetFamily) =>
        new CandidateOptionAvailabilityEvaluator()
            .Evaluate(
                snapshot,
                new[]
                {
                    new OptionAvailabilityCandidate
                    {
                        OptionId = "mining.reach_depth",
                        Parameters = new[]
                        {
                            Parameter("target_depth", targetDepth),
                            Parameter("target_location_family", targetFamily),
                            Parameter("latest_exit_time", "2400")
                        }
                    }
                })
            .Options[0];

    private static SnapshotEnvelope Snapshot(
        string currentLocation,
        string connectorTarget,
        string graphTarget)
    {
        var connectorKind = currentLocation == "Mine"
            ? "action_warp"
            : "warp";
        var stateJson = $$"""
        {
          "player": {
            "location_id": {"value":"{{currentLocation}}","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":4,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":5,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"{{currentLocation}}","width":12,"height":12,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[{"tile_x":5,"tile_y":5,"route_training_blocked":false}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_connectors": {"value":{"location_id":"{{currentLocation}}","connectors":[{"kind":"{{connectorKind}}","tile_x":5,"tile_y":5,"target_location":"{{connectorTarget}}","target_x":null,"target_y":null,"source_property":"Buildings.Action","resolved":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_gate_context": {"value":{"action_gates":[{"tile_x":5,"tile_y":5,"allowed_now":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_graph": {"value":{"edges":[{"kind":"{{connectorKind}}","from_location":"{{currentLocation}}","from_x":5,"from_y":5,"target_location":"{{graphTarget}}","target_x":null,"target_y":null,"resolved":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            stateJson,
            JsonOptions)!;
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-10-21T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SmallModelActionParameter Parameter(
        string name,
        string value) => new() { Name = name, Value = value };

    private static void AssertParameter(
        EventCandidate candidate,
        string name,
        string value) =>
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == name && parameter.Value == value);

    private static void AssertParameter(
        SmallModelPlanStep step,
        string name,
        string value) =>
        Assert.Contains(step.Parameters, parameter =>
            parameter.Name == name && parameter.Value == value);

    private static void AssertParameter(
        NormalizedCommand command,
        string name,
        string value) =>
        Assert.Contains(command.Parameters, parameter =>
            parameter.Name == name && parameter.Value == value);

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);
}
