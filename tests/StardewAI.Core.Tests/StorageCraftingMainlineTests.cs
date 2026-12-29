using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class StorageCraftingMainlineTests
{
    [Fact]
    public void TeacherOnlyOffersOrdinaryCraftThroughTheDefaultPlanAndRechecksAfterwards()
    {
        var snapshot = Snapshot();
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage", Revision = 2 };
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var ordinary = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, [], ledger);
        Assert.DoesNotContain(ordinary.Options, o => o.OptionId == "farm.process_machines");
        var scoped = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, ["inventory.transfer_item"], ledger,
            prepareStorage: true);
        Assert.Equal("inventory.transfer_item", Assert.Single(scoped.Options).OptionId);
        var availability = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, [], ledger, prepareStorage: true);
        var storage = Assert.Single(availability.Options.Where(o => o.OptionId == "farm.process_machines"));
        Assert.True(storage.Available, string.Join(";", storage.BlockingReasons));
        Assert.Equal("craft_storage_item", Assert.Single(storage.EventCandidates).Kind);
        var ranked = new EventCandidateRanker().Rank(new(), availability, "grandpa.maximum_21");
        var full = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = snapshot.StateHash, GoalId = "grandpa.maximum_21",
            RankedEventCandidates = ranked
        }, snapshot, 900, 300, 100);
        Assert.Equal("craft_storage_item", Assert.Single(full.Steps).Kind);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(full, snapshot, ledger).Status);
        var craft = Assert.Single(ranked.Where(c => c.Kind == "craft_storage_item"));
        Assert.Contains(craft.Parameters, p => p.Name == "grandpa_storage_support");
        var alternative = JsonSerializer.Deserialize<PolicyEventCandidatePrediction>(JsonSerializer.Serialize(craft))!;
        alternative.CandidateId += ":alternate";
        var plan = new DailyPlanCompiler().CompileWithJointCalendar([craft, alternative], snapshot.StateHash, 900);
        Assert.Equal("craft_storage_item", Assert.Single(plan.Steps).Kind);
        Assert.Contains("rolling_horizon_fresh_replan_barrier", plan.CandidateAudit[1].Reasons);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot, ledger).Items);
        Assert.Equal("pending", item.Status);
        Assert.DoesNotContain(item.NormalizedCommand.Parameters, p => p.Name == "grandpa_storage_support");
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("lower_rank")]
    [InlineData("workbench")]
    [InlineData("reserved")]
    [InlineData("other_role")]
    [InlineData("wrong_output")]
    [InlineData("unavailable")]
    [InlineData("wait")]
    [InlineData("no_reserve")]
    [InlineData("stale")]
    [InlineData("other_map")]
    [InlineData("no_slots")]
    [InlineData("two_slots")]
    public void HomewardFirstChestRequiresTheRankedPersonalRecipeAndOwnReturnBudget(string scenario)
    {
        var (route, _) = DailyPlanCatchCapacityTests.ReturnTrip();
        var snapshot = Mutate(Snapshot(), root =>
        {
            root["player"]!["location_id"]!["value"] = "Farm";
            foreach (var name in new[] { "tile_x", "tile_y" })
                root["player"]![name] = route.State["player"].GetProperty(name).Deserialize<JsonNode>();
            root["locations"] = route.State["locations"].Deserialize<JsonNode>();
            root["current_location"] = route.State["current_location"].Deserialize<JsonNode>();
            root["current_location"]!["objects"]!["value"] = new JsonArray();
            root["time"] = JsonNode.Parse("""{"time":{"value":1510,"status":"available"}}""");
        });
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage", Revision = 2 };
        var available = new CandidateOptionAvailabilityEvaluator()
            .EvaluateForAutonomousRuntimePlanning(snapshot, [], ledger, prepareStorage: true);
        var row = Assert.Single(new EventCandidateRanker().Rank(new(), available, "grandpa.maximum_21")
            .Where(r => r.Kind == "craft_storage_item"));
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = snapshot.StateHash, GoalId = "grandpa.maximum_21",
            RankedEventCandidates = [row], PlanDayClose = true, CompareOptionalLocalWork = true
        }, snapshot, 1510, PlannedDayClose.AvailableMinutes(1510, [row]), 100);
        Assert.True(plan.Steps.Length > 0, string.Join(",", plan.CandidateAudit.SelectMany(a => a.Reasons)));
        var step = Assert.Single(plan.Steps);
        Assert.True(DailyPlanCompiler.HomeboundStorageCraftCandidate(row, "Farm"));
        Assert.True(DailyPlanCompiler.IsHomeboundStorageCraft(snapshot, plan, row));
        void Set(string key, string value) => row.Parameters.Single(p => p.Name == key).Value = value;
        switch (scenario)
        {
            case "lower_rank": row.Rank = 2; break;
            case "workbench": Set("crafting_source", "workbench"); break;
            case "reserved": Set("material_reservation_guard_status", "reserved"); break;
            case "other_role": Set("storage_role", "special"); break;
            case "wrong_output": Set("output_qualified_item_id", "(BC)232"); break;
            case "unavailable": row.Available = false; break;
            case "wait": row.TimelineStatus = "wait"; break;
            case "no_reserve": step.Parameters = step.Parameters.Where(p => p.Name != PlannedDayClose.ReserveParameter).ToArray(); break;
            case "stale": plan.StateHash = "earlier"; break;
            case "other_map": row.LocationId = "Town"; break;
            case "no_slots":
            case "two_slots":
                snapshot = Mutate(snapshot, root =>
                {
                    var capacity = root["player"]!["inventory_capacity"]!["value"]!;
                    capacity["empty_slots"] = scenario == "no_slots" ? 0 : 2;
                    capacity["has_empty_slot"] = scenario != "no_slots";
                });
                plan.StateHash = snapshot.StateHash;
                break;
        }
        Assert.False(DailyPlanCompiler.HomeboundStorageCraftCandidate(row, "FarmHouse"));
        Assert.Equal(scenario == "ready", DailyPlanCompiler.IsHomeboundStorageCraft(snapshot, plan, row));
    }

    [Fact]
    public void NoOrdinaryStorageFlowsThroughNativeCraftingChain()
    {
        var snapshot = Snapshot();
        var availability =
            new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    snapshot,
                    new[] { "farm.process_machines" },
                    includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(
            availability.Options[0].EventCandidates.Where(
                row => row.Kind == "craft_storage_item"));

        Assert.True(
            candidate.Available,
            string.Join(";", candidate.BlockReasons));
        Assert.Equal(
            "bootstrap_ordinary_storage",
            Parameter(
                candidate.Parameters,
                "storage_demand_class"));
        Assert.Equal(
            "(BC)130",
            candidate.QualifiedItemId);

        var ranked = new EventCandidateRanker()
            .Rank(
                new BaselineTrainingReport(),
                availability)
            .Where(row =>
                row.CandidateId == candidate.CandidateId)
            .ToArray();
        var plan = new DailyPlanCompiler().Compile(
            ranked,
            snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("craft_storage_item", step.Kind);

        var queue = new ActionQueueCompiler().Compile(
            plan,
            snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal(
            "executor.craft_storage_item",
            item.OptionId);
        Assert.Equal("pending", item.Status);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal(
            "craft_storage_item",
            Assert.Single(
                item.NormalizedCommand.Steps).StepType);
    }

    [Theory]
    [InlineData("blocked_insufficient_player_inventory_materials", "storage_recipe_materials_insufficient")]
    [InlineData("blocked_output_cannot_fit_after_material_consumption", "storage_recipe_output_cannot_fit_after_material_consumption")]
    [InlineData("unknown", "storage_recipe_not_ready")]
    public void StorageRechecksNativeOutputAfterSpaceChanges(string status, string expected)
    {
        var before = Mutate(Snapshot(), root =>
        {
            var player = root["player"]!;
            var recipe = player["storage_crafting"]!["value"]!["rows"]![0]!;
            var shortOfWood = status == "blocked_insufficient_player_inventory_materials";
            recipe["craft_candidate_status"] = status;
            recipe["has_ingredients_for_one"] = !shortOfWood;
            recipe["output_inventory_acceptance_after_material_consumption"] = false;
            recipe["craftable_count_from_player_inventory"] = shortOfWood ? 0 : 1;
            if (shortOfWood) recipe["ingredient_rows"] = new JsonArray();
            else recipe["ingredient_rows"]![0]!["available_count_before_this_ingredient"] = 54;
            player["inventory"]!["value"]![0]!["stack"] = shortOfWood ? 49 : 54;
            player["inventory_capacity"]!["value"]!["empty_slots"] = 0;
            player["inventory_capacity"]!["value"]!["has_empty_slot"] = false;
        });
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var blocked = evaluator.Evaluate(before, ["farm.process_machines"], true);
        var candidate = Assert.Single(blocked.Options[0].EventCandidates.Where(c => c.Kind == "craft_storage_item"));
        Assert.False(candidate.Available);
        Assert.Equal(expected, Assert.Single(candidate.BlockReasons));
        if (status != "blocked_output_cannot_fit_after_material_consumption") return;
        var fresh = Mutate(before, root =>
        {
            var player = root["player"]!;
            var recipe = player["storage_crafting"]!["value"]!["rows"]![0]!;
            recipe["craft_candidate_status"] = "ready_for_native_personal_crafting_menu";
            recipe["output_inventory_acceptance_after_material_consumption"] = true;
            player["inventory_capacity"]!["value"]!["empty_slots"] = 1;
            player["inventory_capacity"]!["value"]!["has_empty_slot"] = true;
        });
        Assert.True(Assert.Single(evaluator.Evaluate(fresh, ["farm.process_machines"], true)
            .Options[0].EventCandidates.Where(c => c.Kind == "craft_storage_item")).Available);
        Assert.False(candidate.Available);
    }

    [Theory]
    [InlineData(30, 24, 0, true)]
    [InlineData(30, 24, 1, false)]
    [InlineData(24, 30, 0, true)]
    [InlineData(24, 30, 1, false)]
    public void StorageUsesProjectedReverseSlotDebitsNotTotalWood(int first, int last, int reservedSlot, bool ready)
    {
        var snapshot = Mutate(Snapshot(), root =>
        {
            var player = root["player"]!;
            var inventory = player["inventory"]!["value"]!.AsArray();
            inventory[0]!["stack"] = first;
            var second = inventory[0]!.DeepClone();
            second["slot_index"] = 1;
            second["stack"] = last;
            inventory.Add(second);
            player["inventory_capacity"]!["value"]!["empty_slots"] = 0;
            player["inventory_capacity"]!["value"]!["has_empty_slot"] = false;
            var input = player["storage_crafting"]!["value"]!["rows"]![0]!["ingredient_rows"]![0]!;
            input["available_count_before_this_ingredient"] = first + last;
            input["reverse_slot_consumption_plan"] = JsonSerializer.SerializeToNode(new[]
            {
                new { slot_index = 1, qualified_item_id = "(O)388", amount = last },
                new { slot_index = 0, qualified_item_id = "(O)388", amount = 50 - last }
            });
            var graph = root["farm"]!["material_inventory_graph"]!["value"]!;
            graph["inventory_nodes"] = JsonSerializer.SerializeToNode(new[]
            {
                new { node_id = "player:123", inventory_kind = "player_inventory", owner_player_id = 123,
                    actor_use_authorized = true, supply_state = "available", slots = inventory }
            });
        });
        var ledger = new StrategyCommitmentLedger
        {
            LedgerId = "storage", PlayerId = "123", SourceStateHash = snapshot.StateHash,
            MaterialReservations = [new() { ReservationId = "other", NodeId = "player:123",
                SlotIndex = reservedSlot, QualifiedItemId = "(O)388", Quantity = 4, OwnerPlayerId = 123 }]
        };
        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["farm.process_machines"], true, ledger).Options[0];
        var craft = Assert.Single(option.EventCandidates.Where(c => c.Kind == "craft_storage_item"));
        Assert.Equal(ready, craft.Available);
        if (!ready) Assert.Contains("machine_recipe_material_reserved_for_other_goal:player:123#1", craft.BlockReasons);
        Assert.Equal(4, Assert.Single(ledger.MaterialReservations).Quantity);
    }

    [Fact]
    public void InventoryStorageSuppressesDuplicateAcquisition()
    {
        var snapshot = Mutate(
            Snapshot(),
            root =>
            {
                root["player"]!["storage_placement"]![
                    "value"]!["inventory_storage_count"] = 1;
                root["player"]!["storage_placement"]![
                    "value"]!["rows"] = JsonNode.Parse(
                    """[{"ordinary_material_storage":true}]""");
            });

        var candidate = Assert.Single(
            new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    snapshot,
                    new[] { "farm.process_machines" },
                    true)
                .Options[0].EventCandidates.Where(
                    row => row.Kind ==
                        "craft_storage_item"));

        Assert.False(candidate.Available);
        Assert.Contains(
            "storage_item_already_in_inventory_requires_placement",
            candidate.BlockReasons);
    }

    [Fact]
    public void ExistingFreeOrdinaryCapacitySuppressesAcquisition()
    {
        var snapshot = Mutate(
            Snapshot(),
            root =>
            {
                root["farm"]!["chests"]!["value"] =
                    JsonNode.Parse(StorageJson(
                        occupied: 1,
                        free: 35));
                root["farm"]!["material_inventory_graph"]![
                    "value"] = JsonNode.Parse(GraphJson(
                        occupied: 1));
            });

        var demand =
            StorageExpansionDemandProjection.Evaluate(
                snapshot);

        Assert.Equal("available", demand.Status);
        Assert.Equal(
            "ordinary_storage_capacity_available",
            demand.DemandClass);
        Assert.False(demand.AcquisitionRequired);
        var teacher = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            snapshot, [], new StrategyCommitmentLedger { LedgerId = "storage" }, prepareStorage: true);
        Assert.DoesNotContain(teacher.Options, o => o.OptionId == "farm.process_machines");
        Assert.Equal(
            35,
            demand.ImmediatelyUsableOrdinaryFreeStackSlotCount);
    }

    [Fact]
    public void CapacityExhaustionRequiresAnotherOrdinaryStorage()
    {
        var snapshot = Mutate(
            Snapshot(),
            root =>
            {
                root["farm"]!["chests"]!["value"] =
                    JsonNode.Parse(StorageJson(
                        occupied: 36,
                        free: 0));
                root["farm"]!["material_inventory_graph"]![
                    "value"] = JsonNode.Parse(GraphJson(
                        occupied: 36));
            });

        var demand =
            StorageExpansionDemandProjection.Evaluate(
                snapshot);

        Assert.True(demand.AcquisitionRequired);
        Assert.Equal(
            "ordinary_storage_capacity_exhausted",
            demand.DemandClass);
    }

    [Fact]
    public void CompilerRejectsStorageDemandDrift()
    {
        var initial = Snapshot();
        var availability =
            new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    initial,
                    new[] { "farm.process_machines" },
                    true);
        var candidate = Assert.Single(
            availability.Options[0].EventCandidates.Where(
                row => row.Kind ==
                    "craft_storage_item"));
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker()
                .Rank(
                    new BaselineTrainingReport(),
                    availability)
                .Where(row =>
                    row.CandidateId ==
                    candidate.CandidateId)
                .ToArray(),
            initial.StateHash);
        var drifted = Mutate(
            initial,
            root =>
                root["player"]!["storage_placement"]![
                    "value"]!["rows"] = JsonNode.Parse(
                    """[{"ordinary_material_storage":true}]"""));
        plan.StateHash = drifted.StateHash;

        var queue = new ActionQueueCompiler().Compile(
            plan,
            drifted);

        Assert.Equal("blocked", queue.Status);
        Assert.Contains(
            "craft_storage_item_demand_projection_drifted",
            Assert.Single(queue.Items).BlockingReasons);
    }

    [Fact]
    public void StorageCraftDispatchBindsLatestStrategyLedger()
    {
        var snapshot = Snapshot();
        var ledger = new StrategyCommitmentLedger
        {
            LedgerId = "strategy-ledger:storage",
            Revision = 7
        };
        var availability =
            new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    snapshot,
                    new[] { "farm.process_machines" },
                    true,
                    ledger);
        var candidate = Assert.Single(
            availability.Options[0].EventCandidates.Where(
                row => row.Kind ==
                    "craft_storage_item"));
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker()
                .Rank(
                    new BaselineTrainingReport(),
                    availability)
                .Where(row =>
                    row.CandidateId ==
                    candidate.CandidateId)
                .ToArray(),
            snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(
            plan,
            snapshot,
            ledger);
        var item = Assert.Single(queue.Items);

        var readiness =
            new ActionQueueDispatchReadinessService()
                .Evaluate(
                    queue,
                    item,
                    ledger,
                    snapshot.StateHash);

        Assert.True(
            readiness.Ready,
            string.Join(";", readiness.BlockingReasons));
        Assert.Equal("ready", readiness.Status);
    }

    internal static SnapshotEnvelope Snapshot()
    {
        const string stateJson = StorageCraftFixture.StateJson;
        var state = JsonSerializer.Deserialize<
            Dictionary<string, JsonElement>>(stateJson)!;
        return Envelope(state);
    }

    private static SnapshotEnvelope Mutate(
        SnapshotEnvelope source,
        Action<JsonObject> mutation)
    {
        var root = JsonNode.Parse(
            JsonSerializer.Serialize(source.State))!.AsObject();
        mutation(root);
        var state = JsonSerializer.Deserialize<
            Dictionary<string, JsonElement>>(
            root.ToJsonString())!;
        return Envelope(state);
    }

    private static SnapshotEnvelope Envelope(
        Dictionary<string, JsonElement> state) => new()
    {
        SchemaVersion = "snapshot.v1",
        StateHash = SnapshotHash.ComputeStateHash(state),
        GameTick = 1,
        RealTimestamp = "2026-07-25T00:00:00Z",
        Completeness = "complete",
        State = state
    };

    private static string StorageJson(
        int occupied,
        int free) => $$"""
        {
          "schema_version":"storage_infrastructure.v1","status":"available",
          "source_graph_schema_version":"material_inventory_graph.v1","source_graph_player_id":123,
          "inventory_node_reference":"farm.material_inventory_graph.inventory_nodes[node_id]",
          "access_points":[{
            "access_point_id":"access:placed_chest:Farm:1,1","node_id":"chest:Farm:1,1","access_kind":"placed_chest",
            "location_id":"Farm","location_kind":"farm","tile_x":1,"tile_y":1,"qualified_item_id":"(BC)130",
            "special_chest_type":"None","capacity":36,"occupied_slot_count":{{occupied}},"free_slot_count":{{free}},
            "is_player_chest":true,"is_fridge":false,"actor_use_authorized":true,"locked_by_other_player":false,
            "relocation_status":"native_shove_available_nonempty"
          }],
          "access_point_count":1,"distinct_inventory_node_count":1,"actor_authorized_access_point_count":1,
          "locked_access_point_count":0,"removable_empty_access_point_count":0,"nonempty_shove_access_point_count":1,
          "content_duplication_policy":"reference_canonical_material_graph_nodes"
        }
        """;

    private static string GraphJson(int occupied)
    {
        var slots = string.Join(
            ",",
            Enumerable.Range(0, occupied).Select(
                index => $$"""
                {"slot_index":{{index}},"item_id":"388","qualified_item_id":"(O)388","stack":1}
                """));
        return $$"""
        {
          "schema_version":"material_inventory_graph.v1","status":"available","player_id":123,
          "inventory_nodes":[{
            "node_id":"chest:Farm:1,1","inventory_kind":"chest","supply_state":"available",
            "owner_player_id":123,"ownership_class":"actor_owned","actor_use_authorized":true,
            "capacity":36,"slots":[{{slots}}]
          }]
        }
        """;
    }

    private static string Parameter(
        IEnumerable<
            StardewAI.Contracts.Execution.SmallModelActionParameter>
            parameters,
        string name) =>
        parameters.Single(row => row.Name == name).Value;
}
