using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed partial class StoragePlacementMainlineTests
{
    private static SnapshotEnvelope TeacherPlacementSnapshot(string map, string change = "", bool menu = false)
    {
        var snapshot = Snapshot(includeRemoteLocation: true, menuOpen: menu, map: map);
        var player = snapshot.State["player"].Deserialize<JsonObject>()!;
        var row = player["storage_placement"]!["value"]!["rows"]![0]!;
        var here = row["locations"]![0]!;
        here["location_runtime_type"] = map == "Farm" && change != "wrongType"
            ? "StardewValley.Farm" : "StardewValley.Locations." + map;
        if (change == "notCurrent") here["location_is_current"] = false;
        if (change == "global") row["global_inventory_id"] = "Junimo";
        var farmers = new[] { new { player_id = "-17" }, new { player_id = "31" } };
        if (change != "missing")
            player["multiplayer_runtime"] = JsonSerializer.SerializeToNode(new
            {
                status = "available",
                value = new
                {
                    context_is_main_player = true, context_is_multiplayer = change == "multiplayer",
                    game_is_server = false, original_server_active = change == "server",
                    local_player_id = change == "mismatch" ? "31" : "-17",
                    farmers = farmers.Take(change == "offline" ? 2 : 1)
                }
            });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    [Theory]
    [InlineData("Forest", "")]
    [InlineData("FarmHouse", "")]
    [InlineData("Town", "")]
    [InlineData("Farm", "wrongType")]
    [InlineData("Farm", "notCurrent")]
    [InlineData("Farm", "missing")]
    [InlineData("Farm", "mismatch")]
    [InlineData("Farm", "server")]
    [InlineData("Farm", "multiplayer")]
    [InlineData("Farm", "offline")]
    [InlineData("Farm", "global")]
    public void TeacherDoesNotCountAnUnusablePlacementAsStorageSupport(string map, string change)
    {
        var snapshot = TeacherPlacementSnapshot(map, change);
        snapshot.State["farm"] = StorageCraftingMainlineTests.Snapshot().State["farm"];
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var ledger = Ledger(3);
        var autonomous = evaluator.EvaluateForAutonomousRuntimePlanning(snapshot, [], ledger, prepareStorage: true);
        Assert.DoesNotContain(autonomous.Options.SelectMany(o => o.EventCandidates),
            c => c.Kind == "place_storage_item");
        if (change == "")
        {
            var direct = evaluator.Evaluate(snapshot, new[] { "farm.process_machines" }, includeExecutorCalibrationOptions: true, ledger);
            Assert.Contains(direct.Options.SelectMany(o => o.EventCandidates),
                c => c.Kind == "place_storage_item" && c.Available && c.LocationId == map);
        }
    }
}
