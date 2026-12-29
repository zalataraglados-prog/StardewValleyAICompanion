using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class StoragePlacementMainlineTests
{
    [Theory]
    [InlineData("allowed", 2)]
    [InlineData("blocked", 3)]
    [InlineData("allowed_elsewhere", 3)]
    [InlineData("no_alternative", 0)]
    [InlineData("wrong_map", 0)]
    [InlineData("wrong_player_tile", 0)]
    [InlineData("old_tick", 0)]
    [InlineData("wrong_item", 0)]
    [InlineData("wrong_slot", 0)]
    [InlineData("missing", 0)]
    [InlineData("duplicate", 0)]
    [InlineData("partial", 0)]
    [InlineData("diagonal", 0)]
    [InlineData("unknown", 0)]
    public void AdjacentStorageProbeBindsToCurrentActorAndNeverAddsStaticTiles(string scenario, int target)
    {
        var snapshot = Snapshot(rangeEndX: scenario == "no_alternative" ? 2 : 3);
        var ledger = Ledger(revision: 3);
        var initial = Evaluate();
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), initial)
            .Where(row => row.CandidateId == initial.Options[0].EventCandidates.Single(c => c.Kind == "place_storage_item").CandidateId)
            .ToArray();
        var oldPlan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var field = player["storage_placement"]!["value"]!;
        var cells = new JsonArray();
        foreach (var (x, y) in new[] { (2, 1), (0, 1), (1, 0), (1, 2) })
            cells.Add(new JsonObject { ["tile_x"] = x, ["tile_y"] = y,
                ["allowed"] = x == 2 ? scenario != "blocked" && scenario != "no_alternative" &&
                    scenario != "allowed_elsewhere" : scenario == "allowed_elsewhere" });
        if (scenario == "partial") cells.RemoveAt(3);
        if (scenario == "diagonal") cells[3]!["tile_x"] = 2;
        if (scenario == "unknown") cells[0]!["allowed"] = null;
        var row = new JsonObject { ["inventory_slot_index"] = scenario == "wrong_slot" ? 5 : 4,
            ["qualified_item_id"] = scenario == "wrong_item" ? "(BC)232" : "(BC)130", ["tiles"] = cells };
        var entries = new JsonArray(row);
        if (scenario == "duplicate") entries.Add(row.DeepClone());
        if (scenario == "missing") entries.Clear();
        field["adjacent_probe"] = new JsonObject
        {
            ["location_id"] = scenario == "wrong_map" ? "Farm" : "FarmHouse",
            ["stand_x"] = scenario == "wrong_player_tile" ? 2 : 1, ["stand_y"] = 1,
            ["tick"] = scenario == "old_tick" ? 0 : 1, ["items"] = entries
        };
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var candidate = Assert.Single(Evaluate().Options[0].EventCandidates.Where(c => c.Kind == "place_storage_item"));
        Assert.Equal(target != 0, candidate.Available);
        if (target != 0) Assert.Equal(target, candidate.TileX);

        // Even if the topology fingerprint has not changed, reject a now-blocked target.
        oldPlan.StateHash = snapshot.StateHash;
        var queue = new ActionQueueCompiler().Compile(oldPlan, snapshot, ledger);
        var place = Assert.Single(queue.Items.Where(x => x.OptionId == "executor.place_storage"));
        Assert.Equal(target == 2 ? "pending" : "blocked", place.Status);
        if (target != 2) Assert.Contains("place_storage_route_safe_layout_drifted", place.BlockingReasons);

        OptionAvailabilityEnvelope Evaluate() => new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot, ["farm.process_machines"], includeExecutorCalibrationOptions: true, ledger);
    }
}
