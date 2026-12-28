using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static void VerifyStagedSelection(
        (JsonObject Plan, JsonObject Queue, JsonObject Evidence, bool Released) dispatch,
        SelectedQueueCandidateLock selected, SnapshotEnvelope source)
    {
        var owner = typeof(CropTeacherManagedSeedOwner);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var plan = dispatch.Plan.Deserialize<SmallModelPlanEnvelope>()!;
        var availability = dispatch.Evidence["availability"]!.Deserialize<OptionAvailabilityEnvelope>()!;
        var rows = new EventCandidateRanker().Rank(new(), availability, plan.GoalId);
        var materialized = JsonSerializer.SerializeToNode(rows)!.AsArray();
        var views = ((SmallModelPlanEnvelope Plan, JsonObject Queue))owner.GetMethod("SharedRetryWaitSelectionViews", flags)!
            .Invoke(null, [plan, dispatch.Queue, materialized, selected, source])!;
        var bound = Assert.IsType<SelectedQueueCandidateLock>(owner.GetMethod("SelectCompiledSharedSourceObjectiveCore", flags)!
            .Invoke(null, [views.Plan, views.Queue, materialized, selected, true]));
        Assert.True(JsonNode.DeepEquals(bound.ObjectiveContinuation,
            QueueReplanFilter.ReadObjectiveContinuation(dispatch.Queue["items"]![0]!.AsObject())));
    }

    private static SnapshotEnvelope ScheduledContactFrame(int playerX, int npcX, string change = "")
    {
        const int now = 940;
        var frame = IntroductionRoute(now);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        void Edit(string section, Action<JsonObject> edit)
        {
            var node = frame.State[section].Deserialize<JsonObject>()!;
            edit(node);
            frame.State[section] = JsonSerializer.SerializeToElement(node);
        }
        Edit("player", p =>
        {
            p["location_id"]!["value"] = "SeedShop";
            p["tile_x"]!["value"] = playerX;
        });
        Edit("time", t => t["total_days"] = Field(1));
        Edit("current_location", c =>
        {
            c["home_context"]!["value"]!["current_location_id"] = "SeedShop";
            c["map"] = Field(new { location_id = "SeedShop", width = 64, height = 64 });
        });
        Edit("locations", l =>
        {
            var grid = l["collision_grid"]!["value"]!;
            l["route_action_branch_coverage"]!["value"]!["location_id"] = "SeedShop";
            grid["location_id"] = "SeedShop";
            if (change == "wall")
                grid["notable_tiles"] = JsonSerializer.SerializeToNode(new[]
                {
                    new { tile_x = 6, tile_y = 6, collision_blocked = true }
                });
            l["route_connectors"] = Field(new { location_id = "SeedShop", connectors = new[]
            {
                new { kind = "warp", tile_x = 3, tile_y = 10, target_location = "Town", target_x = 46, target_y = 7, resolved = true }
            } });
        });
        Edit("npcs", n =>
        {
            var npc = n["social_interaction"]!["value"]![0]!;
            npc["tile_x"] = npcX;
            npc["schedule_key"] = "weekday";
            npc["follow_schedule"] = true;
            npc["ignore_schedule_today"] = false;
            npc["has_controller"] = change != "idle" && npcX != 7;
            npc["is_busy"] = change != "stationary" && npcX != 7;
            if (change == "gone") npc["current_instance_loaded"] = false;
            if (change == "denied") npc["can_socialize"] = false;
            n["schedule_catalog"] = Field(new { current_selection_context = new
            {
                capture_total_days = 1, game_time = change == "stale" ? 930 : now, real_milliseconds_per_game_ten_minutes = 7000
            } });
            object Leg(int time, string map, int x, int count) => new
            {
                time, target_location_name = map, target_tile_x = x, target_tile_y = 6, facing_direction = 2,
                route_count = count, adjacent_route_pixel_distance = Math.Max(0, count - 1) * 64
            };
            n["schedules"] = Field(new[] { new
            {
                name = "Abigail", schedule_key = "weekday", follow_schedule = true, ignore_schedule_today = false,
                schedule_loaded = true, entries = new[]
                {
                    Leg(800, change == "crossing" ? "Town" : "SeedShop", 16, 0),
                    Leg(change == "future" ? 950 : 930, "SeedShop", change == "changed" ? 8 : 7,
                        change == "empty" ? 0 : npcX - 7),
                    Leg(change == "closing" ? 950 : 1200, "Town", 1, 20)
                }
            } });
        });
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("idle")]
    [InlineData("stationary")]
    [InlineData("stale")]
    [InlineData("crossing")]
    [InlineData("future")]
    [InlineData("empty")]
    [InlineData("gone")]
    public void OnlyCurrentLoadedSameMapMotionSupportsStaging(string change)
    {
        Assert.Null(SocialCandidateBuilder.CurrentLegStand(ScheduledContactFrame(4, 12, change), "Abigail", "SeedShop"));
    }

    [Fact]
    public void ScheduledStandMustBeReachableAndImproveTheOriginalApproach()
    {
        var frame = ScheduledContactFrame(4, 12);
        Assert.Null(SocialCandidateBuilder.ShorterTalkApproach(frame, "Abigail", "SeedShop", 11, 6, 1, 200, 0));
        Assert.Null(SocialCandidateBuilder.ShorterTalkApproach(frame, "Abigail", "SeedShop", 11, 6, 7, 0, 0));
        Assert.Null(SocialCandidateBuilder.ShorterTalkApproach(frame, "Abigail", "SeedShop", 11, 6, 7, 200, 12));
        Assert.Null(SocialCandidateBuilder.ShorterTalkApproach(ScheduledContactFrame(4, 12, "closing"),
            "Abigail", "SeedShop", 11, 6, 7, 200, 0));
        Assert.NotEqual((6, 6), SocialCandidateBuilder.CurrentLegStand(ScheduledContactFrame(4, 12, "wall"),
            "Abigail", "SeedShop") is { } other ? (other.X, other.Y) : default);
    }

    [Theory]
    [InlineData("arrives")]
    [InlineData("changed")]
    [InlineData("gone")]
    [InlineData("denied")]
    [InlineData("closing")]
    [InlineData("exhausted")]
    [InlineData("offStand")]
    public async Task ManagedScheduledWalkRequiresFreshContactAndBoundedWait(string change)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        var dir = Directory.CreateTempSubdirectory("managed-leg-");
        options.Root = dir.FullName;
        Directory.CreateDirectory(options.SnapshotDir);
        try
        {
            var store = app.Services.GetRequiredService<StateStore>();
            SnapshotEnvelope Install(SnapshotEnvelope frame) => store.Snapshots[frame.StateHash] = frame;
            var start = Install(IntroductionRoute(630));
            var target = SocialObjective(false);
            target["target_location"] = "SeedShop";
            var selected = await ContactPlan(http, start, target);
            var lease = SelectedQueueDecisionLease.Create(selected.Queue, selected.Ranking);
            target["retry_count"] = "2";
            target["retry_game_time"] = "930";
            var before = Install(ScheduledContactFrame(4, 12));
            var source = Path.Combine(dir.FullName, "before.json");
            File.WriteAllText(source, JsonSerializer.Serialize(before));
            var walk = await ManagedContactRefresh(http, options, before, lease, continuation: target);
            Assert.False(walk.Released);
            Assert.Equal("pending", (string?)walk.Queue["status"]);
            var move = Assert.Single(walk.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.move_to_tile", (string?)move["option_id"]);
            var step = Assert.Single(walk.Plan["steps"]!.AsArray())!;
            Assert.Equal(6, (int)step["target_tile_x"]!);
            Assert.Equal(6, (int)step["target_tile_y"]!);
            Assert.Equal(3, (int)step["estimated_minutes"]!);
            Assert.True(JsonNode.DeepEquals(target, QueueReplanFilter.ReadObjectiveContinuation(move)));
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(move, target, "applied"));
            var retained = lease.CandidateAt(0) with { ObjectiveContinuation = target };
            VerifyStagedSelection(walk, retained, before);

            var after = Install(ScheduledContactFrame(change == "offStand" ? 5 : 6, 10, change));
            if (change == "exhausted") target["retry_count"] = "12";
            var next = await ManagedContactRefresh(http, options, after, lease, continuation: target,
                prior: walk.Evidence, source: source);
            if (change != "arrives")
            {
                Assert.True(next.Released);
                return;
            }
            Assert.False(next.Released);
            VerifyStagedSelection(next, retained, after);
            var wait = Assert.Single(next.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.wait_ticks", (string?)wait["option_id"]);
            var updated = QueueReplanFilter.ReadObjectiveContinuation(wait)!;
            Assert.Equal("3", (string?)updated["retry_count"]);
            Assert.Equal("940", (string?)updated["retry_game_time"]);
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(wait, target, "applied"));
            var duplicate = await ManagedContactRefresh(http, options, after, lease, continuation: updated,
                prior: walk.Evidence, source: source);
            Assert.True(duplicate.Released);
            var ready = Install(ScheduledContactFrame(6, 7));
            var last = await ManagedContactRefresh(http, options, ready, lease, continuation: updated,
                prior: walk.Evidence, source: source);
            Assert.False(last.Released);
            var terminal = Assert.Single(last.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.social_interact", (string?)terminal["option_id"]);
            VerifyManagedContactJournal(terminal, lease.CandidateAt(0), updated);
        }
        finally { dir.Delete(true); }
    }
}
