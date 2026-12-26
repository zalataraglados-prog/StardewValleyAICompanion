using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class WildTreeChopAcquisitionMainlineTests
{
    private const string OptionId = "foraging.chop_wild_tree";

    [Fact]
    public void OptionalWorkRecompilesAfterOneStatChangeInsteadOfReusingTheSecondQuote()
    {
        var state = JsonNode.Parse(StateJson("ready", false, false))!;
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        state["current_location"]!["home_context"] = Field(new { home_available = true, home_location_id = "FarmHouse",
            bed_tile_has_bed = true, bed_tile_x = 2, bed_tile_y = 4 });
        state["locations"]!["route_graph"] = Field(new { edges = new[] {
            new { kind = "warp", from_location = "Farm", from_x = 20, from_y = 10, target_location = "FarmHouse",
                target_x = 2, target_y = 5, resolved = true } } });
        state["locations"]!["route_connectors"] = Field(new { location_id = "Farm", connectors = new[] {
            new { kind = "warp", tile_x = 20, tile_y = 10, target_location = "FarmHouse",
                target_x = 2, target_y = 5, resolved = true } } });
        var trees = state["current_location"]!["terrain_features"]!["value"]!.AsArray();
        var other = trees[0]!.DeepClone();
        other["tile_x"] = 16;
        trees.Add(other);
        for (var before = 25; before <= 26; before++)
        {
            var source = Snapshot(state.ToJsonString());
            var available = new CandidateOptionAvailabilityEvaluator().Evaluate(source, new[] { OptionId }, true);
            var rows = new EventCandidateRanker().Rank(new BaselineTrainingReport(), available).ToArray();
            var plan = new DailyPlanCompiler().CompileJointRequest(new()
            {
                StateHash = source.StateHash, GoalId = "grandpa.maximum_21", UseJointCalendar = true,
                PlanDayClose = true, CompareOptionalLocalWork = true, RankedEventCandidates = rows
            }, source, 900, 300, 200);
            var accepted = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted"));
            Assert.Contains(accepted.Reasons, reason => reason.StartsWith("optional_local_", StringComparison.Ordinal));
            var queue = new ActionQueueCompiler().Compile(plan, source);
            Assert.Equal("pending", queue.Status);
            var item = Assert.Single(queue.Items, q => q.OptionId == "executor.clear_obstacle");
            Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "expected_trees_chopped_before" && p.Value == before.ToString());
            Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "expected_trees_chopped_after" && p.Value == (before + 1).ToString());
            if (before == 26) break;
            var cut = plan.Steps.Last().TargetTileX;
            trees.RemoveAt(trees[0]!["tile_x"]!.GetValue<int>() == cut ? 0 : 1);
            trees[0]!["tree_chop_trees_chopped_before"] = 26;
            trees[0]!["tree_chop_trees_chopped_after"] = 27;
            state["player"]!["tile_x"] = Field(plan.Steps.First().TargetTileX!.Value);
        }
    }

    [Fact]
    public void ReadyWildTreeReusesClearObstacleNativeAxeQueue()
    {
        var snapshot = Snapshot(StateJson("ready", hasSeed: false, hasMoss: false));
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { OptionId },
            includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("clear_obstacle_tile", candidate.Kind);
        Assert.Equal(660, candidate.EstimatedTicks);
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "route_distance_tiles" && value.Value == "1");
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "stand_tile_x" && value.Value == "11");
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "stand_tile_y" && value.Value == "10");
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "terminal_action_ticks" && value.Value == "600");
        Assert.Contains(candidate.Parameters, value => value.Name == "clear_completion_mode" && value.Value == "wild_tree_removed");
        Assert.Contains(candidate.Parameters, value => value.Name == "required_tool_kind" && value.Value == "axe");
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "authoritative_route_sources_json" &&
            value.Value.Contains(
                "wild_tree:1:0",
                StringComparison.Ordinal) &&
            value.Value.Contains(
                "native_wild_tree_chop_drop",
                StringComparison.Ordinal));

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Contains(plan.Steps, step => step.Kind == "clear_obstacle");

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.True(
            queue.Status == "pending",
            queue.Status + ":" + string.Join(";", queue.Items.SelectMany(value => value.BlockingReasons)));
        var item = Assert.Single(queue.Items, value => value.OptionId == "executor.clear_obstacle");
        Assert.Empty(item.BlockingReasons);
        Assert.Contains(item.NormalizedCommand.Parameters, value => value.Name == "tree_chop_tree_type" && value.Value == "1");
        Assert.Contains(item.NormalizedCommand.Parameters, value => value.Name == "expected_trees_chopped_after" && value.Value == "26");
        Assert.Contains("present=false", Assert.Single(item.NormalizedCommand.Steps).ExpectedEffect, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, "blocked_tree_seed_must_be_harvested_first")]
    [InlineData(false, true, "blocked_tree_moss_must_be_harvested_first")]
    public void PendingTreeProductsAreExcludedUpstream(bool hasSeed, bool hasMoss, string status)
    {
        var snapshot = Snapshot(StateJson(status, hasSeed, hasMoss));
        var candidate = Assert.Single(Assert.Single(
            new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { OptionId }, true).Options).EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains(status, candidate.BlockReasons);
    }

    [Fact]
    public void CompilerRejectsFreshOutputAndStatProjectionDrift()
    {
        var initial = Snapshot(StateJson("ready", hasSeed: false, hasMoss: false));
        var ranked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            new CandidateOptionAvailabilityEvaluator().Evaluate(initial, new[] { OptionId }, true));
        var plan = new DailyPlanCompiler().Compile(ranked, initial.StateHash);
        var drifted = Snapshot(StateJson(
            "ready",
            hasSeed: false,
            hasMoss: false,
            minimumWood: 18,
            treesChoppedAfter: 27));
        plan.StateHash = drifted.StateHash;

        var queue = new ActionQueueCompiler().Compile(plan, drifted);

        Assert.Equal("blocked", queue.Status);
        var item = Assert.Single(queue.Items, value => value.OptionId == "executor.clear_obstacle");
        Assert.Contains("wild_tree_chop_output_domain_drifted", item.BlockingReasons);
        Assert.Contains("wild_tree_chop_stat_or_experience_projection_drifted", item.BlockingReasons);
    }

    [Fact]
    public void RuntimeAdmissionAndTypedFieldsAreExplicit()
    {
        var declaration = OptionCapabilityRegistrySource.GetRequired(OptionId);
        Assert.Equal(OptionRuntimeStatus.RuntimeVerified, declaration.RuntimeEvidenceStatus);
        Assert.Contains(OptionId, OptionCapabilityRegistrySource.TrainingAllowlist);

        var request = new TrainingExecutionRequest
        {
            TreeChopTreeType = "1",
            TreeChopProjectionStatus = "exact_live_tree_and_locked_wild_tree_chop_domain",
            ExpectedTreePresentAfter = false,
            ExpectedTreesChoppedBefore = 25,
            ExpectedTreesChoppedAfter = 26
        };
        var json = JsonSerializer.Serialize(request, JsonOptions);
        var roundTrip = JsonSerializer.Deserialize<TrainingExecutionRequest>(json, JsonOptions)!;

        Assert.Equal("1", roundTrip.TreeChopTreeType);
        Assert.False(roundTrip.ExpectedTreePresentAfter);
        Assert.Equal(25, roundTrip.ExpectedTreesChoppedBefore);
        Assert.Equal(26, roundTrip.ExpectedTreesChoppedAfter);
    }

    [Fact]
    public void DeferredNativeDropPickupReusesSharedPrimitiveWithExactSourceProof()
    {
        var snapshot = Snapshot(StateJson(
            "ready",
            hasSeed: false,
            hasMoss: false));
        var request = DeferredPickupRequest(snapshot.StateHash);

        var queue = new ActionQueueCompiler().Compile(request, snapshot);

        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.pickup_debris", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal(
            "pickup_debris",
            Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void DeferredNativeDropPickupRejectsAuthoritativeSourceDrift()
    {
        var snapshot = Snapshot(StateJson(
            "ready",
            hasSeed: false,
            hasMoss: false));
        var request = DeferredPickupRequest(snapshot.StateHash);
        request.Actions[0].Parameters = request.Actions[0].Parameters
            .Select(parameter => parameter.Name == "acquisition_source_id"
                ? new SmallModelActionParameter
                {
                    Name = parameter.Name,
                    Value = "wild_tree:2:0"
                }
                : parameter)
            .ToArray();

        var queue = new ActionQueueCompiler().Compile(request, snapshot);

        Assert.Equal("blocked", queue.Status);
        Assert.Contains(
            "deferred_pickup_authoritative_source_drifted",
            Assert.Single(queue.Items).BlockingReasons);
    }

    [Fact]
    public void RuntimeSourceKeepsOneClearObstacleStateMachineAndNativeReceipts()
    {
        var root = FindRepositoryRoot();
        var clearance = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.ObstacleClearance.cs"));
        var chop = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.WildTreeChop.cs"));
        var verification = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.WildTreeChop.Verification.cs"));
        var pickup = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MachinesAndPickup.cs"));
        var nativeEvidenceIsolation = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.NativeEvidenceIsolation.cs"));
        var terrain = File.ReadAllText(Path.Combine(root, "src", "StardewAI.TransparentBridge", "Adapters", "CurrentLocationReadAdapter.TerrainExperience.cs"));
        var bridgeEntry = File.ReadAllText(Path.Combine(root, "src", "StardewAI.TransparentBridge", "ModEntry.cs"));
        var trainingLauncher = File.ReadAllText(Path.Combine(root, "src", "StardewAI.Core", "Training", "StardewTrainingSessionLauncher.cs"));
        var smoke = File.ReadAllText(Path.Combine(root, "scripts", "Invoke-RuntimeClearObstacleSmoke.ps1"));

        Assert.Contains("ValidateWildTreeChopExecutionRequest", clearance, StringComparison.Ordinal);
        Assert.Contains("WildTreeChopWaitingForFall", clearance, StringComparison.Ordinal);
        Assert.Contains("TreeToolTracePatch.Begin", clearance, StringComparison.Ordinal);
        Assert.Contains("TreesChopped", chop, StringComparison.Ordinal);
        Assert.Contains("complete_stochastic_native_branch_domain_no_rng_consumed", chop, StringComparison.Ordinal);
        Assert.Contains("data.SeedItemId != expected.SeedItemId", chop, StringComparison.Ordinal);
        Assert.Contains("lumberjack_profession", chop, StringComparison.Ordinal);
        Assert.Contains("Game1.IsMultiplayer ? 4 : 5 + deterministicExtra", chop, StringComparison.Ordinal);
        Assert.Contains("row.MaxStack >= row.MinStack", chop, StringComparison.Ordinal);
        Assert.Contains("row.QualityModifiers is null", chop, StringComparison.Ordinal);
        var bridge = File.ReadAllText(Path.Combine(root, "src", "StardewAI.TransparentBridge", "Adapters", "CurrentLocationReadAdapter.WildTreeChop.cs"));
        Assert.Contains("data.SeedItemId != expected.SeedItemId", bridge, StringComparison.Ordinal);
        Assert.Contains("lumberjack_profession", bridge, StringComparison.Ordinal);
        Assert.Contains("Game1.IsMultiplayer ? 4 : 5 + deterministicExtra", bridge, StringComparison.Ordinal);
        Assert.Contains("row.MaxStack >= row.MinStack", bridge, StringComparison.Ordinal);
        Assert.Contains("row.QualityModifiers is null", bridge, StringComparison.Ordinal);
        Assert.Contains("axe.GetType() == typeof(Axe)", terrain, StringComparison.Ordinal);
        Assert.Contains("OrderBy(row => row.Key, StringComparer.Ordinal)", verification, StringComparison.Ordinal);
        Assert.Contains("row.Value.ToString(CultureInfo.InvariantCulture)", verification, StringComparison.Ordinal);
        Assert.Contains("var targetWalkable = IsTileWalkable(active.Location, target)", pickup, StringComparison.Ordinal);
        Assert.Contains("if (Game1.player.TilePoint == target)", pickup, StringComparison.Ordinal);
        Assert.Contains("var path = targetWalkable", pickup, StringComparison.Ordinal);
        Assert.Contains("StartMoving(DirectionTo(Game1.player.TilePoint, target))", pickup, StringComparison.Ordinal);
        Assert.Matches(
            "var path = targetWalkable[\\s\\S]+?avoidSoftObstacles: true,\\s+allowRemovableObstacles: false\\)",
            pickup);
        Assert.DoesNotContain("if (ManhattanDistance(Game1.player.TilePoint, target) <= 1)", pickup, StringComparison.Ordinal);
        Assert.Contains("STARDEWAI_TRAINING_MODE", nativeEvidenceIsolation, StringComparison.Ordinal);
        Assert.Contains("if (!trainingMode && !explicitlyRequired)", nativeEvidenceIsolation, StringComparison.Ordinal);
        Assert.Contains("Name = \"STARDEWAI_DISABLE_EXTERNAL_GOD_TOOL\", Value = \"1\"", trainingLauncher, StringComparison.Ordinal);
        Assert.Contains("profile is \"clearance\"", bridgeEntry, StringComparison.Ordinal);
        Assert.Contains("\"current_location\"", bridgeEntry, StringComparison.Ordinal);
        var fixture = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.ClearObstacleFixture.cs"));
        Assert.Contains("\"pine_professions\" => \"3\"", fixture, StringComparison.Ordinal);
        Assert.Contains("Game1.player.professions.Add(14)", fixture, StringComparison.Ordinal);
        Assert.Contains("fixture_wild_tree_chop_profile_unknown", fixture, StringComparison.Ordinal);
        Assert.Contains("STARDEWAI_DISABLE_EXTERNAL_GOD_TOOL", smoke, StringComparison.Ordinal);
        Assert.Contains("[string] $SnapshotProfile = \"clearance\"", smoke, StringComparison.Ordinal);
        Assert.Contains("profile=$SnapshotProfile&fresh=true", smoke, StringComparison.Ordinal);
        Assert.Contains("STARDEWAI_TRAINING_OUTPUT_DIR", smoke, StringComparison.Ordinal);
        Assert.DoesNotContain("snapshot?profile=full", smoke, StringComparison.Ordinal);
    }

    private const string Clear = "executor.clear_obstacle";
    private const string SkillGoal = "goal.skills.raise_skill_levels";

    private static JsonNode ClearanceTree(double energy, int level, int hits, double perHit, bool stump = false)
    {
        var root = JsonNode.Parse(StateJson(stump ? "blocked_tree_is_stump" : "ready", false, false))!;
        var player = root["player"]!;
        player["energy"]!["value"] = energy;
        var axe = new[] { "(T)Axe", "(T)CopperAxe", "(T)SteelAxe", "(T)GoldAxe", "(T)IridiumAxe" }[level];
        player["inventory"]!["value"] = JsonSerializer.SerializeToNode(new[]
        {
            new { slot_index = 2, runtime_type = "StardewValley.Tools.Axe", qualified_item_id = axe, stack = 1 }
        });
        var row = root["current_location"]!["terrain_features"]!["value"]![0]!;
        row["tree_clear_executor_status"] = "ready";
        row["best_axe_upgrade_level"] = level;
        row["tree_chop_axe_upgrade_level"] = level;
        row["tree_chop_axe_qualified_item_id"] = axe;
        row["tree_chop_axe_is_efficient"] = perHit == 0;
        row["stump"] = stump;
        row["health"] = stump ? 5 : 10;
        row["expected_axe_hits_to_clear"] = hits;
        row["tree_chop_expected_tool_swings"] = hits;
        row["tree_chop_energy_per_swing"] = perHit;
        row["tree_chop_energy_cost"] = hits * perHit;
        return root;
    }

    private static SmallModelPlanEnvelope ClearPlan(SnapshotEnvelope s, int budget, string option = Clear)
    {
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], false);
        var ranked = new EventCandidateRanker().Rank(new(), available, SkillGoal);
        return new DailyPlanCompiler().Compile(ranked, s.StateHash, SkillGoal, energyBudget: budget);
    }

    [Theory]
    [InlineData(0, 15, 2, 12, 30, false)]
    [InlineData(0, 15, 2, 30, 30, true)]
    [InlineData(1, 12, 2, 12.75, 24, false)]
    [InlineData(2, 9, 1.6, 14.9, 15, false)]
    [InlineData(2, 9, 1.6, 15.1, 15, true)]
    [InlineData(3, 6, 1.2, 8.5, 8, true)]
    [InlineData(4, 3, 2, 8, 6, true)]
    [InlineData(4, 3, 2, 5.9, 6, false)]
    [InlineData(4, 3, 0, 0.5, 0, true)]
    [InlineData(4, 3, 0, 3, 0, true)]
    public void BothTreeEntrancesChargeTheProjectedAxe(int level, int hits, double perHit, double energy,
        int cost, bool allowed)
    {
        var s = Snapshot(ClearanceTree(energy, level, hits, perHit).ToJsonString());
        foreach (var option in new[] { Clear, OptionId })
        {
            var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], false);
            var row = Assert.Single(Assert.Single(available.Options).EventCandidates);
            Assert.Equal(cost, row.EnergyCost);
            Assert.Equal(allowed, row.Available);
            var plan = ClearPlan(s, (int)Math.Floor(energy), option);
            if (!allowed)
            {
                Assert.DoesNotContain(plan.Steps, step => step.Kind == "clear_obstacle");
                continue;
            }
            var queue = new ActionQueueCompiler().Compile(plan, s);
            var clear = Assert.Single(queue.Items.Where(i => i.OptionId == Clear));
            Assert.Equal("pending", queue.Status);
            Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, clear, new(), s.StateHash, s).Ready);
            var p = clear.NormalizedCommand.Parameters;
            Assert.Contains(p, x => x.Name == "tool_slot_index" && x.Value == "2");
            Assert.Contains(p, x => x.Name == "required_tool_kind" && x.Value == "axe");
            Assert.Contains(p, x => x.Name == "budget.candidate_energy_cost" && x.Value == cost.ToString());
            Assert.Contains(p, x => x.Name == "max_tool_swings" && x.Value == hits.ToString());
            Assert.Equal(option == OptionId, p.Any(x => x.Name == "clear_completion_mode" && x.Value == "wild_tree_removed"));
        }
    }

    [Fact]
    public void ClearingAStumpNeedsOnlyTheRemainingHitsAndDoesNotPromiseAcquisition()
    {
        var s = Snapshot(ClearanceTree(6, 2, 3, 2, stump: true).ToJsonString());
        Assert.Empty(ClearPlan(s, 6, OptionId).Steps);
        Assert.Empty(ClearPlan(s, 5).Steps);
        var step = Assert.Single(ClearPlan(s, 6).Steps.Where(step => step.Kind == "clear_obstacle"));
        Assert.DoesNotContain(step.Parameters, p => p.Name == "tree_chop_guaranteed_minimum_outputs_json");
        Assert.Equal("pending", new ActionQueueCompiler().Compile(ClearPlan(s, 6), s).Status);
    }

    [Fact]
    public void ClearingUsesTheQuotedAxeEvenWhenAnotherComesFirstAndRejectsStalePrices()
    {
        var root = ClearanceTree(40, 4, 3, 2);
        var tools = root["player"]!["inventory"]!["value"]!.AsArray();
        tools.Insert(0, JsonSerializer.SerializeToNode(new
            { slot_index = 0, runtime_type = "StardewValley.Tools.Axe", qualified_item_id = "(T)Axe", stack = 1 }));
        var s = Snapshot(root.ToJsonString());
        var plan = ClearPlan(s, 6);
        var step = Assert.Single(plan.Steps.Where(step => step.Kind == "clear_obstacle"));
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, s).Status);
        var slot = Assert.Single(step.Parameters.Where(p => p.Name == "tool_slot_index"));
        Assert.Equal("2", slot.Value);
        slot.Value = "0";
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, s).Status);
        slot.Value = "2";
        step.Parameters.Single(p => p.Name == "budget.candidate_energy_cost").Value = "10";
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, s).Status);
    }

    [Fact]
    public void ExplicitDailyBudgetPaysForEachTreeOnce()
    {
        var root = ClearanceTree(80, 0, 15, 2);
        var rows = root["current_location"]!["terrain_features"]!["value"]!.AsArray();
        var other = rows[0]!.DeepClone();
        other["tile_y"] = 13;
        rows.Add(other);
        var s = Snapshot(root.ToJsonString());
        Assert.Empty(ClearPlan(s, 29).Steps);
        Assert.Single(ClearPlan(s, 59).Steps.Where(x => x.Kind == "clear_obstacle"));
        var plan = ClearPlan(s, 60);
        Assert.Equal(2, plan.Steps.Count(x => x.Kind == "clear_obstacle"));
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, s).Status);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("swings")]
    [InlineData("cost")]
    [InlineData("wrong_tool")]
    [InlineData("wrong_level")]
    [InlineData("no_stamina")]
    public void UnknownOrConflictingTreeClearanceIsNotACheapAction(string drift)
    {
        var root = ClearanceTree(80, 0, 15, 2);
        var row = root["current_location"]!["terrain_features"]!["value"]![0]!;
        switch (drift)
        {
            case "missing": row.AsObject().Remove("tree_chop_energy_cost"); break;
            case "swings": row["tree_chop_expected_tool_swings"] = 10; break;
            case "cost": row["tree_chop_energy_cost"] = 0; break;
            case "wrong_tool": root["player"]!["inventory"]!["value"]![0]!["runtime_type"] = "StardewValley.Tools.Pickaxe"; break;
            case "wrong_level": row["best_axe_upgrade_level"] = 4; break;
            case "no_stamina":
                root["player"]!["energy"]!["value"] = 0;
                row["tree_chop_axe_is_efficient"] = true;
                row["tree_chop_energy_per_swing"] = 0;
                row["tree_chop_energy_cost"] = 0;
                break;
        }
        Assert.Empty(ClearPlan(Snapshot(root.ToJsonString()), 80).Steps);
    }

    [Fact]
    public void ImplicitRouteRepairUsesTheSameBoundAxeAndEnergy()
    {
        var root = ClearanceTree(6.1, 4, 3, 2);
        root["player"]!["inventory"]!["value"]!.AsArray().Insert(0, JsonSerializer.SerializeToNode(new
            { slot_index = 0, runtime_type = "StardewValley.Tools.Axe", qualified_item_id = "(T)Axe", stack = 1 }));
        root["current_location"]!["map"]!["value"] = JsonSerializer.SerializeToNode(new { id = "Farm", width = 15, height = 11 });
        root["locations"]!["collision_grid"]!["value"] = JsonSerializer.SerializeToNode(new
        {
            location_id = "Farm", width = 15, height = 11,
            notable_tiles = Enumerable.Range(0, 11).Select(y => new { tile_x = 12, tile_y = y, collision_blocked = true })
        });
        var s = Snapshot(root.ToJsonString());
        var plan = new SmallModelPlanEnvelope
        {
            StateHash = s.StateHash, GoalId = SkillGoal, SourceModel = "clearance.test", ExecutionMode = "training_singleplayer",
            Actor = new() { ActorId = "training_farmer.main", ActorType = "training_farmer", ControlSurface = "training_sandbox" },
            Steps = [new() { StepId = "move", Kind = "move_to_tile", TargetLocation = "Farm",
                TargetTileX = 14, TargetTileY = 10, EstimatedMinutes = 12 }]
        };
        var queue = new ActionQueueCompiler().Compile(plan, s);
        Assert.Equal("pending", queue.Status);
        var clear = Assert.Single(queue.Items.Where(i => i.OptionId == Clear));
        Assert.Contains(clear.NormalizedCommand.Parameters, p => p.Name == "tool_slot_index" && p.Value == "2");
        Assert.Contains(clear.NormalizedCommand.Parameters, p => p.Name == "route_repair_energy_cost" && p.Value == "6");
    }

    [Fact]
    public void FreshFrameRejectsOldTreePriceAndEnergyShortfallBeforeDispatch()
    {
        var root = ClearanceTree(40, 0, 15, 2);
        var s = Snapshot(root.ToJsonString());
        var plan = ClearPlan(s, 40);
        var step = Assert.Single(plan.Steps.Where(x => x.Kind == "clear_obstacle"));
        var price = step.Parameters.Single(p => p.Name == "budget.candidate_energy_cost");
        price.Value = "10";
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, s).Status);
        price.Value = "30";
        root["player"]!["energy"]!["value"] = 29.9;
        var fresh = Snapshot(root.ToJsonString());
        plan.StateHash = fresh.StateHash;
        var queue = new ActionQueueCompiler().Compile(plan, fresh);
        Assert.Contains("insufficient_energy_for_clear_obstacle", queue.Items.SelectMany(i => i.BlockingReasons));
        Assert.Equal("blocked", queue.Status);
    }

    [Theory]
    [InlineData(Clear)]
    [InlineData(OptionId)]
    public void AFreeSwingStillRequiresPositiveLiveStamina(string option)
    {
        var root = ClearanceTree(3, 4, 3, 0);
        var charged = Snapshot(root.ToJsonString());
        var freePlan = ClearPlan(charged, 0, option);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(freePlan, charged).Status);

        root["player"]!["energy"]!["value"] = 0;
        var exhausted = Snapshot(root.ToJsonString());
        freePlan.StateHash = exhausted.StateHash;
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(freePlan, exhausted).Status);
        Assert.Empty(ClearPlan(exhausted, 0, option).Steps);
    }

    private static string StateJson(
        string status,
        bool hasSeed,
        bool hasMoss,
        int minimumWood = 17,
        long treesChoppedAfter = 26) => $$$"""
    {
      "player": {
        "location_id":{"value":"Farm","status":"available"}, "tile_x":{"value":10,"status":"available"}, "tile_y":{"value":10,"status":"available"},
        "energy":{"value":270,"status":"available"}, "inventory":{"value":[],"status":"available"},
        "inventory_capacity":{"value":{"has_empty_slot":true,"empty_slots":12},"status":"available"},
        "skills_detail":{"value":{"foraging":{"level":4,"experience":620}},"status":"available"}
      },
      "time":{"time":{"value":900,"status":"available"}},
      "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}},
      "current_location":{"map":{"value":{"id":"Farm"},"status":"available"},"debris":{"value":[],"status":"available"},"objects":{"value":[],"status":"available"},"terrain_features":{"value":[{
        "tile_x":12,"tile_y":10,"type":"StardewValley.TerrainFeatures.Tree","runtime_type":"StardewValley.TerrainFeatures.Tree","tree_type":"1",
        "growth_stage":5,"health":10,"stump":false,"tapped":false,"falling":false,"has_moss":{{{hasMoss.ToString().ToLowerInvariant()}}},"has_seed":{{{hasSeed.ToString().ToLowerInvariant()}}},"max_shake":0,
        "tree_chop_acquisition_status":"{{{status}}}","tree_chop_data_contract_status":"exact_locked_base_1.6.15_chop","tree_chop_protection_status":"unprotected",
        "tree_chop_completion_mode":"wild_tree_removed","tree_chop_tool_slot_index":2,"tree_chop_required_tool_kind":"axe","tree_chop_expected_tool_swings":6,"tree_chop_energy_cost":7.2,
        "tree_chop_guaranteed_minimum_outputs":[{"qualifiedItemId":"(O)388","quality":0,"quantityMin":{{{minimumWood}}}},{"qualifiedItemId":"(O)92","quality":0,"quantityMin":6}],
        "tree_chop_optional_output_domain":[{"kind":"exact","qualified_item_id":"(O)388","quality":0,"quantity_max":null,"branch":"quantity_above_guaranteed"}],
        "tree_chop_authoritative_route_sources":[{"route_kind":"native_wild_tree_chop_drop","source_id":"wild_tree:1:0","qualified_item_id":"(O)92"}],
        "tree_chop_output_distribution_status":"complete_stochastic_native_branch_domain_no_rng_consumed","tree_chop_projection_status":"exact_live_tree_and_locked_wild_tree_chop_domain",
        "tree_chop_foraging_experience_before":620,"tree_chop_foraging_experience_delta":16,"tree_chop_foraging_experience_after":636,
        "tree_chop_trees_chopped_before":25,"tree_chop_trees_chopped_delta":1,"tree_chop_trees_chopped_after":{{{treesChoppedAfter}}},
        "tree_chop_expected_tree_present_after":false,
        "tree_chop_native_contract":"Axe native tool lifecycle -> Tree.performToolAction -> Tree.performTreeFall(trunk,stump) -> Tree.tickUpdate falling settlement; locked Data/WildTrees DropWoodOnChop, DropHardwoodOnLumberChop, ChopItems, SeedItemId, and SeedOnChopChance; complete stochastic output domain; no direct tree, RNG, debris, inventory, stats, or skill mutation"
      }],"status":"available"}},
      "locations":{"collision_grid":{"value":{"location_id":"Farm","width":100,"height":100,"notable_tiles":[]},"status":"available"},"route_action_branch_coverage":{"value":{"rows":[]},"status":"available"}}
    }
    """;

    private static SnapshotEnvelope Snapshot(string json)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-09-09T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SmallModelActionEnvelope DeferredPickupRequest(
        string stateHash) => new()
        {
            ModelOutputId = "wild-tree-deferred-pickup-test",
            StateHash = stateHash,
            GoalId = "test",
            ExecutionMode = "training_singleplayer",
            Actor = new ActionActorRef
            {
                ActorId = "training_farmer.main",
                ActorType = "training_farmer",
                ControlSurface = "training_sandbox"
            },
            Actions = new[]
            {
                new SmallModelAction
                {
                    ActionId = "pickup-sap-after-tree",
                    OptionId = "executor.pickup_debris",
                    Parameters = new[]
                    {
                        Parameter("target_location", "Farm"),
                        Parameter("target_tile_x", "12"),
                        Parameter("target_tile_y", "10"),
                        Parameter("qualified_item_id", "(O)92"),
                        Parameter("item_quality", "0"),
                        Parameter("inventory_item_total_before", "0"),
                        Parameter(
                            "deferred_pickup_source_kind",
                            "native_wild_tree_chop_drop"),
                        Parameter(
                            "deferred_pickup_debris_item_total_before",
                            "0"),
                        Parameter(
                            "deferred_pickup_guaranteed_minimum_quantity",
                            "6"),
                        Parameter("acquisition_required_amount", "1"),
                        Parameter(
                            "tree_chop_guaranteed_minimum_outputs_json",
                            "[{\"qualifiedItemId\":\"(O)388\",\"quality\":0,\"quantityMin\":17},{\"qualifiedItemId\":\"(O)92\",\"quality\":0,\"quantityMin\":6}]"),
                        Parameter(
                            "acquisition_route_kind",
                            "native_wild_tree_chop_drop"),
                        Parameter("acquisition_source_id", "wild_tree:1:0")
                    }
                }
            }
        };

    private static SmallModelActionParameter Parameter(
        string name,
        string value) => new()
        {
            Name = name,
            Value = value
        };

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
