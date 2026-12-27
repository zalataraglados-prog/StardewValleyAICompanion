using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanCatchCapacityTests
{
    [Theory]
    [InlineData(997, 998, 0, false)]
    [InlineData(998, 997, 0, true)]
    [InlineData(996, 999, 0, true)]
    [InlineData(997, 998, 1, true)]
    [InlineData(999, 999, 1, true)]
    [InlineData(998, 998, 1, false, "372", 1)]
    [InlineData(998, 998, 1, false, "372", 1, 2)]
    [InlineData(998, 998, 1, false, "393")]
    [InlineData(998, 998, 2, true, "372", 1, 2)]
    [InlineData(998, 997, 1, true, "393")]
    [InlineData(997, 998, 1, true, "372", 1)]
    public void CrabPotDoubleNeedsOnePileAfterTheEarlierPickup(int first, int second, int empty, bool fits,
        string pickupId = "372", int grade = 0, int quantity = 1)
    {
        var snapshot = CrabPotMainlineTests.Snapshot(CrabPotMainlineTests.StateJson(outputQuantity: 2));
        var state = JsonSerializer.SerializeToNode(snapshot.State)!;
        var (source, _) = Forage(empty, first, "16", quantity: quantity);
        var player = state["player"]!;
        foreach (var key in new[] { "inventory", "inventory_capacity" })
            player[key] = JsonSerializer.SerializeToNode(source.State["player"].GetProperty(key));
        var bag = player["inventory"]!["value"]!.AsArray();
        foreach (var stack in bag.Take(2))
        {
            stack!["qualified_item_id"] = "(O)372";
            stack["stack_group"] = "";
        }
        bag[1]!["stack"] = second;
        var clam = source.State["current_location"].GetProperty("objects").GetProperty("value")[0].Deserialize<JsonObject>()!;
        clam["tile_x"] = 20;
        clam["tile_y"] = 11;
        clam["item_id"] = pickupId;
        clam["qualified_item_id"] = "(O)" + pickupId;
        clam["projected_harvest_quality"] = grade;
        clam["crab_pot_collect_status"] = "not_applicable";
        state["current_location"]!["objects"]!["value"]!.AsArray().Add(clam);
        snapshot.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);

        const string goal = "goal.skills.raise_skill_levels";
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["foraging.collect_spawned_objects", "fishing.collect_crab_pots"], includeExecutorCalibrationOptions: false);
        var ranked = new EventCandidateRanker().Rank(new(), available, goal);
        Assert.Equal(2, ranked.Length);
        foreach (var primary in ranked)
        {
            var request = Request(ranked);
            request.StateHash = snapshot.StateHash;
            request.GoalId = goal;
            request.PrimaryCandidateIds = [primary.CandidateId];
            var plan = Compile(request, snapshot);
            Assert.Equal(primary.Kind, plan.Steps[0].Kind);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            Assert.Equal("pending", queue.Status);
            Assert.Equal(fits || primary.Kind == "collect_crab_pot" ? 2 : 1, queue.Items.Length);
            if (queue.Items.Length == 1)
                Assert.Contains(plan.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
        }
    }

    [Theory]
    [InlineData(1, 0, false, 0, 1, false)]
    [InlineData(2, 0, false, 0, 1, true)]
    [InlineData(1, 998, false, 0, 1, true)]
    [InlineData(1, 998, true, 0, 1, true)]
    [InlineData(1, 998, true, 1, 1, false)]
    [InlineData(1, 998, true, 0, 2, false)]
    [InlineData(1, 997, true, 0, 2, true)]
    public void PickupThenMachineSharesSpaceIncludingTheWholeOutputAndWalk(
        int free, int stack, bool stackedOutput, int grade, int quantity, bool fits)
    {
        foreach (var walk in new[] { false, true })
        {
            var snapshot = MixedOutput(free, stack, stackedOutput, grade, quantity, walk);
            var request = MixedRequest(snapshot);
            var plan = Compile(request, snapshot);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            Assert.True(queue.Status == "pending", $"walk={walk}: " + string.Join(";", queue.Items.SelectMany(i => i.BlockingReasons)));
            Assert.Equal("executor.collect_spawned_object", queue.Items[0].OptionId);
            if (!fits)
            {
                Assert.Single(queue.Items);
                var skipped = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "skipped"));
                Assert.Contains("inventory_recheck_after_pickup", skipped.Reasons);
                Assert.Equal(skipped.RemainingMinutesBefore, skipped.RemainingMinutesAfter);
                Assert.Equal(skipped.RemainingEnergyBefore, skipped.RemainingEnergyAfter);
                continue;
            }
            Assert.Equal(walk ? 3 : 2, queue.Items.Length);
            if (walk) Assert.Equal("executor.move_to_tile", queue.Items[1].OptionId);
            Assert.Equal("executor.collect_machine_output", queue.Items[^1].OptionId);
            Assert.Contains(plan.Steps[^1].Parameters, p => p.Name == "quantity" && p.Value == quantity.ToString());
            Assert.Contains(plan.Steps[^1].Parameters, p => p.Name == "output_total_value" && p.Value == (120 * quantity).ToString());
        }
    }

    [Fact]
    public void MachineFirstStillNeedsFreshOriginAndRequiredPickupCannotSpendTheSameSlotTwice()
    {
        var snapshot = MixedOutput(1);
        var request = MixedRequest(snapshot);
        var rows = request.RankedEventCandidates;
        request.GoalId = "grandpa.maximum_21";
        request.PrimaryCandidateIds = [rows[1].CandidateId];
        var machineFirst = Compile(request, snapshot);
        Assert.Equal("collect_machine_output", Assert.Single(machineFirst.Steps).Kind);
        Assert.Contains(machineFirst.CandidateAudit, a => a.Reasons.Contains("route_origin_recheck_required"));
        request.PrimaryCandidateIds = [rows[0].CandidateId];
        var pickupFirst = Compile(request, snapshot);
        Assert.Equal("collect_spawned_object", Assert.Single(pickupFirst.Steps).Kind);
        Assert.Contains(pickupFirst.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
        request.RequiredCandidateIds = rows.Select(c => c.CandidateId).ToArray();
        var required = Compile(request, snapshot);
        Assert.Single(required.Steps);
        Assert.Contains(required.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
    }

    [Theory]
    [InlineData(998, false)]
    [InlineData(997, true)]
    public void FreshMachineCandidateNeedsSpaceForTheEntireStack(int existing, bool fits)
    {
        var snapshot = MixedOutput(0, existing, true, quantity: 2);
        var candidate = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["farm.collect_machine_outputs"]).Options.Single().EventCandidates);
        Assert.Equal(fits, candidate.Available);
        if (!fits) Assert.Contains("machine_output_inventory_cannot_accept_item", candidate.BlockReasons);
    }

    [Theory]
    [InlineData("fishing.collect_crab_pots", "collect_crab_pot")]
    [InlineData("fishing.service_fish_ponds", "collect_fish_pond_output")]
    [InlineData("farm.collect_animal_products", "collect_animal_product")]
    public void ProjectedProductThenMachineShareTheSameSlots(string option, string kind)
    {
        foreach (var free in new[] { 2, 1 })
        {
            var snapshot = kind switch
            {
                "collect_crab_pot" => CrabPotMainlineTests.Snapshot(CrabPotMainlineTests.StateJson(outputQuantity: 2)),
                "collect_fish_pond_output" => FishPondMainlineTests.ReadyOutput(),
                _ => AnimalProductMainlineTests.ReadyOutput()
            };
            var player = snapshot.State["player"].Deserialize<JsonObject>()!;
            var (bag, _) = Forage(free, 0, "16");
            foreach (var name in new[] { "inventory", "inventory_capacity" })
                player[name] = bag.State["player"].GetProperty(name).Deserialize<JsonObject>();
            if (kind == "collect_animal_product")
                player["inventory"]!["value"]![4] = JsonSerializer.SerializeToNode(new
                {
                    slot_index = 4, is_empty = false, qualified_item_id = "(T)MilkPail", stack = 1,
                    quality = 0, maximum_stack_size = 1, runtime_type = "StardewValley.Tools.MilkPail"
                });
            snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
            WithMachine(snapshot, player["location_id"]!["value"]!.GetValue<string>(),
                player["tile_x"]!["value"]!.GetValue<int>(), player["tile_y"]!["value"]!.GetValue<int>() - 1, 0, 1);
            var plan = Compile(MixedRequest(snapshot, option), snapshot);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            Assert.Equal("pending", queue.Status);
            Assert.Equal("executor." + kind, queue.Items[0].OptionId);
            Assert.Equal(free == 2, queue.Items.Any(i => i.OptionId == "executor.collect_machine_output"));
            if (free == 1) Assert.Contains(plan.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
        }
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("duplicate_slot")]
    [InlineData("missing_slots")]
    [InlineData("inconsistent_bag")]
    public void SplitOutputRequiresTrustworthyRoom(string evidence)
    {
        var snapshot = MixedOutput(0, 995, true, quantity: 5);
        var player = snapshot.State["player"].Deserialize<JsonObject>()!;
        var slot = player["inventory"]!["value"]![1]!;
        slot["qualified_item_id"] = "(O)335";
        slot["stack"] = 998;
        if (evidence == "inconsistent_bag")
        {
            player["inventory_capacity"]!["value"]!["empty_slots"] = 1;
            player["inventory_capacity"]!["value"]!["has_empty_slot"] = true;
        }
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var farm = snapshot.State["farm"].Deserialize<JsonObject>()!;
        var capacity = JsonSerializer.SerializeToNode(new
        {
            maximum_stack_size = 999, stack_group = "", compatible_slots = new[] { 0, 1 }
        })!;
        if (evidence == "duplicate_slot") capacity["compatible_slots"]!.AsArray().Add(1);
        if (evidence == "missing_slots") capacity.AsObject().Remove("compatible_slots");
        if (evidence != "legacy") farm["machines"]!["value"]![0]!["held_item_stack_capacity"] = capacity;
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["farm.collect_machine_outputs"]);
        Assert.Contains("machine_output_inventory_cannot_accept_item",
            Assert.Single(options.Options.Single().EventCandidates).BlockReasons);
    }

    [Theory]
    [InlineData(995, 998, 0, true, true)]
    [InlineData(995, 999, 0, true, false)]
    [InlineData(993, 998, 0, true, true)]
    [InlineData(995, 998, 1, true, false)]
    [InlineData(995, 998, 0, false, false)]
    [InlineData(995, 998, 0, true, false, "changed")]
    [InlineData(993, 993, 0, false, true)]
    public void WholeBatchUsesOnlyNativeCompatibleRoomOnFreshEvaluationAndRecompile(
        int first, int second, int quality, bool compatible, bool fits, string secondGroup = "")
    {
        SnapshotEnvelope Batch(int initial)
        {
            var snapshot = MixedOutput(0, initial, true, quantity: 5);
            var player = snapshot.State["player"].Deserialize<JsonObject>()!;
            var slot = player["inventory"]!["value"]![1]!;
            slot["qualified_item_id"] = "(O)335";
            slot["stack"] = second;
            slot["quality"] = quality;
            slot["stack_group"] = secondGroup;
            snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
            var farm = snapshot.State["farm"].Deserialize<JsonObject>()!;
            farm["machines"]!["value"]![0]!["held_item_stack_capacity"] = JsonSerializer.SerializeToNode(new
            {
                maximum_stack_size = 999, stack_group = "", compatible_slots = compatible ? new[] { 0, 1 } : new[] { 0 }
            });
            snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
            return snapshot;
        }

        PolicyEventCandidatePrediction[] Rank(SnapshotEnvelope source, bool expected)
        {
            var options = new CandidateOptionAvailabilityEvaluator().Evaluate(source, ["farm.collect_machine_outputs"]);
            Assert.Equal(expected, Assert.Single(options.Options.Single().EventCandidates).Available);
            return new EventCandidateRanker().Rank(new(), options, "goal.skills.raise_skill_levels").ToArray();
        }

        var before = Batch(993);
        var queued = Compile(Request(Rank(before, true)), before);
        Assert.Single(queued.Steps);
        var current = Batch(first);
        var fresh = Compile(Request(Rank(current, fits)), current);
        Assert.Equal(fits, fresh.Steps.Length == 1);
        var compiler = new ActionQueueCompiler();
        var result = compiler.Compile(queued, current);
        Assert.Equal(fits ? "pending" : "blocked", result.Status);
        if (fits) Assert.Equal("pending", compiler.Compile(fresh, current).Status);
        else Assert.Contains("collect_machine_output_inventory_cannot_accept_item", result.Items[0].BlockingReasons);
    }

    [Theory]
    [InlineData(997, 998, true)]
    [InlineData(997, 999, false)]
    [InlineData(998, 997, true)]
    [InlineData(996, 999, true)]
    public void MachineOutputCanSplitAcrossRemainingPilesAfterPickup(int first, int second, bool fits)
    {
        var snapshot = MixedOutput(0, first, quantity: 2);
        var farm = snapshot.State["farm"].Deserialize<JsonObject>()!;
        var output = farm["machines"]!["value"]![0]!["held_item"]!;
        output["qualified_item_id"] = "(O)16";
        output["item_id"] = "16";
        farm["machines"]!["value"]![0]!["held_item_stack_capacity"] = JsonSerializer.SerializeToNode(new
        {
            maximum_stack_size = 999, stack_group = "", compatible_slots = new[] { 0, 1 }
        });
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var player = snapshot.State["player"].Deserialize<JsonObject>()!;
        var slot = player["inventory"]!["value"]![1]!;
        slot["qualified_item_id"] = "(O)16";
        slot["stack"] = second;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var plan = Compile(MixedRequest(snapshot), snapshot);
        Assert.Equal(fits, plan.Steps.Any(s => s.Kind == "collect_machine_output"));
        if (!fits) Assert.Contains(plan.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
    }

    [Theory]
    [InlineData(1, 2, false)]
    [InlineData(1, 0, true)]
    [InlineData(2, 2, true)]
    [InlineData(1, 0, false, "other")]
    [InlineData(1, 0, false, "", 1)]
    public void TwoNearbyMachineOutputsShareCapacityByQuality(
        int free, int secondGrade, bool fits, string group = "", int maximum = 999)
    {
        var snapshot = MixedOutput(free);
        var farm = snapshot.State["farm"].Deserialize<JsonObject>()!;
        var machines = farm["machines"]!["value"]!.AsArray();
        machines[0]!["held_item_stack_capacity"] = JsonSerializer.SerializeToNode(new
        {
            maximum_stack_size = maximum, stack_group = "", compatible_slots = Array.Empty<int>()
        });
        var second = machines[0]!.DeepClone();
        second["tile_y"] = 0;
        second["held_item"]!["quality"] = secondGrade;
        second["held_item_stack_capacity"]!["stack_group"] = group;
        machines.Add(second);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var plan = Compile(MixedRequest(snapshot, null), snapshot);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Equal(fits ? 2 : 1, queue.Items.Length);
        Assert.All(queue.Items, item => Assert.Equal("executor.collect_machine_output", item.OptionId));
        if (!fits) Assert.Contains(plan.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
    }

    [Theory]
    [InlineData("quality")]
    [InlineData("stack")]
    public void IncompleteMachineFactsDoNotTurnLoweringDefaultsIntoCapacityClaims(string missing)
    {
        var snapshot = MixedOutput(1);
        var request = MixedRequest(snapshot);
        var farm = snapshot.State["farm"].Deserialize<JsonObject>()!;
        farm["machines"]!["value"]![0]!["held_item"]!.AsObject().Remove(missing);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        var plan = Compile(request, snapshot);
        Assert.DoesNotContain(plan.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
    }

    private static DailyPlanCompileRequest MixedRequest(SnapshotEnvelope snapshot, string? option = "foraging.collect_spawned_objects")
    {
        string[] ids = option is null ? ["farm.collect_machine_outputs"] : [option, "farm.collect_machine_outputs"];
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ids,
            includeExecutorCalibrationOptions: true);
        var rows = new EventCandidateRanker().Rank(new(), options, "goal.skills.raise_skill_levels")
            .Where(c => c.Kind is "collect_spawned_object" or "collect_machine_output_tile" or "collect_crab_pot"
                or "collect_fish_pond_output" or "collect_animal_product")
            .OrderBy(c => c.Kind == "collect_machine_output_tile").ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, c => Assert.True(c.Available, string.Join(";", c.BlockReasons)));
        rows[0].Rank = 1;
        rows[1].Rank = 2;
        var request = Request(rows);
        request.StateHash = snapshot.StateHash;
        request.GoalId = "goal.skills.raise_skill_levels";
        return request;
    }

    private static SnapshotEnvelope MixedOutput(int free, int existing = 0, bool stackedOutput = false,
        int grade = 0, int quantity = 1, bool walk = false)
    {
        var (snapshot, _) = Forage(free, existing, "16");
        var location = snapshot.State["current_location"].Deserialize<JsonObject>()!;
        location["objects"]!["value"]!.AsArray().RemoveAt(1);
        location["map"] = JsonSerializer.SerializeToNode(new
        {
            status = "available", value = new { location_id = "Farm", width = 12, height = 12 }
        });
        snapshot.State["current_location"] = JsonSerializer.SerializeToElement(location);
        if (stackedOutput)
        {
            var player = snapshot.State["player"].Deserialize<JsonObject>()!;
            player["inventory"]!["value"]![0]!["qualified_item_id"] = "(O)335";
            snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        WithMachine(snapshot, "Farm", walk ? 3 : 0, 2, grade, quantity);
        return snapshot;
    }

    private static void WithMachine(SnapshotEnvelope snapshot, string location, int x, int y, int grade, int quantity)
    {
        var machine = new
        {
            location_id = location, tile_x = x, tile_y = y, qualified_item_id = "(BC)13",
            ready_for_harvest = true, minutes_until_ready = 0, harvest_experience_raw = "",
            harvest_experience_deltas = Array.Empty<object>(), harvest_experience_deltas_json = "[]",
            harvest_mastery_experience_delta = 0, harvest_experience_projection_status = "exact_no_configured_experience",
            held_item = new { qualified_item_id = "(O)335", item_id = "335", quality = grade, stack = quantity, sale_price = 120 },
            held_item_sell_to_store_price = 120
        };
        var farm = snapshot.State.TryGetValue("farm", out var region) ? region.Deserialize<JsonObject>()! : new JsonObject();
        farm["machines"] = JsonSerializer.SerializeToNode(new { status = "available", value = new[] { machine } });
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
    }
}
