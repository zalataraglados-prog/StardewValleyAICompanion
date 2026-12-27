using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class MarriageHouseMainlineTests
{
    [Theory]
    [InlineData(0, 450)]
    [InlineData(1, 100)]
    public void FarmhouseUpgradeBindsNativeStacksEvenBeforeAnyReservation(int level, int cost)
    {
        var s = Supply(level, 3, cost, [5, 2]);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["housing.advance_farmhouse"], false);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, s);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        const string key = "farmhouse_upgrade_material_stacks_json";
        var order = Assert.Single(item.NormalizedCommand.Parameters, p => p.Name == key);
        Assert.Equal(JsonSerializer.Serialize(new[] { new { slot_index = 5, stack = cost },
            new { slot_index = 2, stack = 3 } }), order.Value);

        var held = new MaterialReservationLedgerService().Upsert(null, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held", SourceDecisionId = "other",
            GoalId = "other", Purpose = "trade", NodeId = "player:123", SlotIndex = 2,
            QualifiedItemId = level == 0 ? "(O)388" : "(O)709", Quantity = 2
        }, s.RealTimestamp);
        Assert.True(held.Accepted);
        var service = new ActionQueueDispatchReadinessService();
        Assert.True(service.Evaluate(queue, item, held.Ledger!, s.StateHash, s).Ready);
        var step = Assert.Single(plan.Steps);
        var binding = Assert.Single(step.Parameters, p => p.Name == key);
        binding.Value = JsonSerializer.Serialize(new[] { new { slot_index = 2, stack = 3 },
            new { slot_index = 5, stack = cost } });
        order.Value = binding.Value;
        Assert.False(service.Evaluate(queue, item, held.Ledger!, s.StateHash, s).Ready);
        Assert.Equal("blocked", compiler.Compile(plan, s, held.Ledger).Status);
        step.Parameters = step.Parameters.Where(p => p.Name != key).ToArray();
        Assert.Equal("blocked", compiler.Compile(plan, s).Status);
    }

    [Fact]
    public void FarmhouseUpgradeHasOnlyCandidateDailyPlanCompilationPath()
    {
        Assert.True(DailyPlanCompiler.HasOptionCompiler("housing.advance_farmhouse"));
        Assert.False(ActionQueueCompiler.HasStepCompiler("housing.advance_farmhouse"));
        Assert.True(ActionQueueCompiler.HasStepCompiler("executor.purchase_farmhouse_upgrade"));
    }

    [Theory]
    [InlineData(0, 1, 10000, "(O)388", 450, 20000, 500)]
    [InlineData(1, 2, 65000, "(O)709", 100, 80000, 125)]
    public void ExactFarmhouseUpgradeFlowsThroughCandidatePlanAndActionQueue(
        int levelBefore,
        int levelAfter,
        int price,
        string itemId,
        int requiredCount,
        int money,
        int inventoryCount)
    {
        var snapshot = Snapshot(levelBefore, levelAfter, price, itemId, requiredCount, money, inventoryCount, "ready", -1);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "housing.advance_farmhouse" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates.Where(row => row.Available));

        Assert.Equal("purchase_farmhouse_upgrade", candidate.Kind);
        AssertParameter(candidate.Parameters, "expected_house_upgrade_level_before", levelBefore.ToString());
        AssertParameter(candidate.Parameters, "expected_house_upgrade_level_after_construction", levelAfter.ToString());
        AssertParameter(candidate.Parameters, "price", price.ToString());
        AssertParameter(candidate.Parameters, "required_stack", requiredCount.ToString());

        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability), snapshot.StateHash);
        Assert.Equal("purchase_farmhouse_upgrade", Assert.Single(plan.Steps).Kind);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);

        Assert.Empty(item.BlockingReasons);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.purchase_farmhouse_upgrade", item.OptionId);
        Assert.Equal("purchase_farmhouse_upgrade", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void ConstructionInProgressIsExcludedUpstream()
    {
        var snapshot = Snapshot(1, 2, 65000, "(O)709", 100, 80000, 125, "farmhouse_upgrade_already_in_progress", 2);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "housing.advance_farmhouse" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains("farmhouse_upgrade_already_in_progress", candidate.BlockReasons);
    }

    [Fact]
    public void CompilerRejectsFarmhouseUpgradeWhenMoneyProjectionDrifts()
    {
        var original = Snapshot(0, 1, 10000, "(O)388", 450, 20000, 500, "ready", -1);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(original, new[] { "housing.advance_farmhouse" }, true);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability), original.StateHash);
        var drifted = Snapshot(0, 1, 10000, "(O)388", 450, 19999, 500, "ready", -1);
        plan.StateHash = drifted.StateHash;

        var queue = new ActionQueueCompiler().Compile(plan, drifted);

        Assert.Equal("blocked", queue.Status);
        Assert.Contains("farmhouse_upgrade_projection_drifted", Assert.Single(queue.Items).BlockingReasons);
    }

    [Fact]
    public void CandidateRejectsNonNativeUpgradeTuple()
    {
        var snapshot = Snapshot(0, 1, 9000, "(O)388", 450, 20000, 500, "ready", -1);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "housing.advance_farmhouse" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains("farmhouse_upgrade_native_tuple_invalid", candidate.BlockReasons);
    }

    [Fact]
    public void LevelThreeExpansionIsNotAGrandpaHouseAxisCandidate()
    {
        var snapshot = Snapshot(2, 3, 100000, "", 0, 150000, 0, "ready", -1);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "housing.advance_farmhouse" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates.Where(row => row.Available));

        Assert.Equal("purchase_farmhouse_expansion", candidate.Kind);
        Assert.NotEqual("purchase_farmhouse_upgrade", candidate.Kind);
        Assert.Equal("transparent_native_farmhouse_upgrade_indirect_infrastructure", candidate.AvailabilityClass);
        AssertParameter(candidate.Parameters, "direct_grandpa_score_delta_after_construction", "0");
        AssertParameter(candidate.Parameters, "unlocks_cellar", "true");
        AssertParameter(candidate.Parameters, "unlocks_cask_recipe", "true");
        AssertParameter(candidate.Parameters, "adds_indoor_machine_placement_location", "true");
        AssertParameter(candidate.Parameters, "machine_capacity_projection_status", "cellar_static_map_capacity_available");
        AssertParameter(candidate.Parameters, "projected_cellar_static_placeable_tiles", "250");
        AssertParameter(candidate.Parameters, "projected_cellar_existing_machine_count", "33");
        AssertParameter(candidate.Parameters, "projected_cellar_machine_counts_by_qualified_id_json", "{\"(BC)163\":33}");
        AssertParameter(candidate.Parameters, "machine_fleet_projection_status", "complete_empty_machine_fleet");
        AssertParameter(candidate.Parameters, "machine_infrastructure_demand_semantics", "live_backlog_live_crop_and_versioned_committed_crop_wave_latest_build_window");

        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability), snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("executor.purchase_farmhouse_upgrade", Assert.Single(queue.Items).OptionId);
        Assert.Equal("pending", queue.Status);
    }

    [Fact]
    public void LevelThreeExpansionCarriesCompleteFleetAndRouteEvidenceWithoutInventingRemoteInputDemand()
    {
        const string machines = """
        [
          {"location_id":"Farm","minutes_until_ready":100,"ready_for_harvest":false,"machine_has_input":true,"machine_row_count_total":3,"machine_row_snapshot_status":"complete_no_row_truncation","machine_input_probe_eligible_count":0,"loadable_input_probe_status":"not_applicable_machine_not_idle","loadable_inputs":[]},
          {"location_id":"FarmHouse","minutes_until_ready":0,"ready_for_harvest":true,"machine_has_input":true,"machine_row_count_total":3,"machine_row_snapshot_status":"complete_no_row_truncation","machine_input_probe_eligible_count":0,"loadable_input_probe_status":"not_applicable_machine_not_idle","loadable_inputs":[]},
          {"location_id":"Cellar","minutes_until_ready":0,"ready_for_harvest":false,"machine_has_input":true,"machine_row_count_total":3,"machine_row_snapshot_status":"complete_no_row_truncation","machine_input_probe_eligible_count":0,"loadable_input_probe_status":"blocked_machine_location_not_current_requires_route_and_fresh_snapshot","loadable_inputs":[]}
        ]
        """;
        const string routeGraph = """
        {"edges":[
          {"from_location":"ScienceHouse","target_location":"Farm","resolved":true},
          {"from_location":"Farm","target_location":"FarmHouse","resolved":true},
          {"from_location":"FarmHouse","target_location":"Cellar","resolved":true}
        ]}
        """;
        const string machineCrafting = """
        {
          "projection_status":"complete_known_machine_recipe_projection",
          "unclassified_known_recipe_count":0,
          "rows":[{
            "output_is_cask":true,
            "output_qualified_item_id":"(BC)163",
            "output_count_per_craft":1,
            "craftable_count_from_player_inventory":12,
            "craftable_count_status":"exact_native_match_and_reverse_slot_consumption",
            "craft_candidate_status":"ready_for_native_personal_crafting_menu",
            "placement_location_rule":"Cellar_or_location_map_property_CanCaskHere"
          }]
        }
        """;
        var snapshot = Snapshot(2, 3, 100000, "", 0, 150000, 0, "ready", -1, machines, routeGraph, machineCrafting);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "housing.advance_farmhouse" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates.Where(row => row.Available));

        AssertParameter(candidate.Parameters, "machine_fleet_projection_status", "complete_machine_rows");
        AssertParameter(candidate.Parameters, "machine_fleet_total_count", "3");
        AssertParameter(candidate.Parameters, "machine_fleet_processing_count", "1");
        AssertParameter(candidate.Parameters, "machine_fleet_ready_output_count", "1");
        AssertParameter(candidate.Parameters, "machine_fleet_idle_manual_input_count", "1");
        AssertParameter(candidate.Parameters, "machine_fleet_actionable_service_count", "2");
        AssertParameter(candidate.Parameters, "machine_input_probe_status", "blocked_remote_idle_manual_inputs_require_route_and_fresh_snapshot");
        AssertParameter(candidate.Parameters, "machine_input_probe_loadable_alternative_count", "0");
        AssertParameter(candidate.Parameters, "machine_service_route_cost_status", "resolved_route_graph_hop_lower_bound");
        AssertParameter(candidate.Parameters, "machine_service_route_hop_lower_bound_total", "6");
        AssertParameter(candidate.Parameters, "machine_crafting_projection_status", "complete_known_machine_recipe_projection");
        AssertParameter(candidate.Parameters, "machine_crafting_cask_recipe_known", "true");
        AssertParameter(candidate.Parameters, "machine_crafting_cask_count_from_current_inventory", "12");
        AssertParameter(candidate.Parameters, "machine_crafting_cask_output_qualified_item_id", "(BC)163");

        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability), snapshot.StateHash);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snapshot).Status);
    }

    [Fact]
    public void TransparencyAndRuntimeUseNativeCarpenterLifecycleWithoutDirectProgressWrites()
    {
        var adapter = File.ReadAllText(FindRepositoryFile("src", "StardewAI.TransparentBridge", "Adapters", "ProgressReadAdapter.MarriageHouse.cs"));
        var machineCrafting = File.ReadAllText(FindRepositoryFile("src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.MachineCrafting.cs"));
        var runtime = File.ReadAllText(FindRepositoryFile("tools", "StardewAI.RuntimeTestHarness", "ModEntry.MarriageHouse.cs"));

        Assert.Contains("Upgrade(\"farmhouse_level_1\", 0, 1, 10000, \"(O)388\", 450)", adapter, StringComparison.Ordinal);
        Assert.Contains("Upgrade(\"farmhouse_level_2\", 1, 2, 65000, \"(O)709\", 100)", adapter, StringComparison.Ordinal);
        Assert.Contains("ConstructionDays = 3", adapter, StringComparison.Ordinal);
        Assert.Contains("UnlocksCellar", adapter, StringComparison.Ordinal);
        Assert.Contains("UnlocksCaskRecipe", adapter, StringComparison.Ordinal);
        Assert.Contains("CraftingRecipe.ItemMatchesForCrafting", machineCrafting, StringComparison.Ordinal);
        Assert.Contains("for (var slot = inventory.Count - 1;", machineCrafting, StringComparison.Ordinal);
        Assert.DoesNotContain("consumeIngredients(", machineCrafting, StringComparison.Ordinal);
        Assert.Contains("active.House.checkAction", runtime, StringComparison.Ordinal);
        Assert.Contains("active.House.answerDialogue(response)", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.player.Money -=", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("Items.ReduceId", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("daysUntilHouseUpgrade.Value = 3", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("HouseUpgradeLevel = request", runtime, StringComparison.Ordinal);
    }

    [Fact]
    public void ContractKeepsImmediateConstructionAndEventualGrandpaStateSeparate()
    {
        var row = new MarriageHouseProgressRef
        {
            MarriedOrRoommate = false,
            Engaged = true,
            FarmhouseUpgradeLevel = 1,
            DaysUntilFarmhouseUpgrade = 3,
            GrandpaFactorSatisfied = false,
            CellarUnlocked = false,
            CellarInfrastructure = new CellarInfrastructureProgressRef
            {
                ProjectionStatus = "cellar_static_map_capacity_available",
                LocationId = "Cellar",
                MapWidth = 20,
                MapHeight = 20,
                StaticPlaceableTileCount = 250,
                OccupiedObjectCount = 33,
                MachineCount = 33
            },
            HouseUpgrade = new FarmhouseUpgradeProgressRef
            {
                LevelBefore = 1,
                LevelAfter = 2,
                ConstructionDays = 3,
                MeetsGrandpaHouseLevelAfterConstruction = true,
                GrandpaFactorSatisfiedAfterConstruction = false,
                DirectGrandpaScoreDeltaAfterConstruction = 0
            }
        };
        var json = JsonSerializer.Serialize(row, JsonOptions);

        Assert.Contains("\"engaged\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"days_until_farmhouse_upgrade\":3", json, StringComparison.Ordinal);
        Assert.Contains("\"level_after\":2", json, StringComparison.Ordinal);
        Assert.Contains("\"grandpa_factor_satisfied\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"meets_grandpa_house_level_after_construction\":true", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 450, 0, 1, null, false)]
    [InlineData(0, 460, 0, 11, null, false)]
    [InlineData(0, 460, 0, 10, null, true)]
    [InlineData(0, 450, 0, 450, null, false)]
    [InlineData(1, 100, 0, 1, null, false)]
    [InlineData(1, 110, 0, 11, null, false)]
    [InlineData(1, 110, 0, 10, null, true)]
    [InlineData(1, 100, 0, 100, null, false)]
    [InlineData(0, 10, 450, 10, "2,5", false)]
    [InlineData(0, 10, 450, 10, "5,2", true)]
    [InlineData(0, 10, 450, 10, null, false)]
    [InlineData(1, 50, 60, 10, "5,2", true)]
    [InlineData(1, 50, 60, 10, "2,5", false)]
    [InlineData(1, 50, 60, 10, "5,5", false)]
    [InlineData(1, 100, 0, 0, null, true)]
    [InlineData(2, 0, 0, 0, null, true)]
    public void HouseMaterialsRespectNativeReductionOrderThroughDispatch(
        int level, int first, int second, int held, string? order, bool allowed)
    {
        var s = Supply(level, first, second, order?.Split(',').Select(int.Parse).ToArray());
        var reserved = new MaterialReservationLedgerService().Upsert(null, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held", SourceDecisionId = "other",
            GoalId = "other", Purpose = "trade", NodeId = "player:123", SlotIndex = held == 0 ? 8 : 2,
            QualifiedItemId = held == 0 ? "(O)390" : level == 0 ? "(O)388" : "(O)709", Quantity = Math.Max(held, 1)
        }, s.RealTimestamp);
        Assert.True(reserved.Accepted, string.Join(",", reserved.Errors));
        var ledger = reserved.Ledger!;
        var compiler = new ActionQueueCompiler();
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var free = evaluator.Evaluate(s, ["housing.advance_farmhouse"], false);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), free), s.StateHash);
        var old = compiler.Compile(plan, s);
        Assert.Equal("pending", old.Status);
        var guarded = new ActionQueueDispatchReadinessService().Evaluate(old, Assert.Single(old.Items), ledger, s.StateHash, s);
        Assert.Equal(allowed, guarded.Ready);
        Assert.Equal(allowed, compiler.Compile(plan, s, ledger).Status == "pending");
        foreach (var ids in new[] { new[] { "housing.advance_farmhouse" },
            GrandpaDirectionCatalog.Entries.Single(d => d.DirectionId == "marriage_and_house_upgrade").PermittedOptionIds })
        {
            var current = evaluator.Evaluate(s, ids, false, ledger);
            var candidate = Assert.Single(current.Options.Single(o => o.OptionId == "housing.advance_farmhouse").EventCandidates);
            Assert.Equal(allowed, candidate.Available);
        }
    }

    private static void AssertParameter(StardewAI.Contracts.Execution.SmallModelActionParameter[] parameters, string name, string value) =>
        Assert.Contains(parameters, parameter => parameter.Name == name && parameter.Value == value);

    private static string FindRepositoryFile(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException("Repository file not found.", Path.Combine(parts));
    }
}
