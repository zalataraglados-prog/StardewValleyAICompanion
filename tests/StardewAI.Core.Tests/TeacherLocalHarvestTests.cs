using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class TeacherLocalHarvestTests
{
    [Theory]
    [InlineData("ripe", 1)]
    [InlineData("different_crop", 1)]
    [InlineData("regrow", 1)]
    [InlineData("scythe", 1)]
    [InlineData("unresolved", 0)]
    [InlineData("ambiguous_farm", 0)]
    [InlineData("ambiguous_local", 0)]
    [InlineData("unreachable", 0)]
    [InlineData("full", 0)]
    [InlineData("unripe", 0)]
    [InlineData("dead", 0)]
    [InlineData("forage", 0)]
    [InlineData("wrong_map", 0)]
    [InlineData("wrong_save", 0)]
    [InlineData("active_owner", 0)]
    [InlineData("stale", 0)]
    [InlineData("menu", 0)]
    [InlineData("missing_local", 0)]
    [InlineData("remote_only", 0)]
    [InlineData("mismatch", 0)]
    [InlineData("exclusive", 0)]
    [InlineData("normal_policy", 0)]
    [InlineData("explicit_other", 0)]
    public void OnlyLocalUnownedRipeCropsReachAutonomousTeacher(string scenario, int expected)
    {
        var (snapshot, ledger) = Frame(scenario);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var options = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot,
            scenario == "explicit_other" ? ["inventory.transfer_item"] : [], ledger,
            planDayClose: true, prepareLocalHarvest: scenario != "normal_policy");
        Assert.DoesNotContain("farm.maintain_crops", evaluator.DefaultAutonomousRuntimeOptionIds());
        var rows = new EventCandidateRanker().Rank(new(), options, "grandpa.maximum_21")
            .Where(r => r.OptionId == "farm.maintain_crops").ToArray();
        Assert.Equal(expected, rows.Length);
        Assert.All(rows, r =>
        {
            Assert.Equal("harvest:Farm:4,7", r.CandidateId);
            Assert.True(r.AllowedNow);
            Assert.True(r.AllowedToday);
        });
    }

    [Fact]
    public void PlantingAndHarvestShareOneEntryWithoutImportingUnrelatedMechanicalActions()
    {
        var (snapshot, ledger) = Frame("ripe");
        var options = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            snapshot, [], ledger, prepareLocalPlanting: true, planDayClose: true, prepareLocalHarvest: true);
        var support = Assert.Single(options.Options, row => row.OptionId == "farm.maintain_crops");
        Assert.Single(support.EventCandidates, row => row.Kind == "harvest_crop_tile");
        Assert.Contains(support.EventCandidates, row => row.Kind == "plant_seed_tile");
        Assert.All(support.EventCandidates, row => Assert.True(row.Kind is "plant_seed_tile" or "harvest_crop_tile"));
    }

    private static (SnapshotEnvelope, StrategyCommitmentLedger) Frame(string scenario)
    {
        var (snapshot, ledger) = TeacherLocalPlantingFixture.Source(scenario);
        var state = JsonSerializer.SerializeToNode(snapshot.State)!;
        if (scenario == "exclusive") state["time"]!["time"]!["value"] = 2400;
        var player = state["player"]!;
        if (scenario == "wrong_map") player["location_id"]!["value"] = "FarmHouse";
        var full = scenario == "full";
        player["inventory_capacity"] = JsonSerializer.SerializeToNode(new { status = "available",
            value = new { max_items = 12, occupied_item_stacks = full ? 12 : 11,
                empty_slots = full ? 0 : 1, has_empty_slot = !full } });
        var bag = player["inventory"]!["value"]!.AsArray();
        for (var i = 0; i < (full ? 12 : 11); i++)
            if (i != 2) bag.Add(new { slot_index = i, qualified_item_id = "(T)Axe", stack = 1, maximum_stack_size = 1 });
        var (seed, item) = scenario == "different_crop" ? ("474", "190") : ("472", "24");
        var crop = JsonSerializer.SerializeToNode(new
        {
            location_id = "Farm", tile_x = 4, tile_y = scenario == "unreachable" ? 999 : 7, ready_for_harvest = scenario != "unripe",
            dead = scenario == "dead", forage_crop = scenario == "forage", is_garden_pot = false,
            harvest_item_id = item, harvest_item_qualified_id = "(O)" + item, harvest_source_seed_id = seed,
            harvest_item_projection_status = "exact_from_live_index_of_harvest",
            harvest_outcome_resolved = scenario != "unresolved",
            harvest_method = scenario == "scythe" ? "Scythe" : "Grab", harvest_min_stack = 1, harvest_max_stack = 1,
            regrow_days = scenario == "regrow" ? 4 : -1
        })!;
        state["farm"]!["crops"]!["value"]!.AsArray().Add(crop.DeepClone());
        if (scenario == "ambiguous_farm") state["farm"]!["crops"]!["value"]!.AsArray().Add(crop.DeepClone());
        if (scenario == "mismatch") crop["harvest_source_seed_id"] = "other";
        var local = state["current_location"]!["crops"]!;
        if (scenario == "ambiguous_local") local["value"]!.AsArray().Add(crop.DeepClone());
        if (scenario == "missing_local") local["status"] = "unavailable";
        if (scenario != "remote_only") local["value"]!.AsArray().Add(crop);
        foreach (var pair in state.AsObject()) snapshot.State[pair.Key] = JsonSerializer.SerializeToElement(pair.Value);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        if (scenario != "stale") ledger.SourceStateHash = snapshot.StateHash;
        return (snapshot, ledger);
    }
}
