using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using static StardewAI.Core.Tests.DailyPlanJointCalendarTests;

namespace StardewAI.Core.Tests;

public sealed class DailyPlanCatchCapacityTests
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
