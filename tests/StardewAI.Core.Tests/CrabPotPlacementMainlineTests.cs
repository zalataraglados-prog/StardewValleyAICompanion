using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class CrabPotPlacementMainlineTests
{
    private const string Fingerprint = "crab-pot-placement-fingerprint";
    private const string ProductionSignature = "Beach|0.2|ocean|152,153";
    private const string NativeContract =
        "Utility.playerCanPlaceItemHere->Utility.tryToPlaceItem->Object.placementAction((O)710)->CrabPot.placementAction(owner=current_player)";

    [Fact]
    public void ExactWaterPlacementCompiles()
    {
        var snapshot = Snapshot(stack: 2, legalTile: true, ownerId: 1234);
        var queue = new ActionQueueCompiler().Compile(Request(snapshot), snapshot);

        Assert.True(queue.Status == "pending", string.Join(",", queue.Items.SelectMany(row => row.BlockingReasons)));
        var item = Assert.Single(queue.Items);
        Assert.Empty(item.BlockingReasons);
        var step = Assert.Single(item.NormalizedCommand.Steps);
        Assert.Equal("place_crab_pot", step.StepType);
        Assert.Equal("Beach(12,10):slot2:(O)710", step.Target);
        Assert.Contains("StardewValley.Objects.CrabPot", step.ExpectedEffect);
        Assert.Contains("owner=current_player", step.ExpectedEffect);
    }

    [Fact]
    public void MasterAnglerLifecycleBuildsCapacityThroughExistingPlacementPrimitive()
    {
        var snapshot = Snapshot(stack: 2, legalTile: true, ownerId: 1234);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var option = Assert.Single(availability.Options);
        Assert.True(
            option.EventCandidates.Length > 0,
            string.Join(";", option.BlockingReasons.Concat(
                option.AvailabilityNotes)));
        var candidate = Assert.Single(option.EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("place_crab_pot", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "master_angler_target_qualified_item_ids_json" &&
            parameter.Value == "[\"(O)372\"]");

        var ranked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            availability,
            "goal.fishing.complete_master_angler");
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal("place_crab_pot", Assert.Single(plan.Steps).Kind);
        var item = Assert.Single(
            new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.place_crab_pot", item.OptionId);
        Assert.Empty(item.BlockingReasons);
    }

    [Fact]
    public void GlobalPlacementRefreshesBaitNeedsBeforeCommittingToAnOldOptionalTail()
    {
        var snapshot = Snapshot(stack: 1, legalTile: true, ownerId: 1234);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["fishing.collect_crab_pots"]);
        var place = Assert.Single(new EventCandidateRanker().Rank(new(), availability));
        var tail = DailyPlanJointCalendarTests.Work("old-tail", 2, 3);
        var compiler = new DailyPlanCompiler();
        var plan = compiler.CompileWithPrimaryGoal([place, tail], snapshot.StateHash, 930, [], [place.CandidateId]);
        Assert.Equal("place_crab_pot", Assert.Single(plan.Steps).Kind);
        Assert.Contains("rolling_horizon_fresh_replan_barrier", plan.CandidateAudit.Single(a => a.CandidateId == "old-tail").Reasons);
        Assert.Equal("executor.place_crab_pot", Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items).OptionId);
        Assert.Equal(2, compiler.CompileWithJointCalendar([place, tail], snapshot.StateHash, 930).Steps.Length);
    }

    [Fact]
    public void PlacementReservesPlayerSlotBeforeShippingRoute()
    {
        var snapshot = Snapshot(stack: 1, legalTile: true, ownerId: 1234);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var place = Assert.Single(new EventCandidateRanker().Rank(new(), availability));
        var route = new PolicyEventCandidatePrediction
        {
            CandidateId = "ship-route", OptionId = "economy.ship_items",
            Kind = "route_connector_tile", Available = true, Rank = 2, TimelineStatus = "ready_now",
            LocationId = "Beach", TileX = 2, TileY = 3, SlotIndex = 2,
            Parameters =
            [
                new() { Name = "connector_kind", Value = "warp" },
                new() { Name = "expected_target_location", Value = "Town" }
            ]
        };
        var compiler = new DailyPlanCompiler();
        var conflict = compiler.Compile([place, route], snapshot.StateHash);
        Assert.Contains(conflict.CandidateAudit, row => row.CandidateId == "ship-route" &&
            row.Reasons.Contains("daily_plan_inventory_slot_already_reserved"));
        route.SlotIndex = 3;
        var independent = compiler.Compile([place, route], snapshot.StateHash);
        Assert.Contains(independent.CandidateAudit, row => row.CandidateId == "ship-route" &&
            row.Decision == "accepted");
    }

    [Fact]
    public void CurrentLegalPlacementNeedsNoShopHoursButCannotUseAStaleTileOrExplicitDenial()
    {
        var snapshot = GrandpaDirectionDailyCandidateBindingTests.GrandpaSnapshot();
        foreach (var section in Snapshot(2, true, 1234).State)
        {
            var merged = snapshot.State.TryGetValue(section.Key, out var original)
                ? JsonNode.Parse(original.GetRawText())!.AsObject() : new JsonObject();
            foreach (var field in section.Value.EnumerateObject())
                merged[field.Name] = JsonNode.Parse(field.Value.GetRawText());
            snapshot.State[section.Key] = JsonSerializer.SerializeToElement(merged);
        }
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var candidate = Assert.Single(new EventCandidateRanker().Rank(new(), availability));
        Assert.Null(candidate.AllowedNow);
        Assert.Null(candidate.AllowedToday);
        var request = new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash, DirectionId = "complete_master_angler",
            RankedCandidates = [candidate]
        };
        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(request, snapshot);
        Assert.True(result.BindingStatus == "ready", string.Join(";", result.BlockReasons));
        var bound = Assert.Single(result.BoundCandidates);
        Assert.Single(bound.Parameters.Where(p => p.Name == "master_angler_target_qualified_item_ids_json"));
        Assert.Contains(bound.Parameters, p => p.Name == "grandpa_binding_stage" &&
            p.Value == "preparation_not_realized_goal_progress");
        candidate.AllowedNow = false;
        Assert.Equal("blocked", binding.Bind(request, snapshot).BindingStatus);
        candidate.AllowedNow = null;
        candidate.TileX++;
        Assert.Equal("blocked", binding.Bind(request, snapshot).BindingStatus);
    }

    [Fact]
    public void MasterAnglerLifecycleCraftsBeforeReusingPlacementPrimitive()
    {
        var snapshot = CraftingSnapshot();
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var candidate = Assert.Single(
            Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("craft_crab_pot", candidate.Kind);
        Assert.Equal("(O)710", candidate.QualifiedItemId);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "master_angler_target_qualified_item_ids_json" &&
            parameter.Value == "[\"(O)372\"]");

        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(
                new BaselineTrainingReport(),
                availability,
                "goal.fishing.complete_master_angler"),
            snapshot.StateHash);
        Assert.Equal("craft_crab_pot", Assert.Single(plan.Steps).Kind);
        var item = Assert.Single(
            new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.craft_crab_pot", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal(
            "craft_crab_pot",
            Assert.Single(item.NormalizedCommand.Steps).StepType);
        var capability = OptionCapabilityRegistrySource.GetRequired(
            "executor.craft_crab_pot");
        Assert.Equal(
            OptionRuntimeStatus.RuntimeVerified,
            capability.RuntimeEvidenceStatus);
        Assert.Equal(new[] { "EVD-339" }, capability.RuntimeEvidenceIds);
    }

    [Fact]
    public void ProducingNetworkReusesRecoveryForNativeOvernightSettlement()
    {
        var snapshot = SettlementSnapshot();
        var recovery = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(
                snapshot,
                new[] { "recovery.stabilize_day" },
                includeExecutorCalibrationOptions: true)
            .Options);
        Assert.True(
            recovery.EventCandidates.Any(candidate => candidate.Available),
            string.Join(";", recovery.BlockingReasons
                .Concat(recovery.EventCandidates.SelectMany(candidate =>
                    candidate.BlockReasons))));
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var option = Assert.Single(availability.Options);
        Assert.True(
            option.EventCandidates.Length > 0,
            string.Join(";", option.BlockingReasons.Concat(
                option.AvailabilityNotes)));
        var candidate = Assert.Single(option.EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("recovery_resume_sleep_prompt", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.crab_pot_stage" &&
            parameter.Value == "await_native_crab_pot_day_update");
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(
                new BaselineTrainingReport(),
                availability,
                "goal.fishing.complete_master_angler"),
            snapshot.StateHash);
        Assert.NotEmpty(plan.Steps);
        Assert.Contains(plan.Steps, step => step.Kind is
            "move_to_tile" or "sleep");
    }

    [Fact]
    public void RemoteMissingHabitatRoutesBeforeRebindingExactPlacement()
    {
        var snapshot = RemoteSnapshot(hasExistingPot: false);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var candidate = Assert.Single(
            Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "crab_pot_route_purpose" &&
            parameter.Value == "place_for_missing_species");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "crab_pot_target_location" &&
            parameter.Value == "Beach");

        var ranked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            availability,
            "goal.fishing.complete_master_angler");
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal("traverse_connector", Assert.Single(plan.Steps).Kind);
        var item = Assert.Single(
            new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.traverse_connector", item.OptionId);
        Assert.Empty(item.BlockingReasons);
    }

    [Theory]
    [InlineData("(O)685")]
    [InlineData("(O)774")]
    public void RemoteExistingPotSuppressesDuplicatePlacementAndRoutesToService(string baitId)
    {
        var snapshot = RemoteSnapshot(hasExistingPot: true, carriedItem: Bait(baitId));
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var candidate = Assert.Single(
            Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "crab_pot_route_purpose" &&
            parameter.Value == "service_existing_crab_pot");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "crab_pot_remote_service_status" &&
            parameter.Value == "bait_required");
        Assert.DoesNotContain(
            Assert.Single(availability.Options).EventCandidates,
            row => row.Kind == "place_crab_pot");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void RemoteUnbaitedPotWithoutUsableBaitIsNotAServiceDestination(int? stack)
    {
        var snapshot = RemoteSnapshot(hasExistingPot: true,
            carriedItem: stack.HasValue ? Bait("(O)685", stack.Value) : null);

        Assert.False(HasRemoteServiceRoute(snapshot));
    }

    [Theory]
    [InlineData(1, 0, 0, true)]
    [InlineData(0, 0, 0, false)]
    [InlineData(0, 998, 0, false)]
    [InlineData(0, 997, 0, true)]
    [InlineData(0, 997, 2, false)]
    public void RemoteCatchNeedsRoomForBaseStackButNotBait(
        int emptySlots, int stack, int quality, bool expected)
    {
        var snapshot = RemoteSnapshot(hasExistingPot: true,
            existingPotServiceStatus: "ready_for_collection",
            emptySlots: emptySlots,
            carriedItem: stack == 0 ? null : new JsonObject
            {
                ["slot_index"] = 1, ["qualified_item_id"] = "(O)372",
                ["quality"] = quality, ["stack"] = stack, ["maximum_stack_size"] = 999
            });

        Assert.Equal(expected, HasRemoteServiceRoute(snapshot));
    }

    private static bool HasRemoteServiceRoute(SnapshotEnvelope snapshot) =>
        new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" })
            .Options.Single().EventCandidates.Any(candidate => candidate.Available &&
                candidate.Parameters.Any(parameter =>
                    parameter.Name == "crab_pot_route_purpose" &&
                    parameter.Value == "service_existing_crab_pot"));

    private static JsonObject Bait(string id, int stack = 1) => new()
    {
        ["slot_index"] = 1, ["qualified_item_id"] = id, ["category"] = -21, ["stack"] = stack
    };

    [Fact]
    public void NearDeadlineExistingPotDoesNotSuppressAdditionalCapacity()
    {
        var serviceSnapshot = RemoteSnapshot(
            hasExistingPot: true,
            totalDays: 222,
            carriedItem: Bait("(O)685"));
        var service = Assert.Single(Assert.Single(
                new CandidateOptionAvailabilityEvaluator()
                    .Evaluate(
                        serviceSnapshot,
                        new[] { "fishing.collect_crab_pots" })
                    .Options)
            .EventCandidates);
        Assert.Contains(service.Parameters, parameter =>
            parameter.Name == "crab_pot_route_purpose" &&
            parameter.Value == "service_existing_crab_pot");

        var capacitySnapshot = RemoteSnapshot(
            hasExistingPot: true,
            totalDays: 222,
            existingPotServiceStatus: "producing_or_waiting");
        var capacity = Assert.Single(Assert.Single(
                new CandidateOptionAvailabilityEvaluator()
                    .Evaluate(
                        capacitySnapshot,
                        new[] { "fishing.collect_crab_pots" })
                    .Options)
            .EventCandidates);
        Assert.Contains(capacity.Parameters, parameter =>
            parameter.Name == "crab_pot_route_purpose" &&
            parameter.Value == "place_for_missing_species");
    }

    [Theory]
    [InlineData(0, true, 1234, ProductionSignature, "place_crab_pot_inventory_identity_drifted")]
    [InlineData(2, false, 1234, ProductionSignature, "place_crab_pot_exact_water_tile_not_native_legal")]
    [InlineData(2, true, 5678, ProductionSignature, "place_crab_pot_owner_identity_drifted")]
    [InlineData(2, true, 1234, "drifted", "place_crab_pot_production_context_drifted")]
    public void StaleInventoryWaterOwnerOrProductionContextFailsClosed(
        int stack,
        bool legalTile,
        long ownerId,
        string productionSignature,
        string expectedReason)
    {
        var snapshot = Snapshot(stack, legalTile, ownerId);
        var request = Request(snapshot, productionSignature);

        var item = Assert.Single(new ActionQueueCompiler().Compile(request, snapshot).Items);

        Assert.Equal("blocked", item.Status);
        Assert.Contains(expectedReason, item.BlockingReasons);
    }

    [Fact]
    public void ReasonNativeContractAndProductionSignatureAreMandatory()
    {
        var snapshot = Snapshot(stack: 2, legalTile: true, ownerId: 1234);
        var request = Request(snapshot);
        request.Actions[0].Parameters = request.Actions[0].Parameters
            .Where(row => row.Name is not "crab_pot_placement_reason" and not "native_contract" and not "production_signature")
            .ToArray();

        var item = Assert.Single(new ActionQueueCompiler().Compile(request, snapshot).Items);

        Assert.Contains("place_crab_pot_reason_required", item.BlockingReasons);
        Assert.Contains("place_crab_pot_production_signature_required", item.BlockingReasons);
        Assert.Contains("place_crab_pot_native_contract_mismatch", item.BlockingReasons);
    }

    [Fact]
    public void PrimitiveIsCalibrationOnlyAndReusesPlacementMovementAndCollectSystems()
    {
        var capability = OptionCapabilityRegistrySource.GetRequired("executor.place_crab_pot");
        Assert.False(capability.AutonomousCandidateEnabled);
        Assert.True(capability.HarnessDispatchSupported);
        Assert.Equal(CapabilityCandidateStatus.NotApplicable, capability.CandidateStatus);
        Assert.Equal(
            ImplementationEngineIds.PlacementLayout,
            OptionImplementationCatalog.GetRequired("executor.place_crab_pot").PrimaryEngineId);

        var root = FindRepositoryRoot();
        var runtime = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.CrabPotPlacement.cs"));
        var dispatcher = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.CropTileActions.cs"));
        var collect = File.ReadAllText(Path.Combine(root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.CrabPots.cs"));
        var projection = File.ReadAllText(Path.Combine(root, "src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.CrabPotPlacement.cs"));
        Assert.Contains("PlaceInventoryObjectNative", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("Utility.tryToPlaceItem(", runtime, StringComparison.Ordinal);
        Assert.Contains("\"place_crab_pot\" => ExecutePlaceCrabPot", dispatcher, StringComparison.Ordinal);
        Assert.Contains("StartCrabPotCollect", collect, StringComparison.Ordinal);
        Assert.Contains("CrabPot.IsValidCrabPotLocationTile", projection, StringComparison.Ordinal);
        Assert.Contains("native_order_catch_rows", projection, StringComparison.Ordinal);
        Assert.Contains("JsonPropertyName(\"qualified_item_id\")", projection, StringComparison.Ordinal);
        Assert.Contains("JsonPropertyName(\"base_chance\")", projection, StringComparison.Ordinal);
        Assert.Contains("typeof(CrabPot).FullName", projection, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeBaitLoadingIsRegisteredSeparatelyFromPlacement()
    {
        Assert.False(PendingSemanticActionCatalog.TryGet("executor.load_crab_pot_bait", out _));
        var capability = OptionCapabilityRegistrySource.GetRequired("executor.load_crab_pot_bait");
        Assert.True(capability.HarnessDispatchSupported);
        Assert.Equal(ImplementationEngineIds.FarmMachine, OptionImplementationCatalog.GetRequired("executor.load_crab_pot_bait").PrimaryEngineId);
    }

    private static SmallModelActionEnvelope Request(SnapshotEnvelope snapshot, string productionSignature = ProductionSignature) => new()
    {
        ModelOutputId = "crab-pot-placement-test",
        SourceModel = "test",
        StateHash = snapshot.StateHash,
        GoalId = "test",
        ExecutionMode = "training_singleplayer",
        Actor = new ActionActorRef
        {
            ActorId = "training_farmer.test",
            ActorType = "training_farmer",
            ControlSurface = "training_sandbox"
        },
        Actions = new[]
        {
            new SmallModelAction
            {
                ActionId = "place-crab-pot",
                OptionId = "executor.place_crab_pot",
                Rationale = "establish one purpose-bound ocean catch endpoint",
                Parameters = new[]
                {
                    P("target_location", "Beach"), P("target_tile_x", "12"), P("target_tile_y", "10"),
                    P("stand_tile_x", "11"), P("stand_tile_y", "10"),
                    P("inventory_slot_index", "2"), P("inventory_stack_before", "2"),
                    P("qualified_item_id", "(O)710"), P("expected_owner_player_id", "1234"),
                    P("placement_projection_fingerprint", Fingerprint), P("production_signature", productionSignature),
                    P("native_contract", NativeContract), P("crab_pot_placement_reason", "task_and_production_capacity")
                }
            }
        }
    };

    internal static SnapshotEnvelope Snapshot(int stack, bool legalTile, long ownerId)
    {
        var ranges = legalTile
            ? $$"""[{"y":10,"start_x":12,"end_x":12,"production_signature":"{{ProductionSignature}}","fish_area_id":"Beach","base_junk_chance":0.2,"native_order_catch_rows":[{"qualified_item_id":"(O)372","base_chance":0.25}],"conservative_serviced_probability_status":"complete_native_supported_bait_lower_bound","conservative_serviced_outcome_rows":[{"qualified_item_id":"(O)372","single_cycle_probability":0.25}]}]"""
            : "[]";
        var json = """
        {
          "time":{"total_days":{"value":0,"status":"available"}},
          "player":{
            "location_id":{"value":"Beach","status":"available"},
            "tile_x":{"value":11,"status":"available"},
            "tile_y":{"value":10,"status":"available"},
            "inventory":{"value":[{"slot_index":2,"qualified_item_id":"(O)710","stack":STACK}],"status":"available"},
            "crab_pot_placement":{"value":{
              "projection_status":"complete_inventory_crab_pots_across_loaded_persistent_locations",
              "static_projection_fingerprint":"FINGERPRINT","owner_player_id":OWNER,
              "native_runtime_contract":"NATIVE_CONTRACT",
              "rows":[{"inventory_slot_index":2,"qualified_item_id":"(O)710","stack":STACK,"locations":[{
                "location_id":"Beach","placement_probe_status":"native_legal_water_tiles_available","static_legal_tile_ranges":RANGES
              }]}]
            },"status":"available"},
            "crab_pot_network":{"value":{
              "projection_status":"complete_crab_pots_across_loaded_persistent_locations",
              "placed_pot_count":0,"rows":[]
            },"status":"available"}
          },
          "current_location":{"objects":{"value":[],"status":"available"}},
          "locations":{"collision_grid":{"value":{"location_id":"Beach","width":100,"height":100,"notable_tiles":[]},"status":"available"}},
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}}
        }
        """
        .Replace("FINGERPRINT", Fingerprint)
        .Replace("OWNER", ownerId.ToString())
        .Replace("STACK", stack.ToString())
        .Replace("RANGES", ranges)
        .Replace("NATIVE_CONTRACT", NativeContract);
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        var fishRows = Enumerable.Range(0, 72)
            .Select(index => new
            {
                item_id = index == 0 ? "372" : "test_" + index,
                qualified_item_id = index == 0
                    ? "(O)372"
                    : "(O)test_" + index,
                caught = index != 0
            })
            .ToArray();
        state["world_progress"] = JsonSerializer.SerializeToElement(new
        {
            fish_collection_progress = new
            {
                value = new
                {
                    eligible_species_count = 72,
                    caught_eligible_species_count = 71,
                    missing_species_count = 1,
                    missing_item_ids = new[] { "372" },
                    items = fishRows
                },
                status = "available"
            }
        });
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-22T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SnapshotEnvelope RemoteSnapshot(
        bool hasExistingPot,
        int totalDays = 0,
        string existingPotServiceStatus = "bait_required",
        JsonObject? carriedItem = null,
        int emptySlots = 0)
    {
        var local = Snapshot(stack: 2, legalTile: true, ownerId: 1234);
        var root = JsonNode.Parse(JsonSerializer.Serialize(local.State))!
            .AsObject();
        root["player"]!["location_id"]!["value"] = "Farm";
        if (carriedItem is not null)
            root["player"]!["inventory"]!["value"]!.AsArray().Add(carriedItem);
        root["player"]!["inventory_capacity"] = Field(new JsonObject { ["empty_slots"] = emptySlots });
        root["time"]!["total_days"]!["value"] = totalDays;
        root["player"]!["tile_x"]!["value"] = 1;
        root["player"]!["tile_y"]!["value"] = 5;
        root["current_location"]!["map"] = Field(new JsonObject
        {
            ["location_id"] = "Farm",
            ["width"] = 100,
            ["height"] = 100
        });
        root["locations"]!["collision_grid"]!["value"]!["location_id"] =
            "Farm";
        root["locations"]!["route_graph"] = Field(new JsonObject
        {
            ["edges"] = new JsonArray
            {
                new JsonObject
                {
                    ["kind"] = "building_door",
                    ["from_location"] = "Farm",
                    ["from_x"] = 2,
                    ["from_y"] = 5,
                    ["target_location"] = "Beach",
                    ["target_x"] = 11,
                    ["target_y"] = 10,
                    ["resolved"] = true
                }
            }
        });
        root["locations"]!["route_action_branch_coverage"] = Field(
            new JsonObject { ["rows"] = new JsonArray() });
        root["locations"]!["route_connectors"] = Field(new JsonObject
        {
            ["location_id"] = "Farm",
            ["connectors"] = new JsonArray
            {
                new JsonObject
                {
                    ["tile_x"] = 2,
                    ["tile_y"] = 5,
                    ["kind"] = "building_door",
                    ["target_location"] = "Beach",
                    ["target_x"] = 11,
                    ["target_y"] = 10,
                    ["resolved"] = true
                }
            }
        });

        var networkRows = new JsonArray();
        if (hasExistingPot)
        {
            var ready = existingPotServiceStatus == "ready_for_collection";
            networkRows.Add(new JsonObject
            {
                ["location_id"] = "Beach",
                ["tile_x"] = 12,
                ["tile_y"] = 10,
                ["exact_base_crab_pot"] = true,
                ["service_status"] = existingPotServiceStatus,
                ["current_output_collection_eligible"] = ready,
                ["current_output_qualified_item_id"] = ready ? "(O)372" : string.Empty,
                ["current_output_stack"] = ready ? 2 : 0,
                ["current_output_quality"] = 0,
                ["production_signature"] = ProductionSignature,
                ["possible_qualified_item_ids"] = new JsonArray("(O)372"),
                ["conservative_serviced_probability_status"] =
                    "complete_native_supported_bait_lower_bound",
                ["conservative_serviced_outcome_rows"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["qualified_item_id"] = "(O)372",
                        ["single_cycle_probability"] = 0.25
                    }
                },
                ["production_domain_complete"] = true
            });
        }
        root["player"]!["crab_pot_network"] = Field(new JsonObject
        {
            ["projection_status"] =
                "complete_crab_pots_across_loaded_persistent_locations",
            ["placed_pot_count"] = networkRows.Count,
            ["rows"] = networkRows
        });

        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            root.ToJsonString())!;
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 2,
            RealTimestamp = "2026-09-07T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    [Theory]
    [InlineData(false, 0, 0, false)]
    [InlineData(false, 1, 0, false)]
    [InlineData(true, 0, 0, false)]
    [InlineData(true, 1, 0, false)]
    [InlineData(false, 0, 1, true)]
    [InlineData(true, 1, 1, true)]
    [InlineData(false, 2, 0, true)]
    [InlineData(true, 2, 0, true)]
    public void CraftCrabPotUsesCurrentRecipeLedgerAtEveryBoundary(bool workbench, int heldSlot, int surplus, bool free)
    {
        var snapshot = PotMaterials(workbench, surplus);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var compiler = new ActionQueueCompiler();
        var empty = new StrategyCommitmentLedger
        {
            LedgerId = "strategy-ledger:pot:1234", SaveId = "pot", PlayerId = "1234", SourceStateHash = snapshot.StateHash
        };
        PolicyEventCandidatePrediction[] Rank(StrategyCommitmentLedger? ledger) =>
            new EventCandidateRanker().Rank(new(),
                evaluator.Evaluate(snapshot, ["fishing.collect_crab_pots"], commitmentLedger: ledger))
                .Where(c => c.Kind == "craft_crab_pot").ToArray();
        var plan = new DailyPlanCompiler().Compile(Rank(empty), snapshot.StateHash);
        var queue = compiler.Compile(plan, snapshot, empty);
        var item = Assert.Single(queue.Items);
        Assert.True(item.Status == "pending", string.Join(";", item.BlockingReasons));
        Assert.Equal("executor.craft_crab_pot", item.OptionId);
        var guard = new ActionQueueDispatchReadinessService();
        Assert.True(guard.Evaluate(queue, item, empty, snapshot.StateHash, snapshot).Ready);
        var reservations = new MaterialReservationLedgerService();
        var hold = reservations.Upsert(empty, snapshot, new()
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held", Quantity = 1,
            SourceDecisionId = "other", GoalId = "other", Purpose = "keep",
            NodeId = workbench && heldSlot == 0 ? "chest:test" : "player:1234", SlotIndex = heldSlot,
            QualifiedItemId = heldSlot switch { 0 => "(O)388", 1 => "(O)335", _ => "(O)390" }
        }, "2026-12-25T00:00:00Z");
        Assert.True(hold.Accepted, string.Join(";", hold.Errors));
        var current = hold.Ledger!;
        Assert.False(guard.Evaluate(queue, item, current, snapshot.StateHash, snapshot).Ready);
        Assert.Equal("blocked", compiler.Compile(plan, snapshot, current).Status);
        var ranked = Rank(current);
        Assert.Equal(free ? 1 : 0, ranked.Length);
        if (free)
            Assert.Equal("pending", compiler.Compile(new DailyPlanCompiler().Compile(ranked, snapshot.StateHash), snapshot, current).Status);
        var cancel = reservations.Cancel(current, snapshot, "held", new()
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = current.Revision, Reason = "released"
        }, "2026-12-25T00:01:00Z");
        Assert.True(cancel.Accepted);
        var again = new DailyPlanCompiler().Compile(Rank(cancel.Ledger), snapshot.StateHash);
        Assert.Equal("pending", compiler.Compile(again, snapshot, cancel.Ledger).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MasterAnglerCraftBindsOnlyAsCurrentCapacityPreparation(bool workbench)
    {
        var snapshot = PotMaterials(workbench, 0);
        var ledger = new StrategyCommitmentLedger
        {
            LedgerId = "strategy-ledger:pot:1234", SaveId = "pot", PlayerId = "1234", SourceStateHash = snapshot.StateHash
        };
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["fishing.catch_fish", "fishing.collect_crab_pots"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), options, "goal.fishing.complete_master_angler");
        var craft = Assert.Single(ranked.Where(c => c.Kind == "craft_crab_pot"));
        var request = new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash, DirectionId = "complete_master_angler", RankedCandidates = [craft]
        };
        var binder = new GrandpaDirectionDailyCandidateBinding();
        var result = binder.Bind(request, snapshot, ledger);
        Assert.True(result.BindingStatus == "ready", string.Join(";", result.BlockReasons));
        var bound = Assert.Single(result.BoundCandidates);
        Assert.Contains(bound.Parameters, p => p.Name == "grandpa_binding_stage" && p.Value == "preparation_not_realized_goal_progress");
        Assert.Equal("[\"(O)372\"]", bound.Parameters.Single(p => p.Name == "master_angler_target_qualified_item_ids_json").Value);
        var plan = new DailyPlanCompiler().Compile([bound], snapshot.StateHash, "goal.fishing.complete_master_angler");
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snapshot, ledger).Status);
        var updated = new MaterialReservationLedgerService().Upsert(ledger, snapshot, new()
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = 0, ReservationId = "new-order", Quantity = 1,
            SourceDecisionId = "other", GoalId = "other", Purpose = "keep", NodeId = "player:1234",
            SlotIndex = 1, QualifiedItemId = "(O)335"
        }, "2026-12-25T00:00:00Z");
        Assert.True(updated.Accepted, string.Join(";", updated.Errors));
        Assert.Equal("blocked", binder.Bind(request, snapshot, updated.Ledger).BindingStatus);
        craft.AllowedNow = false;
        Assert.Equal("blocked", binder.Bind(request, snapshot, ledger).BindingStatus);
        craft.AllowedNow = true;
        craft.AllowedToday = true;
        Assert.Equal("blocked", binder.Bind(request, snapshot, ledger).BindingStatus);
        craft.AllowedNow = craft.AllowedToday = null;
        craft.Parameters.Single(p => p.Name == "ingredient_rows_json").Value = "[]";
        Assert.Equal("blocked", binder.Bind(request, snapshot, ledger).BindingStatus);
    }

    private static SnapshotEnvelope PotMaterials(bool workbench, int surplus)
    {
        var snapshot = GrandpaDirectionDailyCandidateBindingTests.GrandpaSnapshot();
        snapshot.SaveId = new() { Status = "available", Value = "pot" };
        snapshot.PlayerId = new() { Status = "available", Value = "1234" };
        var source = CraftingSnapshot();
        var root = JsonNode.Parse(JsonSerializer.Serialize(source.State))!;
        var ingredients = new[] { (slot: 0, id: "(O)388", amount: 40), (slot: 1, id: "(O)335", amount: 3) };
        var slots = ingredients.Select(i => new { slot_index = i.slot, qualified_item_id = i.id, stack = i.amount + surplus })
            .Append(new { slot_index = 2, qualified_item_id = "(O)390", stack = 1 }).ToArray();
        var bag = slots.Skip(workbench ? 1 : 0).ToArray();
        root["player"]!["inventory"]!["value"] = JsonSerializer.SerializeToNode(bag);
        var nodes = new JsonArray(JsonSerializer.SerializeToNode(new { node_id = "player:1234",
            inventory_kind = "player_inventory", supply_state = "available", actor_use_authorized = true, slots = bag }));
        if (workbench)
            nodes.Add(JsonSerializer.SerializeToNode(new { node_id = "chest:test", inventory_kind = "chest",
                supply_state = "available", actor_use_authorized = true, slots = slots.Take(1) }));
        root["farm"] = new JsonObject { ["material_inventory_graph"] = Field(new JsonObject
        {
            ["schema_version"] = "material_inventory_graph.v1", ["status"] = "available",
            ["player_id"] = 1234, ["inventory_nodes"] = nodes
        }) };
        var recipe = root["player"]!["crab_pot_crafting"]!["value"]!["rows"]![0]!;
        var rows = new JsonArray();
        foreach (var i in ingredients)
            rows.Add(new JsonObject
            {
                [workbench ? "native_consumption_plan" : "reverse_slot_consumption_plan"] = new JsonArray(
                    JsonSerializer.SerializeToNode(new { slot_index = i.slot, qualified_item_id = i.id, amount = i.amount,
                        source_node_id = workbench && i.slot == 0 ? "chest:test" : "player:1234" }))
            });
        if (workbench)
        {
            recipe["craft_candidate_status"] = "missing_materials";
            recipe["workbench_crafting_sources"] = new JsonArray(new JsonObject
            {
                ["workbench_access_point_id"] = "bench", ["location_id"] = "Beach", ["tile_x"] = 10, ["tile_y"] = 10,
                ["craft_candidate_status"] = "ready_for_native_workbench_crafting_menu",
                ["output_inventory_acceptance_after_material_consumption"] = true,
                ["native_container_node_ids"] = new JsonArray("chest:test"), ["ingredient_rows"] = rows
            });
        }
        else recipe["ingredient_rows"] = rows;
        foreach (var section in root.AsObject())
        {
            var merged = snapshot.State.TryGetValue(section.Key, out var original)
                ? JsonNode.Parse(original.GetRawText())!.AsObject() : new JsonObject();
            foreach (var field in section.Value!.AsObject()) merged[field.Key] = field.Value!.DeepClone();
            snapshot.State[section.Key] = JsonSerializer.SerializeToElement(merged);
        }
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    private static SnapshotEnvelope CraftingSnapshot()
    {
        var source = Snapshot(stack: 2, legalTile: true, ownerId: 1234);
        var root = JsonNode.Parse(JsonSerializer.Serialize(source.State))!
            .AsObject();
        root["player"]!["inventory"]!["value"] = new JsonArray();
        var placement = root["player"]!["crab_pot_placement"]!["value"]!
            .AsObject();
        placement["inventory_crab_pot_count"] = 0;
        placement["rows"] = new JsonArray();
        placement["potential_static_legal_tile_count"] = 1;
        placement["potential_placement_locations"] = JsonNode.Parse(
            $$"""[{"location_id":"Beach","placement_probe_status":"native_legal_water_tiles_available","static_legal_tile_ranges":[{"y":10,"start_x":12,"end_x":12,"production_signature":"{{ProductionSignature}}","native_order_catch_rows":[{"qualified_item_id":"(O)372","base_chance":0.25}],"conservative_serviced_probability_status":"complete_native_supported_bait_lower_bound","conservative_serviced_outcome_rows":[{"qualified_item_id":"(O)372","single_cycle_probability":0.25}]}]}]""");
        root["player"]!["crab_pot_crafting"] = Field(new JsonObject
        {
            ["projection_status"] =
                "complete_learned_crab_pot_recipe_projection",
            ["rows"] = new JsonArray
            {
                new JsonObject
                {
                    ["recipe_name"] = "Crab Pot",
                    ["times_crafted"] = 0,
                    ["output_item_id"] = "710",
                    ["output_qualified_item_id"] = "(O)710",
                    ["output_count_per_craft"] = 1,
                    ["ingredient_rows"] = new JsonArray(),
                    ["workbench_crafting_sources"] = new JsonArray(),
                    ["output_inventory_acceptance_after_material_consumption"] = true,
                    ["craft_candidate_status"] =
                        "ready_for_native_personal_crafting_menu"
                }
            }
        });
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            root.ToJsonString())!;
        return new SnapshotEnvelope
        {
            SchemaVersion = source.SchemaVersion,
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = source.GameTick,
            RealTimestamp = source.RealTimestamp,
            Completeness = source.Completeness,
            State = state
        };
    }

    private static SnapshotEnvelope SettlementSnapshot()
    {
        var source = CraftingSnapshot();
        var root = JsonNode.Parse(JsonSerializer.Serialize(source.State))!
            .AsObject();
        root["time"]!["time"] = Field(JsonValue.Create(2400)!);
        root["player"]!["location_id"]!["value"] = "FarmHouse";
        root["player"]!["tile_x"]!["value"] = 3;
        root["player"]!["tile_y"]!["value"] = 9;
        root["player"]!["current_item_qualified_id"] =
            Field(JsonValue.Create(string.Empty)!);
        root["player"]!["active_object_qualified_id"] =
            Field(JsonValue.Create(string.Empty)!);
        root["player"]!["energy"] = Field(JsonValue.Create(270)!);
        root["menus"]!["active_menu"]!["value"] = new JsonObject
        {
            ["is_open"] = true,
            ["type"] = "DialogueBox",
            ["last_question_key"] = "Sleep",
            ["is_sleep_prompt"] = true,
            ["event_up"] = false
        };
        root["menus"]!["menu_specific_state"] = Field(new JsonObject
        {
            ["kind"] = "dialogue",
            ["response_count"] = 2
        });
        root["menus"]!["sleep_prompt_context"] = Field(new JsonObject
        {
            ["prompt_open"] = true,
            ["active_menu_open"] = true,
            ["active_menu_type"] = "DialogueBox",
            ["last_question_key"] = "Sleep",
            ["can_confirm_sleep"] = true,
            ["confirm_executor_enabled"] = true,
            ["confirm_action_key"] = "Sleep_Yes"
        });
        root["player"]!["crab_pot_crafting"]!["value"]!["rows"] =
            new JsonArray();
        root["current_location"]!["home_context"] = Field(new JsonObject
        {
            ["home_available"] = true,
            ["home_location_id"] = "FarmHouse",
            ["current_location_id"] = "FarmHouse",
            ["current_location_is_home"] = true,
            ["entry_tile_x"] = 3,
            ["entry_tile_y"] = 9,
            ["bed_tile_x"] = 3,
            ["bed_tile_y"] = 8,
            ["bed_tile_has_bed"] = true,
            ["sleep_executor_enabled"] = true
        });
        root["current_location"]!["map"] = Field(new JsonObject
        {
            ["location_id"] = "FarmHouse",
            ["width"] = 100,
            ["height"] = 100
        });
        root["locations"]!["collision_grid"]!["value"]!["location_id"] =
            "FarmHouse";
        root["locations"]!["route_action_branch_coverage"] = Field(
            new JsonObject { ["rows"] = new JsonArray() });
        root["player"]!["crab_pot_network"] = Field(new JsonObject
        {
            ["projection_status"] =
                "complete_crab_pots_across_loaded_persistent_locations",
            ["placed_pot_count"] = 1,
            ["rows"] = new JsonArray
            {
                new JsonObject
                {
                    ["location_id"] = "Beach",
                    ["tile_x"] = 12,
                    ["tile_y"] = 10,
                    ["exact_base_crab_pot"] = true,
                    ["production_domain_complete"] = true,
                    ["service_status"] = "producing_or_waiting",
                    ["production_signature"] = ProductionSignature,
                    ["possible_qualified_item_ids"] =
                        new JsonArray("(O)372"),
                    ["conservative_serviced_probability_status"] =
                        "complete_native_supported_bait_lower_bound",
                    ["conservative_serviced_outcome_rows"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["qualified_item_id"] = "(O)372",
                            ["single_cycle_probability"] = 0.25
                        }
                    }
                }
            }
        });
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            root.ToJsonString())!;
        return new SnapshotEnvelope
        {
            SchemaVersion = source.SchemaVersion,
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = source.GameTick,
            RealTimestamp = source.RealTimestamp,
            Completeness = source.Completeness,
            State = state
        };
    }

    private static JsonObject Field(JsonNode value) => new()
    {
        ["value"] = value,
        ["status"] = "available"
    };

    private static SmallModelActionParameter P(string name, string value) => new() { Name = name, Value = value };

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
