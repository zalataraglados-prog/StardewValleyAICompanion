using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using static StardewAI.Core.Tests.DailyPlanJointCalendarTests;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanCatchCapacityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastSlotDefersOptionalCollectionsAndTheirWalkButNotLocalWork(bool primary)
    {
        var request = Request(Cast(1), Cast(2), Pickup(3), Work("local", 4, 2), Exit());
        if (primary) request.PrimaryCandidateIds = ["cast1"];
        var plan = Compile(request, Snapshot(1));
        Assert.Equal(["move_to_tile", "catch_fish", "water_crop"], plan.Steps.Select(s => s.Kind));
        var deferred = plan.CandidateAudit.Where(a => a.Decision == "skipped").ToArray();
        Assert.Equal(["cast2", "pickup3", "exit"], deferred.Select(a => a.CandidateId));
        Assert.All(deferred, a =>
        {
            Assert.Contains("inventory_recheck_after_catch", a.Reasons);
            Assert.Equal(a.RemainingMinutesBefore, a.RemainingMinutesAfter);
            Assert.Equal(a.RemainingEnergyBefore, a.RemainingEnergyAfter);
        });
    }

    [Fact]
    public void OneFreeSlotDoesNotSplitTwoCompatiblePickupsAndTheExit()
    {
        var plan = Compile(Request(Pickup(1), Pickup(2), Exit()), Snapshot(1));
        Assert.Equal(["collect_spawned_object", "collect_spawned_object", "traverse_connector"],
            plan.Steps.Select(s => s.Kind));
    }

    [Fact]
    public void OnlyAcceptedCatchesReserveSlotsAndTheNextSnapshotStartsFresh()
    {
        var expensive = Cast(1);
        expensive.EnergyCost = 200;
        var request = Request(expensive, Cast(2), Cast(3), Cast(4));
        var compiler = new DailyPlanCompiler();
        foreach (var empty in new[] { 1, 2, 3 })
        {
            var plan = compiler.CompileJointRequest(request, Snapshot(empty), 940, 560, 100);
            Assert.Equal(Enumerable.Range(2, empty).Select(i => "cast" + i),
                plan.CandidateAudit.Where(a => a.Decision == "accepted").Select(a => a.CandidateId));
        }
    }

    [Fact]
    public void DoesNotOverrideRequiredWorkOrAnUnscheduledPrimary()
    {
        var request = Request(Cast(1), Cast(2), Cast(3));
        request.RequiredCandidateIds = ["cast1", "cast2"];
        Assert.Equal(2, Compile(request, Snapshot(1)).Steps.Count(s => s.Kind == "catch_fish"));
        request.PrimaryCandidateIds = ["cast3"];
        Assert.Equal(3, Compile(request, Snapshot(1)).Steps.Count(s => s.Kind == "catch_fish"));
    }

    [Fact]
    public void NeverGuessesCapacityOrUsesAnotherStatesInventory()
    {
        var request = Request(Cast(1), Cast(2));
        foreach (var snapshot in new[] { Snapshot(1, missing: true),
                     Snapshot(1, "unavailable"), Snapshot(1, occupied: 12) })
        {
            Assert.Null(DailyPlanResourceBudget.KnownEmptySlots(snapshot));
            Assert.Equal(2, Compile(request, snapshot).Steps.Count(s => s.Kind == "catch_fish"));
        }
        request.StateHash = "other";
        Assert.Throws<ArgumentException>(() => Compile(request, Snapshot(1)));
    }

    [Theory]
    [InlineData(1, 0, "18", 1)]
    [InlineData(0, 998, "16", 1)]
    [InlineData(1, 0, "16", 2)]
    [InlineData(2, 0, "18", 2)]
    [InlineData(0, 997, "16", 2)]
    [InlineData(1, 998, "16", 2)]
    [InlineData(1, 998, "18", 2)]
    public void SpawnedPickupsShareSpaceInEitherOrder(int free, int existing, string other, int count)
    {
        foreach (var reverse in new[] { false, true })
        {
            var (snapshot, rows) = Forage(free, existing, other);
            if (reverse) Array.Reverse(rows);
            rows[0].Rank = 1;
            rows[1].Rank = 2;
            var request = Request(rows);
            request.GoalId = "goal.skills.raise_skill_levels";
            var plan = Compile(request, snapshot);
            Assert.Equal(count, plan.Steps.Length);
            Assert.Equal(rows[0].CandidateId, plan.CandidateAudit.First(a => a.Decision == "accepted").CandidateId);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            Assert.Equal("pending", queue.Status);
            Assert.Equal(count, queue.Items.Length);
            Assert.All(queue.Items, item => Assert.Equal("executor.collect_spawned_object", item.OptionId));
            if (count == 1)
            {
                var skipped = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "skipped"));
                Assert.Contains("inventory_recheck_after_pickup", skipped.Reasons);
                Assert.Equal(skipped.RemainingMinutesBefore, skipped.RemainingMinutesAfter);
                Assert.Equal(skipped.RemainingEnergyBefore, skipped.RemainingEnergyAfter);
            }
        }
    }

    [Fact]
    public void KnownPickupConflictDoesNotCompleteRequiredWorkOrLosePrimaryPriority()
    {
        var (snapshot, rows) = Forage(1, 0, "18");
        var request = Request(rows[0], rows[1], Work("extra", 3, 2));
        request.GoalId = "grandpa.maximum_21";
        request.RequiredCandidateIds = rows.Select(c => c.CandidateId).ToArray();
        var required = Compile(request, snapshot);
        Assert.Single(required.Steps);
        Assert.Contains(required.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
        Assert.Contains(required.CandidateAudit, a => a.Reasons.Contains("required_work_not_fully_scheduled"));

        request.RequiredCandidateIds = [];
        request.PrimaryCandidateIds = [rows[1].CandidateId];
        var primary = Compile(request, snapshot);
        Assert.Equal(rows[1].CandidateId, primary.CandidateAudit[0].CandidateId);
        Assert.Equal("accepted", primary.CandidateAudit[0].Decision);
        Assert.Single(primary.Steps.Where(s => s.Kind == "collect_spawned_object"));
        Assert.Contains(primary.Steps, s => s.Kind == "water_crop");
    }

    [Theory]
    [InlineData(0, 997, 1)]
    [InlineData(0, 996, 2)]
    [InlineData(1, 997, 2)]
    public void GathererProjectionMustFitInFullIncludingItsExtraExperience(int free, int stack, int count)
    {
        foreach (var doubleFirst in new[] { true, false })
        {
            var (snapshot, rows) = Forage(free, stack, "16", 4, 4, 2);
            rows[0].Rank = doubleFirst ? 1 : 2;
            rows[1].Rank = doubleFirst ? 2 : 1;
            var plan = Compile(Request(rows), snapshot);
            Assert.Equal(count, plan.Steps.Length);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            Assert.Equal("pending", queue.Status);
            Assert.Equal(count, queue.Items.Length);
            var firstQuantity = doubleFirst ? 2 : 1;
            AssertPickup(plan.Steps[0], firstQuantity);
            if (count == 2)
                AssertPickup(plan.Steps[1], 3 - firstQuantity);
            else
                Assert.Contains(plan.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));
        }
    }

    [Fact]
    public void ReplanCanAcceptTheNewSingleYieldInsteadOfReusingTheOldDouble()
    {
        var (snapshot, rows) = Forage(0, 997, "16", 4, 4, 2);
        rows[1].Rank = 1;
        rows[0].Rank = 2;
        var compiler = new DailyPlanCompiler();
        var old = compiler.CompileJointRequest(Request(rows), snapshot, 940, 560, 100);
        AssertPickup(Assert.Single(old.Steps), 1);

        var (fresh, remaining) = Forage(0, 998, "16", 4, 4, 1);
        var stale = Compile(Request(rows[0]), snapshot);
        AssertPickup(Assert.Single(stale.Steps), 2);
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(stale, fresh).Status);
        var next = compiler.CompileJointRequest(Request(remaining[0]), fresh, 950, 550, 100);
        AssertPickup(Assert.Single(next.Steps), 1);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(next, fresh).Status);
    }

    private static void AssertPickup(SmallModelPlanStep step, int quantity)
    {
        Assert.Equal(quantity.ToString(), step.Parameters.Single(p => p.Name == "quantity").Value);
        Assert.Equal((7 * quantity).ToString(),
            step.Parameters.Single(p => p.Name == "expected_foraging_experience_delta").Value);
    }

    [Fact]
    public void QualityUsesSeparateSlotsAndOnlyAcceptedWorkConsumesCapacity()
    {
        var (snapshot, rows) = Forage(1, 0, "16", 0, 4);
        rows[0].Rank = 1;
        rows[1].Rank = 2;
        Assert.Single(Compile(Request(rows), snapshot).Steps);
        rows[0].EnergyCost = 200;
        var plan = Compile(Request(rows), snapshot);
        Assert.Equal(rows[1].CandidateId, Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted")).CandidateId);
    }

    [Fact]
    public void CatchRiskSharesActualNewSlotsButNotAnExistingStack()
    {
        var (snapshot, rows) = Forage(1, 0, "18");
        rows[0].Rank = 1;
        var pickupFirst = Compile(Request(rows[0], Cast(2)), snapshot);
        Assert.Equal("collect_spawned_object", Assert.Single(pickupFirst.Steps).Kind);
        Assert.Contains(pickupFirst.CandidateAudit, a => a.Reasons.Contains("inventory_recheck_after_pickup"));

        var (larger, pair) = Forage(2, 0, "18");
        pair[0].Rank = 1;
        pair[1].Rank = 3;
        var mixed = Compile(Request(pair[0], Cast(2), pair[1]), larger);
        Assert.Contains(mixed.Steps, s => s.Kind == "catch_fish");
        Assert.Contains(mixed.CandidateAudit, a => a.CandidateId == pair[1].CandidateId &&
            a.Reasons.Contains("inventory_recheck_after_catch"));

        var (canStack, compatible) = Forage(1, 998, "18");
        compatible[0].Rank = 1;
        var stacked = Compile(Request(compatible[0], Cast(2)), canStack);
        Assert.Contains(stacked.Steps, s => s.Kind == "catch_fish");
    }

    [Theory]
    [InlineData("inventory")]
    [InlineData("inventory_capacity")]
    public void UnreadableInventoryDoesNotCreateAProjectedCapacityClaim(string field)
    {
        var (snapshot, rows) = Forage(1, 0, "18");
        var player = snapshot.State["player"].Deserialize<JsonObject>()!;
        player[field]!["status"] = "unavailable";
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        Assert.Equal(2, Compile(Request(rows), snapshot).Steps.Length);
    }

    [Fact]
    public void CombineSeparateOldStacksButDoNotCreditTheSameSlotTwice()
    {
        var (snapshot, rows) = Forage(0, 998, "16");
        var player = snapshot.State["player"].Deserialize<JsonObject>()!;
        var bag = player["inventory"]!["value"]!.AsArray();
        bag[1]!["qualified_item_id"] = "(O)16";
        bag[1]!["stack"] = 998;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        Assert.Equal(2, Compile(Request(rows), snapshot).Steps.Length);
        bag[1]!["stack"] = 999;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        Assert.Single(Compile(Request(rows), snapshot).Steps);
    }

    [Fact]
    public void IncompleteBagCannotProveThatTheMissingStackHasNoRoom()
    {
        var (snapshot, rows) = Forage(1, 998, "18");
        var player = snapshot.State["player"].Deserialize<JsonObject>()!;
        player["inventory"]!["value"]!.AsArray().RemoveAt(0);
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        Assert.Equal(2, Compile(Request(rows), snapshot).Steps.Length);
    }

    [Theory]
    [InlineData("last_slot", 1)]
    [InlineData("two_slots", 2)]
    [InlineData("ground_stacks", 2)]
    [InlineData("botanist_stacks", 2)]
    [InlineData("wrong_quality", 1)]
    [InlineData("two_grabs", 2)]
    [InlineData("one_left_in_stack", 1)]
    [InlineData("two_left_in_stack", 2)]
    [InlineData("random_quality", 2)]
    [InlineData("skills_unavailable", 2)]
    public void ConfirmedHandHarvestAndPickupShareRoomInEitherOrder(string scenario, int expected)
    {
        var botanist = scenario is "botanist_stacks" or "wrong_quality";
        var grade = botanist ? 4 : 0;
        var free = scenario switch
        {
            "two_slots" => 2,
            "one_left_in_stack" or "two_left_in_stack" => 0,
            _ => 1
        };
        var existing = scenario switch
        {
            "two_left_in_stack" => 997,
            "one_left_in_stack" or "ground_stacks" or "botanist_stacks" or "wrong_quality" => 998,
            _ => 0
        };
        var (bag, _) = Forage(free, existing, "16", grade);
        var snapshot = SpringOnionHarvestMainlineTests.WithInventory(0, 0, 0, botanist,
            scenario == "random_quality" ? 5 : 0);
        var state = JsonSerializer.SerializeToNode(snapshot.State)!;
        var player = state["player"]!;
        foreach (var field in new[] { "inventory", "inventory_capacity" })
            player[field] = JsonSerializer.SerializeToNode(bag.State["player"].GetProperty(field));
        if (existing > 0 && scenario != "ground_stacks")
        {
            var stack = player["inventory"]!["value"]![0]!;
            stack["qualified_item_id"] = SpringOnionHarvestPolicy.QualifiedItemId;
            if (scenario == "wrong_quality") stack["quality"] = 1;
        }
        if (scenario == "skills_unavailable") player["skills_detail"]!["status"] = "unavailable";
        var location = state["current_location"]!;
        if (scenario == "two_grabs" || free == 0)
        {
            var crops = location["crops"]!["value"]!.AsArray();
            var second = crops[0]!.DeepClone();
            second["tile_x"] = 10;
            second["tile_y"] = 11;
            crops.Add(second);
        }
        else
        {
            var objects = bag.State["current_location"].GetProperty("objects").Deserialize<JsonObject>()!;
            var rows = objects["value"]!.AsArray();
            rows.RemoveAt(1);
            rows[0]!["tile_x"] = 10;
            rows[0]!["tile_y"] = 11;
            location["objects"] = objects;
        }
        snapshot.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        const string goal = "goal.skills.raise_skill_levels";
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["foraging.harvest_spring_onions", "foraging.collect_spawned_objects"],
            includeExecutorCalibrationOptions: false);
        var ranked = new EventCandidateRanker().Rank(new(), available, goal);
        Assert.Equal(2, ranked.Length);
        Assert.All(ranked, c => Assert.True(c.Available));
        foreach (var first in ranked)
        {
            var request = Request(ranked);
            request.GoalId = goal;
            request.StateHash = snapshot.StateHash;
            request.PrimaryCandidateIds = [first.CandidateId];
            var plan = Compile(request, snapshot);
            Assert.Equal(first.CandidateId, plan.CandidateAudit.First(a => a.Decision == "accepted").CandidateId);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            Assert.Equal("pending", queue.Status);
            Assert.Equal(expected, queue.Items.Length);
            if (expected == 1)
                Assert.Contains("inventory_recheck_after_pickup", plan.CandidateAudit.Single(a => a.Decision == "skipped").Reasons);
        }
    }

    private static (SnapshotEnvelope, PolicyEventCandidatePrediction[]) Forage(int free, int existing, string other,
        int quality = 0, int otherQuality = 0, int quantity = 1)
    {
        var snapshot = Snapshot(free);
        var player = snapshot.State["player"].Deserialize<JsonObject>()!;
        var bag = Enumerable.Range(0, 12).Select(slot => new
        {
            slot_index = slot, is_empty = slot >= 12 - free, quality = slot == 0 ? quality : 0, maximum_stack_size = 999,
            qualified_item_id = slot >= 12 - free ? null : slot == 0 && existing > 0 ? "(O)16" : "(O)388",
            stack = slot >= 12 - free ? 0 : slot == 0 && existing > 0 ? existing : 999
        });
        player["inventory"] = JsonSerializer.SerializeToNode(new { status = "available", value = bag });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        object Item(int x, int y, string id, int grade, int amount) => new
        {
            tile_x = x, tile_y = y, item_id = id, qualified_item_id = "(O)" + id,
            is_spawned_object = true, spawned_object_pickup_status = "ready", is_forage = true,
            projected_total_quantity = amount, projected_harvest_quality = grade,
            projected_gatherer_duplicate = amount == 2, foraging_experience_on_success_min = 7 * amount,
            foraging_experience_on_success_max = 7 * amount, farming_experience_on_success_min = 0,
            farming_experience_on_success_max = 0, harvest_experience_status = "exact",
            harvest_experience_basis = "native_spawned_forage_pickup"
        };
        snapshot.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            objects = new { status = "available", value = new[] { Item(1, 1, "16", quality, quantity), Item(0, 2, other, otherQuality, 1) } }
        });
        snapshot.State["menus"] = JsonSerializer.SerializeToElement(new
        {
            active_menu = new { status = "available", value = new { is_open = false } }
        });
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["foraging.collect_spawned_objects"],
            includeExecutorCalibrationOptions: true);
        var rows = new EventCandidateRanker().Rank(new(), options, "goal.skills.raise_skill_levels")
            .Where(c => c.Kind == "collect_spawned_object").OrderByDescending(c => c.TileX).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, c => Assert.True(c.Available, string.Join(";", c.BlockReasons)));
        return (snapshot, rows);
    }

    private static SmallModelPlanEnvelope Compile(DailyPlanCompileRequest request, SnapshotEnvelope snapshot) =>
        new DailyPlanCompiler().CompileJointRequest(request, snapshot, 940, 560, 100);

    private static SnapshotEnvelope Snapshot(int empty, string status = "available", int? occupied = null, bool missing = false) => new()
    {
        StateHash = "source",
        State = new Dictionary<string, JsonElement>
        {
            ["player"] = JsonSerializer.SerializeToElement(new
            {
                location_id = new { status = "available", value = "Farm" },
                tile_x = new { status = "available", value = 0 },
                tile_y = new { status = "available", value = 1 },
                inventory_capacity = missing ? null : new { status, value = new { max_items = 12, empty_slots = empty,
                    has_empty_slot = empty > 0, occupied_item_stacks = occupied ?? 12 - empty } }
            }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }),
            ["locations"] = JsonSerializer.SerializeToElement(new
            {
                collision_grid = new { status = "available", value = new { location_id = "Farm",
                    width = 12, height = 12, notable_tiles = Array.Empty<object>() } },
                route_connectors = new { status = "available", value = new { location_id = "Farm",
                    connectors = new[] { new { kind = "warp", tile_x = 3, tile_y = 12, target_location = "Town",
                        target_x = 64, target_y = 15, resolved = true } } } }
            })
        }
    };

    private static DailyPlanCompileRequest Request(params PolicyEventCandidatePrediction[] rows) =>
        new() { StateHash = "source", RankedEventCandidates = rows, UseJointCalendar = true };

    private static PolicyEventCandidatePrediction Exit()
    {
        var exit = DailyPlanPrimaryGoalTests.Connector("exit", "mail.process_letter", 5);
        exit.LocationId = "Farm";
        exit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        return exit;
    }

    private static PolicyEventCandidatePrediction Pickup(int rank)
    {
        var pickup = Work("pickup" + rank, rank, 4);
        pickup.Kind = "collect_spawned_object";
        pickup.OptionId = "foraging.collect_spawned_objects";
        pickup.QualifiedItemId = "(O)402";
        pickup.ExpectedEffect = $"spawned_object_stand_tile={rank},{rank - 1};qualified_item_id=(O)402";
        return pickup;
    }

    internal static PolicyEventCandidatePrediction Cast(int rank)
    {
        var row = Work("cast" + rank, rank, 43);
        row.Kind = "catch_fish";
        row.OptionId = "fishing.catch_fish";
        row.Parameters =
        [
            new() { Name = "route_distance_tiles", Value = "3" },
            new() { Name = "bobber_tile_x", Value = "5" },
            new() { Name = "bobber_tile_y", Value = "6" },
            new() { Name = "rod_slot_index", Value = "8" },
            new() { Name = "rule_key", Value = "test" },
            new() { Name = "outcome_distribution_complete", Value = "true" },
            new() { Name = "outcome_distribution_json", Value = "[{}]" },
            new() { Name = "possible_qualified_item_ids_json", Value = "[\"(O)145\"]" }
        ];
        return row;
    }
}
