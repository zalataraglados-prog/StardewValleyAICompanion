using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class MineElevatorMainlineTests
{
    [Theory]
    [InlineData("mining.use_elevator", "ordinary_mines", 25)]
    [InlineData("mining.use_elevator", "ordinary_mines", 26)]
    [InlineData("mining.use_elevator", "skull_cavern", 25)]
    [InlineData("mining.reach_depth", "ordinary_mines", 27)]
    public void LocalRecheckPreservesPlanningGatesAndFreshLanding(string optionId, string family, int target)
    {
        var snapshot = Snapshot(family, target);
        var request = new OptionAvailabilityCandidate
        {
            OptionId = optionId,
            Parameters = [
                new() { Name = "target_depth", Value = target.ToString() },
                new() { Name = "target_location_family", Value = family }
            ]
        };
        var planned = Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [request], true).Options);
        var rechecked = CandidateOptionAvailabilityEvaluator.RecheckLocalElevator(snapshot, request);
        Assert.Equal(planned.Available, rechecked.Available);
        Assert.Equal(planned.ExecutionAuthorization, rechecked.ExecutionAuthorization);
        Assert.Equal(planned.CompileStatus, rechecked.CompileStatus);
        Assert.Equal(planned.BindingStatus, rechecked.BindingStatus);
        Assert.Equal(planned.BlockingReasons, rechecked.BlockingReasons);
        Assert.Equal(JsonSerializer.Serialize(planned.EventCandidates), JsonSerializer.Serialize(rechecked.EventCandidates));
    }

    [Fact]
    public void OfferedCheckpointCompilesThroughExistingCloseMenuPrimitive()
    {
        var snapshot = Snapshot("ordinary_mines", 25);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[]
            {
                new OptionAvailabilityCandidate
                {
                    OptionId = "mining.use_elevator",
                    Parameters = new[]
                    {
                        new SmallModelActionParameter { Name = "target_depth", Value = "25" },
                        new SmallModelActionParameter { Name = "target_location_family", Value = "ordinary_mines" }
                    }
                }
            },
            true);

        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("select_mine_elevator_floor", candidate.Kind);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), availability), snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("close_menu", step.Kind);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.close_menu", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Contains(item.NormalizedCommand.Parameters, row => row.Name == "expected_mine_level_after" && row.Value == "25");
        Assert.Contains(item.NormalizedCommand.Parameters, row => row.Name == "target_runtime_identity" && row.Value == "identity");
    }

    [Fact]
    public void ReachDepthReusesElevatorChainAndPreservesFinalObjective()
    {
        var snapshot = Snapshot("ordinary_mines", 27);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[]
            {
                new OptionAvailabilityCandidate
                {
                    OptionId = "mining.reach_depth",
                    Parameters = new[]
                    {
                        new SmallModelActionParameter { Name = "target_depth", Value = "27" },
                        new SmallModelActionParameter { Name = "target_location_family", Value = "ordinary_mines" }
                    }
                }
            },
            true);

        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("select_mine_elevator_floor", candidate.Kind);
        Assert.StartsWith("mining.reach_depth:elevator:", candidate.CandidateId, StringComparison.Ordinal);
        Assert.Contains(candidate.Parameters, row => row.Name == "target_depth" && row.Value == "25");
        Assert.Contains(candidate.Parameters, row => row.Name == "continuation.option_id" && row.Value == "mining.reach_depth");
        Assert.Contains(candidate.Parameters, row => row.Name == "continuation.target_depth" && row.Value == "27");

        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), availability), snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("close_menu", step.Kind);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.close_menu", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Contains(item.NormalizedCommand.Parameters, row => row.Name == "expected_mine_level_after" && row.Value == "25");
    }

    [Theory]
    [InlineData("ordinary_mines", "ordinary_mines", 130, "ordinary_mine_target_depth_out_of_range")]
    [InlineData("ordinary_mines", "skull_cavern", 130, "target_location_family_mismatch_current_mine")]
    public void ReachDepthNeverUsesOrdinaryElevatorForInvalidOrDifferentMineFamily(
        string currentFamily,
        string requestedFamily,
        int target,
        string reason)
    {
        var snapshot = Snapshot(currentFamily, target);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[]
            {
                new OptionAvailabilityCandidate
                {
                    OptionId = "mining.reach_depth",
                    Parameters = new[]
                    {
                        new SmallModelActionParameter { Name = "target_depth", Value = target.ToString() },
                        new SmallModelActionParameter { Name = "target_location_family", Value = requestedFamily }
                    }
                }
            },
            true);

        var option = Assert.Single(availability.Options);
        Assert.False(option.Available);
        var candidate = Assert.Single(option.EventCandidates);
        Assert.Equal("mining_reach_depth_plan_envelope", candidate.Kind);
        Assert.Contains(reason, candidate.BlockReasons);
        Assert.DoesNotContain("elevator", candidate.CandidateId, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ordinary_mines", 23, "mine_elevator_target_must_be_zero_or_multiple_of_five_through_120")]
    [InlineData("skull_cavern", 25, "mine_elevator_requires_ordinary_mines_family")]
    [InlineData("ordinary_mines", 45, "mine_elevator_target_beyond_unlocked_checkpoint")]
    public void InvalidTargetIsExcludedBeforeRanking(string family, int target, string reason)
    {
        var snapshot = Snapshot(family, target);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[]
            {
                new OptionAvailabilityCandidate
                {
                    OptionId = "mining.use_elevator",
                    Parameters = new[]
                    {
                        new SmallModelActionParameter { Name = "target_depth", Value = target.ToString() },
                        new SmallModelActionParameter { Name = "target_location_family", Value = family }
                    }
                }
            },
            true);
        var option = Assert.Single(availability.Options);
        Assert.False(option.Available);
        Assert.Contains(reason, Assert.Single(option.EventCandidates).BlockReasons);
    }

    [Fact]
    public void RuntimeUsesOnlyNativeElevatorMenuClick()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MineElevator.cs"));
        var interact = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.Interact.cs"));
        var adapter = File.ReadAllText(Path.Combine(root, "src", "StardewAI.TransparentBridge", "Adapters", "CurrentLocationReadAdapter.cs"));
        Assert.Contains("receiveLeftClick", source, StringComparison.Ordinal);
        Assert.Contains("mine.getTileIndexAt(target.X, target.Y, \"Buildings\", \"mine\") == 112", interact, StringComparison.Ordinal);
        Assert.Contains("MineShaft.checkAction Buildings/mine tile index 112", adapter, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.enterMine", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.warpFarmer", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ridingMineElevator =", source, StringComparison.Ordinal);
    }

    internal static SnapshotEnvelope Floor(int depth, bool open, string risk = "", Action<JsonNode>? change = null)
    {
        var root = JsonSerializer.SerializeToNode(Snapshot("ordinary_mines", 35).State)!;
        JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { value, status = "available" })!;
        var location = depth == 0 ? "Mine" : $"UndergroundMine{depth}";
        var player = root["player"]!;
        player["location_id"]!["value"] = location;
        player["current_mine_level"]!["value"] = depth;
        player["facing_direction"] = Field(0);
        var mine = root["mining"]!;
        var current = mine["current_mine"]!["value"]!;
        current["location_id"] = location;
        current["mine_level"] = depth;
        if (depth == 0) mine.AsObject().Remove("current_mine");
        var resources = mine["player_resources"]!["value"]!;
        resources["current_time"] = risk == "time" ? 2400 : 1200;
        root["time"]!["time"]!["value"] = resources["current_time"]!.DeepClone();
        resources["energy"] = risk == "energy" ? 10 : 220;
        resources["health"] = risk == "health" ? 10 : 100;
        var tiles = mine["tiles"]!["value"]!;
        tiles["exits"] = JsonSerializer.SerializeToNode(new[] { new { tile_x = 5, tile_y = 5, tile_index = 115,
            expected_destination = new { location_id = "Mine", tile_x = 23, tile_y = 8 } } });
        tiles["ladders"] = JsonSerializer.SerializeToNode(new[] { new { tile_x = 3, tile_y = 5, tile_index = 173 } });
        root["locations"]!["collision_grid"]!["value"] = tiles["collision_context"]!.DeepClone();
        root["locations"]!["route_action_branch_coverage"] = Field(new { rows = depth == 0
            ? new object[] { new { tile_x = 4, tile_y = 4, branch = "MineElevator", source_property = "Buildings.Action",
                raw_action = "MineElevator", route_training_blocked = true } }
            : Array.Empty<object>() });
        root["current_location"]!["map"] = Field(new { width = 12, height = 12 });
        root["current_location"]!["route_context"] = Field(new { location_id = location });
        root["current_location"]!["mine_elevator_action_tiles"] = Field(new[] { new
        {
            tile_x = 4, tile_y = 4, action_type = "MineElevator", lowest_level_reached = 40, menu_available = true,
            action = depth == 0 ? "MineElevator" : null, mine_tile_index = depth == 0 ? (int?)null : 112,
            native_dispatch = depth == 0 ? "GameLocation.performAction Action=MineElevator" :
                "MineShaft.checkAction Buildings/mine tile index 112"
        } });
        var menus = root["menus"]!;
        menus["active_menu"] = Field(new { is_open = open, type = open ? "MineElevatorMenu" : "" });
        var menu = menus["menu_specific_state"]!["value"]!;
        menu["current_mine_level"] = depth;
        menu["is_current_location_mineshaft"] = depth > 0;
        menu["entries"]![1]!["floor"] = 35;
        if (!open) menus["menu_specific_state"] = Field(new { });
        change?.Invoke(root);
        var state = root.Deserialize<Dictionary<string, JsonElement>>()!;
        return new SnapshotEnvelope { State = state, StateHash = SnapshotHash.ComputeStateHash(state) };
    }

    private static SmallModelPlanEnvelope ElevatorPlan(SnapshotEnvelope snapshot, bool reach)
    {
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[]
        {
            new OptionAvailabilityCandidate
            {
                OptionId = reach ? "mining.reach_depth" : "mining.use_elevator",
                Parameters =
                [
                    new() { Name = "target_depth", Value = reach ? "37" : "35" },
                    new() { Name = "target_location_family", Value = "ordinary_mines" },
                    new() { Name = "latest_exit_time", Value = "2400" },
                    new() { Name = "minimum_reserve_energy", Value = "10" },
                    new() { Name = "minimum_reserve_health", Value = "20" }
                ]
            }
        }, true);
        return new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), snapshot.StateHash);
    }

    private static ActionQueueItem CheckedCommand(SnapshotEnvelope snapshot, bool reach)
    {
        var plan = ElevatorPlan(snapshot, reach);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.True(queue.Status == "pending", string.Join(";", item.BlockingReasons));
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, new(), snapshot.StateHash, snapshot).Ready);
        return item;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(10, false)]
    [InlineData(25, false)]
    [InlineData(10, true)]
    [InlineData(25, true)]
    public void OpensProjectedNativeEndpointThroughDailyQueue(int depth, bool reach)
    {
        var item = CheckedCommand(Floor(depth, false), reach);
        Assert.Equal("executor.interact", item.OptionId);
        Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "expected_action_type" && p.Value == "MineElevator");
    }

    [Theory]
    [InlineData(10, "time")]
    [InlineData(25, "time")]
    [InlineData(10, "energy")]
    [InlineData(25, "energy")]
    [InlineData(10, "health")]
    [InlineData(25, "health")]
    public void ElevatorNeverConvertsARetreatIntoDescent(int depth, string risk)
    {
        Assert.Equal("executor.exit_mine", CheckedCommand(Floor(depth, false, risk), true).OptionId);
        var selection = CheckedCommand(Floor(depth, true, risk), true);
        Assert.Equal("executor.close_menu", selection.OptionId);
        Assert.Contains(selection.NormalizedCommand.Parameters, p => p.Name == "expected_mine_level_after" && p.Value == "0");
        Assert.DoesNotContain(selection.NormalizedCommand.Parameters, p => p.Name == "continuation.target_depth");
    }

    [Fact]
    public void OrdinaryDescentKeepsTheOriginalObjectiveAndLimits()
    {
        var item = CheckedCommand(Floor(10, true), true);
        var parameters = item.NormalizedCommand.Parameters;
        Assert.Contains(parameters, p => p.Name == "expected_mine_level_after" && p.Value == "35");
        Assert.Contains(parameters, p => p.Name == "continuation.target_depth" && p.Value == "37");
        Assert.Contains(parameters, p => p.Name == "continuation.minimum_reserve_energy" && p.Value == "10");
        Assert.Contains(parameters, p => p.Name == "continuation.minimum_reserve_health" && p.Value == "20");
        Assert.Contains(parameters, p => p.Name == "continuation.latest_exit_time" && p.Value == "2400");
    }

    [Theory]
    [InlineData(0, "coverage")]
    [InlineData(0, "branch")]
    [InlineData(0, "touch")]
    [InlineData(10, "wrong_index")]
    [InlineData(10, "no_endpoint")]
    [InlineData(10, "position")]
    [InlineData(10, "other_region")]
    [InlineData(10, "different_floor")]
    [InlineData(10, "unlock")]
    [InlineData(10, "menu")]
    [InlineData(10, "locked_menu")]
    [InlineData(10, "identity")]
    [InlineData(10, "time")]
    public void ReplanningAndDispatchRejectChangedElevatorEvidence(int depth, string change)
    {
        var open = change is "locked_menu" or "identity" or "time";
        var original = Floor(depth, open);
        var plan = ElevatorPlan(original, depth > 0);
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, original);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", queue.Status);
        var updated = Floor(depth, open, change, root =>
        {
            var endpoints = root["current_location"]!["mine_elevator_action_tiles"]!;
            var endpoint = endpoints["value"]![0]!;
            var menu = root["menus"]!["menu_specific_state"]!["value"]!;
            switch (change)
            {
                case "coverage": root["locations"]!["route_action_branch_coverage"]!["value"]!["rows"]![0]!["branch"] = "Unknown"; break;
                case "branch": endpoint["action"] = "Unknown"; break;
                case "touch": root["locations"]!["route_action_branch_coverage"]!["value"]!["rows"]![0]!["source_property"] = "Back.TouchAction"; break;
                case "wrong_index": endpoint["mine_tile_index"] = 115; break;
                case "no_endpoint": endpoints["value"] = new JsonArray(); break;
                case "position": endpoint["tile_x"] = 7; break;
                case "other_region": root["mining"]!["current_mine"]!["value"]!["mine_kind"] = "skull_cavern"; break;
                case "different_floor": root["player"]!["current_mine_level"]!["value"] = 25; break;
                case "unlock": endpoint["lowest_level_reached"] = 30; break;
                case "menu": root["menus"]!["active_menu"]!["value"] = new JsonObject { ["is_open"] = true, ["type"] = "GameMenu" }; break;
                case "locked_menu": menu["entries"]![1]!["selectable"] = false; break;
                case "identity": menu["menu_identity_sha256"] = "changed"; break;
            }
        });
        // Isolate semantic drift from the generic stale-state guard.
        plan.StateHash = updated.StateHash;
        Assert.NotEqual("pending", compiler.Compile(plan, updated).Status);
        item.NormalizedCommand.StateHash = updated.StateHash;
        var guard = new ActionQueueDispatchReadinessService();
        Assert.False(guard.Evaluate(queue, item, new(), updated.StateHash, updated).Ready);
    }

    [Fact]
    public void StandApproachDoesNotAuthorizeOpeningBeforeReplanning()
    {
        var snapshot = Floor(10, false, change: root => root["player"]!["tile_y"]!["value"] = 8);
        var approach = CheckedCommand(snapshot, false);
        Assert.Equal("executor.move_to_tile", approach.OptionId);
        Assert.Contains(approach.NormalizedCommand.Parameters, p => p.Name == "elevator_action_tile_x");
        Assert.Equal("executor.interact", CheckedCommand(Floor(10, false), false).OptionId);
    }

    private static SnapshotEnvelope Snapshot(string requestedFamily, int target)
    {
        object Field(object value) => new
        {
            value,
            status = "available",
            source = new { kind = "game_object", path = "test" },
            adapter = "test",
            read_at_tick = 1,
            confidence = 1
        };
        var raw = new Dictionary<string, object>
        {
            ["player"] = new Dictionary<string, object>
            {
                ["location_id"] = Field("UndergroundMine"),
                ["tile_x"] = Field(4),
                ["tile_y"] = Field(5),
                ["deepest_mine_level"] = Field(40),
                ["current_mine_level"] = Field(10)
            },
            ["current_location"] = new Dictionary<string, object>
            {
                ["mine_elevator_action_tiles"] = Field(Array.Empty<object>())
            },
            ["locations"] = new Dictionary<string, object>
            {
                ["collision_grid"] = Field(new { }),
                ["route_graph"] = Field(new { }),
                ["route_connectors"] = Field(Array.Empty<object>())
            },
            ["menus"] = new Dictionary<string, object>
            {
                ["active_menu"] = Field(new { is_open = true, type = "MineElevatorMenu" }),
                ["sleep_prompt_context"] = Field(new { prompt_open = false }),
                ["menu_specific_state"] = Field(new
                {
                    kind = "mine_elevator",
                    current_mine_level = 10,
                    lowest_level_reached = 40,
                    is_current_location_mineshaft = true,
                    entries = new[]
                    {
                        new { floor = 0, visible = true, selectable = true },
                        new { floor = 25, visible = true, selectable = true }
                    },
                    menu_identity_sha256 = "identity"
                })
            },
            ["mining"] = new Dictionary<string, object>
            {
                ["current_mine"] = Field(new
                {
                    location_id = "UndergroundMine",
                    mine_level = 10,
                    mine_area = 0,
                    mine_kind = requestedFamily,
                    is_loaded_current_location = true,
                    is_skull_cavern = false,
                    is_quarry_mine = false,
                    is_dangerous = false,
                    additional_difficulty = 0
                }),
                ["tiles"] = Field(new
                {
                    player_tile = new { tile_x = 4, tile_y = 5 },
                    map = new { width = 12, height = 12, status = "loaded_field_only" },
                    collision_context = new
                    {
                        status = "available",
                        encoding = "row_major_strings_1_blocked_0_passable",
                        width = 12,
                        height = 12,
                        blocked_rows = Enumerable.Repeat("000000000000", 12).ToArray()
                    },
                    exits = Array.Empty<object>(),
                    ladders = Array.Empty<object>(),
                    shafts = Array.Empty<object>(),
                    elevators = Array.Empty<object>()
                }),
                ["objects"] = Field(new[] { new { tile_x = 7, tile_y = 5, qualified_item_id = "(O)32", is_breakable_stone = true, best_pickaxe_hits_remaining = 1 } }),
                ["resource_clumps"] = Field(Array.Empty<object>()),
                ["monsters"] = Field(Array.Empty<object>()),
                ["floor_objectives"] = Field(new { must_kill_all_monsters_to_advance = false, enemy_count = 0, ladder_has_spawned = false }),
                ["reward_chests"] = Field(Array.Empty<object>()),
                ["player_resources"] = Field(new
                {
                    health = 100,
                    max_health = 100,
                    energy = 220,
                    max_energy = 270,
                    mining_level = 5,
                    combat_level = 4,
                    current_time = 1200,
                    deepest_mine_level = 40,
                    staircase_count = 0,
                    selected_slot_index = 0,
                    food_slots = Array.Empty<object>(),
                    cardinal_movement = new { tile_duration_ms = 100.0, status = "exact_mine_cardinal_input_without_collision_delay" }
                }),
                ["completeness"] = Field(new { status = "complete", unavailable_reasons = Array.Empty<string>() })
            },
            ["time"] = new Dictionary<string, object> { ["time"] = Field(600) }
        };
        var json = JsonSerializer.Serialize(raw, JsonOptions);
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-12T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "StardewValleyAICompanion.sln"))) return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
