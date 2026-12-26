using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class ObjectInteractionTrapTests
{
    private const string TrapBlock = "destructive_object_trap_preamble_blocked";

    [Theory]
    [InlineData("farm.collect_machine_outputs", "StardewValley.Object", false)]
    [InlineData("farm.process_machines", "StardewValley.Object", true)]
    [InlineData("farm.collect_machine_outputs", "StardewValley.Objects.Cask", true)]
    [InlineData("crafting.forge_item", "StardewValley.Object", false)]
    [InlineData("tailoring.sew_item", "StardewValley.Object", false)]
    public void SealedStandBlocksBeforeRankingAndOnRecompileAndDispatch(
        string option, string runtime, bool holdingItem)
    {
        var intent = option == "crafting.forge_item"
            ? ForgeMainlineTests.Intent()
            : new OptionAvailabilityCandidate { OptionId = option, ExplicitConfirmationGranted = true };
        var initial = TrapSnapshot(runtime, holdingItem, false, option: option);
        var trapped = TrapSnapshot(runtime, holdingItem, true, option: option);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var available = evaluator.Evaluate(initial, [intent], true);
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = initial.StateHash, GoalId = "goal.skills.raise_skill_levels", UseJointCalendar = true,
            RankedEventCandidates = new EventCandidateRanker().Rank(new(), available, "goal.skills.raise_skill_levels").ToArray()
        }, initial, 940, 560, 100);
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, initial);
        var item = Assert.Single(queue.Items);
        Assert.Equal(option switch
        {
            "crafting.forge_item" => "executor.forge_item",
            "tailoring.sew_item" => "executor.tailor_item",
            _ => "executor.collect_machine_output"
        }, item.OptionId);
        Assert.Equal("pending", queue.Status);

        // Isolate the preamble check from ordinary hash drift rejection.
        plan.StateHash = trapped.StateHash;
        var recompiled = compiler.Compile(plan, trapped);
        var old = new ActionQueueDispatchReadinessService().Evaluate(queue, item, new(), trapped.StateHash, trapped);
        var candidates = evaluator.Evaluate(trapped, [intent], true).Options.Single().EventCandidates;
        var original = Assert.Single(available.Options.Single().EventCandidates,
            c => c.Available && c.Kind != "load_machine_input_tile");
        var candidate = Assert.Single(candidates, c => c.CandidateId == original.CandidateId);
        if (option == "farm.process_machines")
            Assert.Contains(candidates, c => c.Kind == "load_machine_input_tile" && c.Available);
        Assert.False(candidate.Available, $"old ready={old.Ready}; recompiled={recompiled.Status}");
        Assert.Contains(TrapBlock, candidate.BlockReasons);
        Assert.Equal("blocked", recompiled.Status);
        Assert.Contains(TrapBlock, recompiled.Items.Single().BlockingReasons);
        Assert.False(old.Ready);
        Assert.Contains(TrapBlock, old.BlockingReasons);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, new(), initial.StateHash, initial).Ready);
    }

    [Theory]
    [InlineData("StardewValley.Object", false, false)]
    [InlineData("StardewValley.Object", false, true)]
    [InlineData("StardewValley.Objects.WoodChipper", true, false)]
    public void OpeningOrPassableNeighborOrReadyIndependentOverrideCanStillCollect(
        string runtime, bool enclosed, bool passable)
    {
        var snapshot = TrapSnapshot(runtime, false, enclosed, passable);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["farm.collect_machine_outputs"], true);
        var candidate = Assert.Single(available.Options.Single().EventCandidates, c => c.TileX == 64);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        var result = new ActionQueueDispatchReadinessService().Evaluate(queue, Assert.Single(queue.Items), new(), snapshot.StateHash, snapshot);
        Assert.True(result.Ready, string.Join(";", result.BlockingReasons));
    }

    [Theory]
    [InlineData("executor.interact", "StardewValley.Object", "Crafting", false)]
    [InlineData("executor.interact", "StardewValley.Object", "interactive", false)]
    [InlineData("executor.interact", "StardewValley.Torch", "Crafting", true)]
    [InlineData("executor.interact", "StardewValley.Objects.Chest", "Crafting", true)]
    [InlineData("executor.collect_spawned_object", "StardewValley.Object", "Basic", true)]
    public void MapDispatchDistinguishesTheTargetBranchFromTheOtherThreeObjects(
        string optionId, string runtime, string objectType, bool allowed)
    {
        var s = TrapSnapshot(runtime, false, true, objectType: objectType);
        var item = new ActionQueueItem
        {
            Status = "pending", OptionId = optionId,
            NormalizedCommand = new()
            {
                StateHash = s.StateHash, OptionId = optionId,
                Parameters = [new() { Name = "target_tile_x", Value = "64" }, new() { Name = "target_tile_y", Value = "15" }]
            }
        };
        var result = new ActionQueueDispatchReadinessService().Evaluate(new(), item, new(), s.StateHash, s);
        Assert.Equal(allowed, result.Ready);
        if (!allowed)
            Assert.Contains(TrapBlock, result.BlockingReasons);
    }

    private static SnapshotEnvelope TrapSnapshot(string runtime, bool holding, bool trapped,
        bool passable = false, string option = "farm.collect_machine_outputs", string objectType = "Crafting")
    {
        var snapshot = option switch
        {
            "crafting.forge_item" => ForgeMainlineTests.Snapshot(),
            "tailoring.sew_item" => TailoringMainlineTests.Snapshot(),
            _ => MachineFamilyMainlineTests.Snapshot(MachineFamilyMainlineTests.MaterialGraphSnapshot(
                new("Furnace", "(BC)13", "380", "(O)380", "335", "(O)335", 10, 120, 120)))
        };
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        var x = player["tile_x"]!["value"]!.GetValue<int>();
        var y = player["tile_y"]!["value"]!.GetValue<int>();
        var declaring = runtime == "StardewValley.Objects.Cask" ? "StardewValley.Object" : runtime;
        var rows = new[] { (x, y - 1), (x + 1, y), (x, y + 1), (x - 1, y) }.Select((tile, index) => new
        {
            tile_x = tile.Item1, tile_y = tile.Item2, object_present = index != 0 || trapped || passable,
            object_passable = index == 0 && passable, direction_from_player = index,
            runtime_type = index == 1 ? runtime : "StardewValley.Object", object_type = index == 1 ? objectType : "Crafting",
            check_for_action_declaring_type = index == 1 ? declaring : "StardewValley.Object",
            native_null_tool_branch_reachable = index != 1 || declaring == "StardewValley.Object"
        });
        player["object_trap_recovery"] = JsonSerializer.SerializeToNode(new
        {
            status = "available", value = new
            {
                location_id = "Farm", player_tile_x = x, player_tile_y = y, is_applicable = true,
                active_menu_clear = true, player_not_riding_horse = true, active_object_clear = !holding,
                trapped_by_four_non_passable_objects = trapped, destructive_native_fallback_enabled = false,
                adjacent_objects = rows
            }
        });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }
}
