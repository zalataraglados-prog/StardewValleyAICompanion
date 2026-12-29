using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    // This is the active walk to another map. Neither waiting nor NPC
    // interaction can be authorized by the point where we re-read the map.
    private static SnapshotEnvelope OutgoingWalk(int npcX, string scenario)
    {
        var frame = ScheduledContactFrame(4, npcX, scenario);
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        var grid = locations["collision_grid"]!["value"]!;
        grid["width"] = 64;
        grid["height"] = 64;
        if (scenario == "blocked")
            grid["notable_tiles"] = JsonSerializer.SerializeToNode(new[] {
                new { tile_x = 22, tile_y = 6, collision_blocked = true } });
        if (scenario == "warp")
            grid["notable_tiles"] = JsonSerializer.SerializeToNode(new[] {
                new { tile_x = 22, tile_y = 6, collision_blocked = false, warp_target = "Town" } });
        if (scenario == "drift") grid["location_id"] = "Town";
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        var entries = npcs["schedules"]!["value"]![0]!["entries"]!.AsArray();
        if (scenario is "transit" or "prior-walk" or "unknown-start")
        {
            entries[0]!["target_location_name"] = scenario == "unknown-start" ? "" : "Farm";
            if (scenario == "prior-walk") entries[0]!["route_count"] = 2;
            entries[1]!["target_location_name"] = "Town";
        }
        else
        {
            entries.RemoveAt(0);
            entries[0]!["target_location_name"] = "Town";
        }
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("outgoing", 41, true)]
    [InlineData("odd", 42, true)]
    [InlineData("transit", 41, true)]
    [InlineData("prior-walk", 41, false)]
    [InlineData("unknown-start", 41, false)]
    [InlineData("one-clock-step", 35, false)]
    [InlineData("stale", 41, false)]
    [InlineData("future", 41, false)]
    [InlineData("closing", 41, false)]
    [InlineData("idle", 41, false)]
    [InlineData("stationary", 41, false)]
    [InlineData("empty", 41, false)]
    [InlineData("blocked", 41, false)]
    [InlineData("warp", 41, false)]
    [InlineData("drift", 41, false)]
    [InlineData("gone", 41, false)]
    public void OutgoingTalkCanOnlyRefreshOnTheQuotedWalk(string scenario, int npcX, bool expected)
    {
        var frame = OutgoingWalk(npcX, scenario);
        var distance = npcX - 5;
        SocialCandidateBuilder.ScheduledStand? Review(bool ordinary, int retries, int reserve, int tiles) =>
            SocialCandidateBuilder.ShorterTalkApproach(frame, "Abigail", "SeedShop", npcX - 1, 6,
                tiles, reserve, retries, allowFirstDeparture: ordinary);
        Assert.Null(SocialCandidateBuilder.CurrentLegStand(frame, "Abigail", "SeedShop"));
        Assert.Null(Review(false, 0, 200, distance));
        Assert.Null(Review(true, 1, 200, distance));
        Assert.Null(Review(true, 0, 0, distance));
        Assert.Null(Review(true, 0, 200, distance + 1));
        var point = Review(true, 0, 200, distance);
        Assert.Equal(expected, point is not null);
        if (point is null) return;
        Assert.StartsWith("review:", point.Leg);
        Assert.Equal((22, 6, 18), (point.X, point.Y, point.Distance));
        Assert.Equal(distance, point.Distance + (npcX - 1 - point.X));
    }

    [Fact]
    public void EqualLengthWalksChooseTheCentralReviewTile()
    {
        var frame = OutgoingWalk(41, "diagonal");
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["social_interaction"]!["value"]![0]!["tile_y"] = 14;
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var point = Assert.IsType<SocialCandidateBuilder.ScheduledStand>(
            SocialCandidateBuilder.ShorterTalkApproach(frame, "Abigail", "SeedShop", 40, 14, 44,
                200, 0, allowFirstDeparture: true));
        Assert.Equal((22, 10, 22), (point.X, point.Y, point.Distance));
    }

    [Theory]
    [InlineData("same", true)]
    [InlineData("outgoing", true)]
    [InlineData("first", true)]
    [InlineData("future", false)]
    [InlineData("idle", false)]
    [InlineData("stale", false)]
    [InlineData("crossing", false)]
    [InlineData("short", false)]
    [InlineData("closing", false)]
    public async Task OrdinaryTalkMayStageOnlyTheWalk(string scenario, bool stage)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var outgoing = scenario == "outgoing";
        var before = outgoing ? OutgoingWalk(41, scenario) :
            ScheduledContactFrame(4, scenario == "short" ? 6 : 12, scenario);
        if (scenario is "first" or "future")
        {
            var npcs = before.State["npcs"].Deserialize<JsonObject>()!;
            npcs["schedules"]!["value"]![0]!["entries"]!.AsArray().RemoveAt(0);
            before.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
            before.StateHash = SnapshotHash.ComputeStateHash(before.State);
        }
        var after = outgoing ? ScheduledContactFrame(22, 41) :
            ScheduledContactFrame(stage ? 6 : scenario == "short" ? 5 : 11, scenario == "short" ? 6 : 12);
        var store = app.Services.GetRequiredService<StateStore>();
        foreach (var frame in new[] { before, after }) store.Snapshots[frame.StateHash] = frame;
        var (_, plan, queue, ranking) = await ContactPlan(http, before, null);
        var original = queue["items"]![0]!.AsObject();
        Assert.Equal("executor.move_to_tile", (string?)original["option_id"]);
        var root = Directory.CreateTempSubdirectory("ordinary-contact-");
        try
        {
            var options = new LiveTrainingOptions
            {
                BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
                RunId = "arrival", SaveIsolationPath = "isolated", UseDailyPlan = true, MaxQueueItemAttempts = 1,
                ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true, SkipTraining = true,
                Goal = "grandpa_max_score_year3", UseProductExecutor = true, UseManagedCropTeacher = true,
                ManifestPath = Path.Combine(root.FullName, "manifest.json"),
                SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
            };
            Directory.CreateDirectory(options.SnapshotDir);
            string Write(string name, JsonObject value)
            {
                var path = Path.Combine(root.FullName, name + ".json");
                File.WriteAllText(path, value.ToJsonString());
                return path;
            }
            var initial = JsonSerializer.SerializeToNode(before)!.AsObject();
            var beforePath = Write("before", initial);
            var queuePath = Write("queue", queue);
            using var transport = new ApproachTransport(app.Server.CreateHandler(), options, before, after, after);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)method.Invoke(null, new object?[] {
                client, client, options, 1, beforePath, initial, queue, before.StateHash, (string)queue["queue_id"]!,
                Write("plan", plan), Write("ranking", ranking), queuePath, beforePath, before.StateHash, "", -1,
                queuePath, null, new List<JsonObject>(), true, options.BridgeSnapshotUrl, null })!;
            var request = Assert.Single(transport.Requests);
            Assert.Equal("executor.move_to_tile", request.OptionId);
            Assert.False((bool?)result["objective_continuation_completed"]);
            Assert.False((bool?)result["selected_queue_decision_complete"]);
            var leg = result["step_results"]![0]!["scheduled_contact_leg"];
            Assert.Equal(stage, leg is not null);
            if (!stage)
            {
                Assert.Equal((string?)original["queue_item_id"], request.QueueItemId);
                return;
            }
            Assert.False((bool?)result["selected_queue_candidate_completed"]);
            Assert.True((bool?)result["selected_queue_redecision_required"]);
            Assert.Null(result["objective_continuation"]);
            Assert.Equal(outgoing ? 22 : 6, request.TargetTileX);
            if (outgoing) Assert.StartsWith("review:", (string?)leg);
            Assert.Equal(6, request.TargetTileY);
            var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(options.SnapshotDir, "scheduled-walk-0001-queue.json")))!;
            Assert.Equal(request.QueueId, (string?)saved["queue_id"]);
            Assert.Equal(request.QueueItemId, (string?)Assert.Single(saved["items"]!.AsArray())!["queue_item_id"]);
            Assert.Equal("executor.social_interact", (string?)queue["items"]![1]!["option_id"]);
        }
        finally { root.Delete(true); }
    }
}
