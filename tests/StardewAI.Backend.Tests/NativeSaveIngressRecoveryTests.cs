using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed class NativeSaveIngressRecoveryTests
{
    [Fact]
    public void OnlyAPendingNativeDetourPersistsAndClearsAtTheWaypointOrNewDay()
    {
        var progress = new NativeSaveIngressRecovery();
        var ranking = JsonNode.Parse("""
            {"ranked_event_candidates":[{
              "option_id":"recovery.stabilize_day","candidate_id":"recovery:native_save_boundary",
              "parameters":[
                {"name":"control_plane.native_save_ingress_origin","value":"Farm"},
                {"name":"control_plane.native_save_ingress_waypoint","value":"BusStop"}]
            }]}
            """)!.AsObject();
        var queue = JsonNode.Parse("""
            {"status":"blocked","items":[{"option_id":"executor.traverse_connector"}]}
            """)!.AsObject();

        progress.Observe("2:spring:25", ranking, queue);
        Assert.Null(progress.Detour);
        queue["status"] = "pending";
        progress.Observe("2:spring:25", ranking, queue);
        progress.Refresh("2:spring:25", "Forest");
        Assert.Equal(new NativeSaveIngressDetour("Farm", "BusStop"), progress.Detour);
        progress.Refresh("2:spring:25", "BusStop");
        Assert.Null(progress.Detour);
        progress.Observe("2:spring:25", ranking, queue);
        progress.Refresh("2:spring:26", "Forest");
        Assert.Null(progress.Detour);
    }
}
