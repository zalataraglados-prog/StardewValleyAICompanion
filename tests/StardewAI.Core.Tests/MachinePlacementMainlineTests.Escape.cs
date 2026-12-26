using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class MachinePlacementMainlineTests
{
    [Theory]
    [InlineData("ordinary", false, 6, 4)]
    [InlineData("ordinary", true, 5, 5)]
    [InlineData("bound", true, 5, 5)]
    [InlineData("relocation", true, 5, 5)]
    public void PlacementEscapeKeepsTargetAndChoosesSafeSide(string mode, bool sealedNorth, int x, int y)
    {
        var s = Approach(sealedNorth);
        var ledger = EscapeLedger(mode, s);
        var candidate = Placement(s, ledger);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal(6, candidate.TileX);
        Assert.Equal(5, candidate.TileY);
        Assert.Equal(x.ToString(), Parameter(candidate.Parameters, "stand_tile_x"));
        Assert.Equal(y.ToString(), Parameter(candidate.Parameters, "stand_tile_y"));
        if (mode == "bound")
            Assert.Equal("machine-support:money:keg", Parameter(candidate.Parameters, "machine_support_intent_id"));
        if (mode == "relocation")
            Assert.Equal("layout", Parameter(candidate.Parameters, "relocation_intent_id"));
        var planned = PlacementPlan(s, ledger);
        var queue = new ActionQueueCompiler().Compile(planned, s, ledger);
        Assert.Equal(new[] { "executor.move_to_tile", "executor.place_machine" }, queue.Items.Select(i => i.OptionId));
        Assert.Equal("pending", queue.Status);
    }

    [Theory]
    [InlineData("ordinary")]
    [InlineData("bound")]
    [InlineData("relocation")]
    public void PlacementEscapeSkipsSealedTargetOnlyWhenNotBound(string mode)
    {
        var s = Approach(true, isolateAll: true);
        var candidate = Placement(s, EscapeLedger(mode, s));
        Assert.False(candidate.Available);
        var fallback = Approach(true, isolateAll: true, alternative: true);
        var other = Placement(fallback, EscapeLedger(mode, fallback));
        Assert.Equal(mode == "ordinary", other.Available);
        if (other.Available)
        {
            Assert.Equal(6, other.TileX);
            Assert.Equal(4, other.TileY);
            Assert.Equal("5", Parameter(other.Parameters, "stand_tile_y"));
        }
    }

    [Fact]
    public void PlacementEscapeRejectsOldSideOnRecompile()
    {
        var initial = Approach(false);
        var ledger = Ledger(3);
        var plan = PlacementPlan(initial, ledger);
        var changed = Approach(true);
        plan.StateHash = changed.StateHash;
        var queue = new ActionQueueCompiler().Compile(plan, changed, ledger);
        Assert.Contains("place_machine_would_seal_stand",
            queue.Items.Single(i => i.OptionId == "executor.place_machine").BlockingReasons);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PlacementEscapeChecksCurrentStandAfterApproach(bool plannedWest, bool sealedNorth)
    {
        var initial = Approach(plannedWest);
        var ledger = Ledger(3);
        var plan = PlacementPlan(initial, ledger);
        var queue = new ActionQueueCompiler().Compile(plan, initial, ledger);
        Assert.Equal("pending", queue.Status);
        var item = queue.Items.Single(i => i.OptionId == "executor.place_machine");
        Assert.Equal(plannedWest ? "5" : "6", Parameter(item.NormalizedCommand.Parameters, "stand_tile_x"));
        var fresh = Approach(sealedNorth, moved: true);
        var ready = new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, fresh.StateHash, fresh);
        Assert.Equal(!sealedNorth, ready.Ready);
        if (sealedNorth)
            Assert.Contains("place_machine_would_seal_stand", ready.BlockingReasons);
    }

    [Theory]
    [InlineData("passable_exit")]
    [InlineData("passable_placement")]
    [InlineData("existing_tree")]
    public void PlacementEscapeDoesNotInventANewBlocker(string control)
    {
        var s = Approach(true, moved: true);
        if (control == "passable_exit")
        {
            var locations = JsonNode.Parse(s.State["locations"].GetRawText())!;
            var north = locations["collision_grid"]!["value"]!["notable_tiles"]![2]!;
            north["collision_blocked"] = false;
            north["action"] = "Passable";
            s.State["locations"] = JsonSerializer.SerializeToElement(locations);
        }
        else
        {
            var player = JsonNode.Parse(s.State["player"].GetRawText())!;
            var location = player["machine_placement"]!["value"]!["rows"]![0]!["locations"]![0]!;
            if (control == "passable_placement")
                location["placement_blocks_movement"] = false;
            else
                location["native_tapper_targets"] = JsonSerializer.SerializeToNode(new[] { new { tile_x = 6, tile_y = 5 } });
            s.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var ledger = Ledger(3);
        var queue = new ActionQueueCompiler().Compile(PlacementPlan(s, ledger), s, ledger);
        var item = queue.Items.Single(i => i.OptionId == "executor.place_machine");
        Assert.Equal("4", Parameter(item.NormalizedCommand.Parameters, "stand_tile_y"));
        Assert.Equal("pending", queue.Status);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, s.StateHash, s).Ready);
    }

    [Fact]
    public void PlacementEscapeRevalidatesExactSiteOnArrivalButKeepsRecompileFingerprint()
    {
        var initial = Approach(false);
        var ledger = Ledger(3);
        var plan = PlacementPlan(initial, ledger);
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(plan, initial, ledger);
        var item = queue.Items.Single(i => i.OptionId == "executor.place_machine");
        var fresh = Approach(false, moved: true);
        var player = JsonNode.Parse(fresh.State["player"].GetRawText())!;
        player["machine_placement"]!["value"]!["static_projection_fingerprint"] = "unrelated-layout-change";
        fresh.State["player"] = JsonSerializer.SerializeToElement(player);
        fresh.StateHash = SnapshotHash.ComputeStateHash(fresh.State);
        var ready = new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, fresh.StateHash, fresh);
        Assert.True(ready.Ready, string.Join(";", ready.BlockingReasons));

        plan.StateHash = fresh.StateHash;
        var recompiled = compiler.Compile(plan, fresh, ledger);
        Assert.Contains("place_machine_projection_fingerprint_drifted",
            recompiled.Items.Single(i => i.OptionId == "executor.place_machine").BlockingReasons);
    }

    private static StrategyCommitmentLedger EscapeLedger(string mode, SnapshotEnvelope s)
    {
        if (mode == "bound")
            return BoundSupport(s, 6);
        var ledger = Ledger(3);
        if (mode == "relocation")
            ledger.MachineRelocationIntents = [new()
            {
                IntentId = "layout", Revision = 1, Status = StrategyCommitmentStatuses.Active,
                SourceDecisionId = "recovered", SourceStateHash = "source-state",
                QualifiedItemId = "(BC)12", ItemId = "12", SourceLocationId = "FarmHouse",
                SourceTileX = 15, SourceTileY = 5, TargetLocationId = "FarmHouse",
                TargetTileX = 6, TargetTileY = 5, MachinePlacementProjectionFingerprint = "original"
            }];
        return ledger;
    }

    private static EventCandidate Placement(SnapshotEnvelope s, StrategyCommitmentLedger ledger)
    {
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["farm.process_machines"], true, ledger);
        return Assert.Single(options.Options.Single().EventCandidates, c => c.Kind == "place_machine_item");
    }

    private static SmallModelPlanEnvelope PlacementPlan(SnapshotEnvelope s, StrategyCommitmentLedger ledger)
    {
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["farm.process_machines"], true, ledger);
        var ranked = Assert.Single(new EventCandidateRanker().Rank(new(), options), c => c.Kind == "place_machine_item");
        return new DailyPlanCompiler().Compile([ranked], s.StateHash);
    }

    private static SnapshotEnvelope Approach(bool sealedNorth, bool moved = false, bool isolateAll = false, bool alternative = false)
    {
        // Start on the legal target. The northern stand is reachable *before* placement in both cases.
        var s = Snapshot(6, 6);
        var player = JsonNode.Parse(s.State["player"].GetRawText())!;
        if (moved)
            player["tile_y"]!["value"] = 4;
        if (alternative)
            player["machine_placement"]!["value"]!["rows"]![0]!["locations"]![0]!["static_legal_tile_ranges"]!
                .AsArray().Add(new JsonObject { ["y"] = 4, ["start_x"] = 6, ["end_x"] = 6 });
        var locations = JsonNode.Parse(s.State["locations"].GetRawText())!;
        var blocks = new List<(int X, int Y)> { (5, 4), (7, 4) };
        if (sealedNorth) blocks.Add((6, 3));
        if (isolateAll) blocks.AddRange([(4, 5), (8, 5), (5, 6), (7, 6), (6, 7)]);
        locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
            blocks.Select(tile => new { tile_x = tile.X, tile_y = tile.Y, collision_blocked = true }));
        s.State["locations"] = JsonSerializer.SerializeToElement(locations);
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }
}
