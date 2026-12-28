using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData(false, 630, true, true, "projected_social_schedule_conflict")]
    [InlineData(true, 630, true, true, "projected_social_schedule_conflict")]
    [InlineData(false, 1500, true, true, "aggregate_route_gate_window_missed")]
    [InlineData(true, 620, true, true, "aggregate_route_gate_window_missed")]
    [InlineData(false, 630, false, true, "projected_social_schedule_conflict")]
    [InlineData(false, 630, true, false, "")]
    public async Task ManagedRouteWindowReleasesOnlyAnAcceptedTrip(
        bool quest, int clock, bool accepted, bool global, string reason)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http, global);
        var dir = Directory.CreateTempSubdirectory("managed-route-window-");
        options.Root = dir.FullName;
        Directory.CreateDirectory(options.SnapshotDir);
        try
        {
            var store = app.Services.GetRequiredService<StateStore>();
            var before = IntroductionRoute(630);
            store.Snapshots[before.StateHash] = before;
            var target = quest ? IntroductionObjective() : SocialObjective(false);
            target["target_location"] = "SeedShop";
            var initial = await ContactPlan(http, before, target);
            var lease = SelectedQueueDecisionLease.Create(initial.Queue, initial.Ranking);
            Assert.Equal("executor.traverse_connector", (string?)initial.Queue["items"]![0]!["option_id"]);
            var after = IntroductionRoute(clock);
            AddDepartureFromShop(after);
            store.Snapshots[after.StateHash] = after;
            var refreshed = await ManagedContactRefresh(http, options, after, lease, continuation: accepted ? target : null);
            Assert.Equal(1, (int?)refreshed.Evidence["selected_candidate_count"]);
            Assert.False((bool?)refreshed.Evidence["native_dispatch_performed"]);
            Assert.False((bool?)refreshed.Evidence["formal_product_training_authorized"]);
            if (reason.Length > 0)
            {
                Assert.Empty(refreshed.Queue["items"]!.AsArray());
                var audit = Assert.Single(refreshed.Queue["candidate_audit"]!.AsArray());
                Assert.Equal(reason, (string?)Assert.Single(audit!["reasons"]!.AsArray()));
            }
            Assert.Equal(accepted && global, refreshed.Released);
            if (!refreshed.Released) return;
            Assert.Equal("route_window_released", (string?)refreshed.Evidence["joint_candidate_disposition"]);
            Assert.False((bool?)refreshed.Evidence["selected_candidate_completed"]);
            Assert.False((bool?)refreshed.Evidence["shared_source_return_required"]);
        }
        finally { dir.Delete(true); }
    }

    private static void AddDepartureFromShop(SnapshotEnvelope frame)
    {
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["schedules"]!["value"] = JsonSerializer.SerializeToNode(new[] { new
        {
            name = "Abigail", schedule_key = "spring", follow_schedule = true, ignore_schedule_today = false,
            schedule_loaded = true, entries = new[] { new { time = 830, target_location_name = "Town" } }
        } });
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
    }
}
