using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class FishPondMainlineTests
{
    private const string OutputHash = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    [Fact]
    public void ReadyOutputFlowsThroughNativeQueue()
    {
        var snapshot = Snapshot(StateJson(outputReady: true, requestMaxAfter: 3));
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "fishing.service_fish_ponds" }, true);
        var candidate = Assert.Single(availability.Options.Single().EventCandidates.Where(row => row.Kind == "collect_fish_pond_output"));

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("(O)812", candidate.QualifiedItemId);
        Assert.Contains(candidate.Parameters, value => value.Name == "expected_skill_experience_delta" && value.Value == "11");
        Assert.Contains(candidate.Parameters, value => value.Name == "route_distance_tiles" && value.Value == "0");
        Assert.Contains(candidate.Parameters, value => value.Name == "expected_output_quality" && value.Value == "0");
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "authoritative_route_sources_json" &&
            value.Value.Contains(
                "fish_pond:Roe:0",
                StringComparison.Ordinal));

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability)
            .Where(row => row.Kind == "collect_fish_pond_output")
            .ToArray();
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal("collect_fish_pond_output", Assert.Single(plan.Steps).Kind);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.collect_fish_pond_output", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("collect_fish_pond_output", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void ReadyRequestFlowsThroughNativeQueueAndRejectsGateDrift()
    {
        var initial = Snapshot(StateJson(outputReady: false, requestMaxAfter: 3));
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(initial, new[] { "fishing.service_fish_ponds" }, true);
        var candidate = Assert.Single(availability.Options.Single().EventCandidates.Where(row => row.Kind == "complete_fish_pond_request"));
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Contains(candidate.Parameters, value => value.Name == "request_item_toolbar_slots_json");
        Assert.Contains(candidate.Parameters, value => value.Name == "expected_skill_experience_delta" && value.Value == "40");

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability)
            .Where(row => row.Kind == "complete_fish_pond_request")
            .ToArray();
        var plan = new DailyPlanCompiler().Compile(ranked, initial.StateHash);
        var validQueue = new ActionQueueCompiler().Compile(plan, initial);
        Assert.Equal("pending", validQueue.Status);
        Assert.Equal("executor.complete_fish_pond_request", Assert.Single(validQueue.Items).OptionId);

        var drifted = Snapshot(StateJson(outputReady: false, requestMaxAfter: 5));
        plan.StateHash = drifted.StateHash;
        var blocked = new ActionQueueCompiler().Compile(plan, drifted);
        Assert.Equal("blocked", blocked.Status);
        Assert.Contains("fish_pond_request_projection_drifted", blocked.Items.Single().BlockingReasons);
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(31, 2)]
    [InlineData(80, 2)]
    [InlineData(81, 3)]
    [InlineData(120, 3)]
    [InlineData(121, 4)]
    [InlineData(250, 4)]
    [InlineData(251, 5)]
    public void UnconfiguredPondIntervalIncludesThePriceBoundary(int price, int days) =>
        Assert.Equal(days, StardewAI.RuntimePrimitives.FishPondSpawnTime.FromPrice(price));

    [Fact]
    public void FarmReadProjectionDoesNotInvokeMutatingPondCacheAccessors()
    {
        var source = FarmReadAdapterSources.All;
        Assert.Contains("FishPond.GetRawData", source);
        Assert.Contains("data.ProducedItems[rowIndex]", source);
        Assert.Contains("native_fish_pond_output", source);
        Assert.DoesNotContain("pond.GetFishPondData()", source);
        Assert.DoesNotContain("pond.HasUnresolvedNeeds()", source);
        Assert.Contains("using (new NativePreviewRandomScope())", source);
        Assert.Contains("Game1.random = new Random(0)", source);
        var scope = FarmReadAdapterSources.Read(Path.Combine("..", "..", "SharedNative", "NativePreviewRandomScope.cs"));
        Assert.Contains("liveRandom = Game1.random", scope);
        Assert.Contains("Dispose() => Game1.random = liveRandom", scope);
    }

    [Theory]
    [InlineData(1, 1, 0, 0, 1, false, false)]
    [InlineData(1, 1, 1, 0, 1, false, true)]
    [InlineData(1, 1, 1, 2, 1, true, true)]
    [InlineData(1, 1, 0, 3, 1, true, true)]
    [InlineData(3, 3, 0, 0, 1, false, false)]
    [InlineData(3, 1, 2, 2, 1, false, false)]
    [InlineData(3, 2, 3, 0, 1, false, true)]
    [InlineData(3, 4, 0, 0, 1, true, true)]
    [InlineData(3, 2, 2, 2, 1, true, true)]
    public void RequestProtectsTheActualToolbarPrefixAndReplansFromOtherStacks(
        int required, int first, int next, int heldSlot, int heldCount, bool prefixSafe, bool canReplan)
    {
        const string option = "fishing.service_fish_ponds";
        const string goal = "goal.skills.raise_skill_levels";
        var s = PondSupply(required, first, next);
        var claim = new MaterialReservationLedgerService().Upsert(null, s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = 0, ReservationId = "held",
            SourceDecisionId = "other", GoalId = goal, Purpose = "later", NodeId = "player:123",
            SlotIndex = heldSlot, Quantity = heldCount,
            QualifiedItemId = heldSlot == 3 ? "(O)390" : required == 1 ? "(O)72" : "(O)749"
        }, "2026-01-01T00:00:00Z");
        Assert.True(claim.Accepted, string.Join(",", claim.Errors));
        var ledger = claim.Ledger!;
        var compiler = new ActionQueueCompiler();
        var guard = new ActionQueueDispatchReadinessService();
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        SmallModelPlanEnvelope Plan(StrategyCommitmentLedger? current)
        {
            var available = evaluator.Evaluate(s, [option], true, current);
            var ranked = new EventCandidateRanker().Rank(new(), available, goal);
            return new DailyPlanCompiler().Compile(ranked, s.StateHash, goal);
        }

        var oldPlan = Plan(null);
        // Legacy commands spent the first physical stack to exhaustion.
        var step = Assert.Single(oldPlan.Steps);
        step.Parameters = step.Parameters.Where(p => p.Name != FishPondRequestAllocation.CountsParameter).ToArray();
        var old = compiler.Compile(oldPlan, s);
        var oldItem = Assert.Single(old.Items);
        Assert.True(old.Status == "pending", string.Join(",", oldItem.BlockingReasons));
        Assert.Equal("executor.complete_fish_pond_request", oldItem.OptionId);
        var candidate = evaluator.Evaluate(s, [option], true, ledger).Options.Single().EventCandidates
            .Single(c => c.Kind == "complete_fish_pond_request");
        Assert.Equal((canReplan, prefixSafe, prefixSafe), (candidate.Available,
            compiler.Compile(oldPlan, s, ledger).Status == "pending",
            guard.Evaluate(old, oldItem, ledger, s.StateHash, s).Ready));
        Assert.Equal(prefixSafe, guard.Evaluate(old, oldItem, ledger, s.StateHash).Ready);
        var options = GrandpaDirectionCatalog.Entries.Single(d => d.EffectiveGoalId == goal).PermittedOptionIds;
        var global = evaluator.Evaluate(s, options, false, ledger);
        Assert.Equal(canReplan, global.Options.Single(o => o.OptionId == option).EventCandidates
            .Single(c => c.Kind == "complete_fish_pond_request").Available);
        var fresh = Plan(ledger);
        if (canReplan)
        {
            var queue = compiler.Compile(fresh, s, ledger);
            Assert.Equal("pending", queue.Status);
            var item = Assert.Single(queue.Items);
            Assert.True(guard.Evaluate(queue, item, ledger, s.StateHash, s).Ready);
            if (!prefixSafe)
            {
                var parameters = item.NormalizedCommand.Parameters;
                var takes = JsonSerializer.Deserialize<int[]>(parameters.Single(p => p.Name == "request_item_take_counts_json").Value);
                Assert.Equal(new[] { first - heldCount, required - first + heldCount }, takes);
                Assert.Equal(oldItem.NormalizedCommand.Parameters.Single(p => p.Name == "request_item_toolbar_slots_json").Value,
                    parameters.Single(p => p.Name == "request_item_toolbar_slots_json").Value);
                parameters.Single(p => p.Name == FishPondRequestAllocation.CountsParameter).Value =
                    JsonSerializer.Serialize(new[] { first, required - first });
                Assert.False(guard.Evaluate(queue, item, ledger, s.StateHash, s).Ready);
            }
        }
        else Assert.Empty(fresh.Steps);
        var released = new MaterialReservationLedgerService().Cancel(ledger, s, "held", new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
        }, "2026-01-01T00:01:00Z");
        Assert.True(released.Accepted);
        Assert.True(guard.Evaluate(old, oldItem, released.Ledger!, s.StateHash, s).Ready);
        Assert.Equal("pending", compiler.Compile(Plan(released.Ledger), s, released.Ledger).Status);
    }

    [Fact]
    public void TwoPondsCannotSpendTheSameSourceWithoutRebinding()
    {
        var s = PondSupply(1, 1, 0);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var buildings = farm["buildings"]!["value"]!.AsArray();
        var extra = JsonNode.Parse(buildings[0]!.ToJsonString())!;
        extra["tile_x"] = 20;
        extra["fish_pond"]!["preferred_target_tile_x"] = 20;
        extra["fish_pond"]!["preferred_stand_tile_x"] = 19;
        buildings.Add(extra);
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["fishing.service_fish_ponds"], true);
        var ranked = new EventCandidateRanker().Rank(new(), available)
            .Where(row => row.Kind == "complete_fish_pond_request").ToArray();
        Assert.Equal(2, ranked.Length);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, maxCandidates: 2);
        Assert.Single(plan.Steps);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, s).Status);
    }

    private static SnapshotEnvelope PondSupply(int required, int first, int next)
    {
        var state = JsonNode.Parse(StateJson(false, required == 1 ? 3 : 7))!;
        var pond = state["farm"]!["buildings"]!["value"]![0]!["fish_pond"]!;
        var id = required == 1 ? "(O)72" : "(O)749";
        if (required == 3)
        {
            pond["fish_count"] = 5;
            pond["maximum_occupants"] = 5;
            pond["last_unlocked_population_gate"] = 4;
            pond["request_expected_last_unlocked_population_gate_after"] = 6;
        }
        object Slot(int index, int count, string item) => new { slot_index = index, qualified_item_id = item,
            stack = count, quality = 0, runtime_type = "StardewValley.Object", is_empty = false };
        var toolbar = new List<object> { Slot(0, first, id) };
        if (next > 0) toolbar.Add(Slot(2, next, id));
        pond["request_item_qualified_item_id"] = id;
        pond["request_item_count_remaining"] = required;
        pond["request_item_toolbar_slots_json"] = JsonSerializer.Serialize(toolbar);
        pond["request_item_toolbar_count"] = first + next;
        pond["request_item_inventory_count"] = first + next + 3;
        var slots = toolbar.Append(Slot(3, 1, "(O)390")).Append(Slot(12, 3, id)).ToArray();
        state["player"]!["inventory"]!["value"] = JsonSerializer.SerializeToNode(slots);
        state["farm"]!["material_inventory_graph"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
                inventory_nodes = new[] { new { node_id = "player:123", inventory_kind = "player",
                    supply_state = "available", actor_use_authorized = true, slots } } } });
        var s = Snapshot(state.ToJsonString());
        s.SaveId = new() { Status = "available", Value = "pond" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        return s;
    }

    private static string StateJson(bool outputReady, int requestMaxAfter)
    {
        var outputs = JsonSerializer.Serialize(new[]
        {
            new { RuntimeType = "StardewValley.Object", QualifiedItemId = "(O)812", Quality = 0, UnitStateSha256 = OutputHash, Quantity = 1 }
        });
        var slots = JsonSerializer.Serialize(new[]
        {
            new { slot_index = 0, stack = 1, runtime_type = "StardewValley.Object", qualified_item_id = "(O)72" }
        });
        return """
        {
          "player": {
            "location_id":{"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":9,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory":{"value":[{"slot_index":0,"qualified_item_id":"(O)72","stack":1,"runtime_type":"StardewValley.Object","is_empty":false}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "safe_item_context":{"value":{"safe_slot_available":true,"safe_slot_index":1},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm": {
            "farm_identity":{"value":{"location_id":"Farm"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "buildings":{"value":[{"type":"Fish Pond","runtime_type":"StardewValley.Buildings.FishPond","tile_x":10,"tile_y":10,"fish_pond":{
              "status":"exact","runtime_type":"StardewValley.Buildings.FishPond","fish_type_item_id":"698","fish_count":1,"maximum_occupants":1,
              "last_unlocked_population_gate":0,"days_since_spawn":5,"preferred_target_tile_x":10,"preferred_target_tile_y":10,"preferred_stand_tile_x":9,"preferred_stand_tile_y":10,
              "output_status":"OUTPUT_STATUS","output_runtime_type":"StardewValley.Object","output_qualified_item_id":"(O)812","output_quality":0,"output_stack":1,
              "output_unit_state_sha256":"OUTPUT_HASH","output_items_json":OUTPUTS,"output_state_context":"post_inventory_receive","output_safe_slot_index":1,
              "output_authoritative_route_sources":[{"route_kind":"native_fish_pond_output","source_id":"fish_pond:Roe:0","qualified_item_id":"(O)812"}],
              "output_fishing_experience_delta":11,"output_receipt_callbacks_status":"runtime_observed",
              "request_status":"REQUEST_STATUS","request_unresolved":true,"request_item_runtime_type":"StardewValley.Object","request_item_qualified_item_id":"(O)72",
              "request_item_count_remaining":1,"request_item_inventory_count":1,"request_item_toolbar_count":1,"request_item_toolbar_slots_json":SLOTS,
              "request_fishing_experience_delta":40,"request_expected_maximum_occupants_after":REQUEST_MAX_AFTER,
              "request_expected_last_unlocked_population_gate_after":2,"request_expected_days_since_spawn_after":0,
              "request_expected_needed_item_count_after":-1,"request_expected_has_completed_request_after":true
            }}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "locations":{
            "collision_grid":{"value":{"location_id":"Farm","width":100,"height":100,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage":{"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """
        .Replace("OUTPUT_STATUS", outputReady ? "ready" : "fish_pond_output_not_ready")
        .Replace("REQUEST_STATUS", outputReady ? "fish_pond_output_precedes_request" : "ready")
        .Replace("OUTPUT_HASH", OutputHash)
        .Replace("OUTPUTS", JsonSerializer.Serialize(outputs))
        .Replace("SLOTS", JsonSerializer.Serialize(slots))
        .Replace("REQUEST_MAX_AFTER", requestMaxAfter.ToString());
    }

    internal static SnapshotEnvelope ReadyOutput() => Snapshot(StateJson(outputReady: true, requestMaxAfter: 3));

    private static SnapshotEnvelope Snapshot(string json)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state), GameTick = 1,
            RealTimestamp = "2026-07-18T00:00:00Z", Completeness = "complete", State = state
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
