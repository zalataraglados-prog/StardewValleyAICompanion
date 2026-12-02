using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed partial class CandidateOptionAvailabilityEvaluatorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeSaveRecoveryOnlyEscapesThroughProvenHomeIngress(bool eastLandingSafe)
    {
        var snapshot = IngressRecoverySnapshot("Farm", eastLandingSafe);
        var candidate = RecoveryIngressCandidate(snapshot);

        Assert.Equal(eastLandingSafe, candidate.Available);
        if (!eastLandingSafe)
        {
            Assert.Contains("connector_start_segment_unreachable", candidate.BlockReasons);
            return;
        }

        Assert.Equal("recovery:native_save_boundary", candidate.CandidateId);
        Assert.Contains(candidate.Parameters, p => p.Name == "expected_target_location" && p.Value == "Forest");
        Assert.Contains(candidate.Parameters, p => p.Name == NativeSaveIngressDetour.WaypointParameter && p.Value == "BusStop");

        var ranked = new PolicyEventCandidatePrediction
        {
            OptionId = "recovery.stabilize_day", CandidateId = candidate.CandidateId,
            Kind = candidate.Kind, Rank = 1, TimelineStatus = "ready_now",
            LocationId = candidate.LocationId, TileX = candidate.TileX, TileY = candidate.TileY,
            EstimatedTicks = candidate.EstimatedTicks, Parameters = candidate.Parameters
        };
        var plan = new DailyPlanCompiler().Compile([ranked], snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.traverse_connector", Assert.Single(queue.Items).OptionId);

        var progress = new NativeSaveIngressRecovery();
        var ranking = new JsonObject { ["ranked_event_candidates"] = JsonSerializer.SerializeToNode(new[] { ranked }) };
        var pending = JsonSerializer.SerializeToNode(queue)!.AsObject();
        var blocked = (JsonObject)pending.DeepClone();
        blocked["status"] = "blocked";
        progress.Observe("2:spring:25", ranking, blocked);
        Assert.Null(progress.Detour);
        progress.Observe("2:spring:25", ranking, pending);
        progress.Refresh("2:spring:25", "Forest");
        Assert.Equal(new NativeSaveIngressDetour("Farm", "BusStop"), progress.Detour);
        progress.Refresh("2:spring:25", "BusStop");
        Assert.Null(progress.Detour);
        progress.Observe("2:spring:25", ranking, pending);
        progress.Refresh("2:spring:26", "Forest");
        Assert.Null(progress.Detour);
    }

    [Theory]
    [InlineData("Forest", "Town", false)]
    [InlineData("Town", "BusStop", false)]
    [InlineData("BusStop", "Farm", false)]
    [InlineData("Forest", "", true)]
    public void NativeSaveIngressDetourDoesNotTurnBackThroughTheBlockedOrigin(
        string current, string next, bool routeBlocked)
    {
        var snapshot = IngressRecoverySnapshot(current, eastLandingSafe: true, blockRoute: routeBlocked);
        var candidate = RecoveryIngressCandidate(snapshot, new NativeSaveIngressDetour("Farm", "BusStop"));

        Assert.Equal(!routeBlocked, candidate.Available);
        if (!routeBlocked)
            Assert.Contains(candidate.Parameters, p => p.Name == "expected_target_location" && p.Value == next);
    }

    private static EventCandidate RecoveryIngressCandidate(SnapshotEnvelope snapshot, NativeSaveIngressDetour? detour = null)
    {
        var parameters = new List<SmallModelActionParameter>
        {
            Parameter("control_plane.native_save_boundary", "true")
        };
        if (detour is not null)
        {
            parameters.Add(Parameter(NativeSaveIngressDetour.OriginParameter, detour.Origin));
            parameters.Add(Parameter(NativeSaveIngressDetour.WaypointParameter, detour.Waypoint));
        }

        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot, [Candidate("recovery.stabilize_day", parameters.ToArray())], includeExecutorCalibrationOptions: true);
        var option = Assert.Single(availability.Options);
        Assert.True(option.EventCandidates.Length == 1, string.Join(";", option.BlockingReasons));
        return Assert.Single(option.EventCandidates);
    }

    private static SnapshotEnvelope IngressRecoverySnapshot(string location, bool eastLandingSafe, bool blockRoute = false)
    {
        static object Field(object value) => new { value, status = "available" };
        var routes = new (string Kind, string From, int X, int Y, string To, int ArrivalX, int ArrivalY)[]
        {
            ("building_door", "Farm", 9, 4, "FarmHouse", 3, 9),
            ("warp", "Farm", 1, 12, "Forest", 1, 1),
            ("warp", "Farm", 12, 4, "BusStop", 1, 4),
            ("warp", "Forest", 1, 0, "Farm", 1, 11),
            ("warp", "Forest", 12, 4, "Town", 1, 4),
            ("warp", "Town", 1, 11, "Forest", 10, 4),
            ("warp", "Town", 0, 5, "BusStop", 10, 5),
            ("warp", "BusStop", 0, 4, "Farm", eastLandingSafe ? 10 : 2, 4)
        };
        var graph = routes.Select(r => new
        {
            kind = r.Kind, from_location = r.From, from_x = r.X, from_y = r.Y,
            target_location = r.To, target_x = r.ArrivalX, target_y = r.ArrivalY, resolved = true
        });
        var connectors = routes.Where(r => r.From == location).Select(r => new
        {
            kind = r.Kind, tile_x = r.X, tile_y = r.Y, target_location = r.To,
            target_x = r.ArrivalX, target_y = r.ArrivalY, resolved = true,
            stand_tile_x = r.Kind == "building_door" ? (int?)r.X : null,
            stand_tile_y = r.Kind == "building_door" ? (int?)(r.Y + 1) : null
        });
        var walls = Enumerable.Range(0, 12).Where(_ => location == "Farm" || blockRoute)
            .Select(y => new { tile_x = 5, tile_y = y, collision_blocked = true });
        var state = JsonSerializer.SerializeToNode(RecoverySnapshot(
            time: 1710, menuOpen: false, currentLocationIsHome: false,
            playerTileX: 1, playerTileY: location == "Farm" ? 11 : 4).State)!.AsObject();
        state["player"]!["location_id"]!["value"] = location;
        state["current_location"]!["home_context"]!["value"]!["current_location_id"] = location;
        state["locations"] = JsonSerializer.SerializeToNode(new
        {
            collision_grid = Field(new { location_id = location, width = 12, height = 12, notable_tiles = walls }),
            route_graph = Field(new { edges = graph }),
            route_connectors = Field(new { location_id = location, connectors }),
            route_gate_context = Field(new { location_id = location, action_gates = Array.Empty<object>() }),
            route_action_branch_coverage = Field(new { rows = Array.Empty<object>() })
        });
        return Snapshot(state.ToJsonString());
    }
}
