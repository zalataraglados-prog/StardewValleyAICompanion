using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    // Exercise both strict readers with the compiler's terminal, including the
    // cleared active cursor and the single recorded completion used after success.
    private static void VerifyManagedContactJournal(JsonObject terminal,
        SelectedQueueCandidateLock selected, JsonObject objective)
    {
        var queue = new JsonObject { ["items"] = new JsonArray(terminal.DeepClone()) };
        var receipt = new JsonObject
        {
            ["queue_progress_verified"] = true, ["selected_candidate_completed"] = true,
            ["objective_continuation_completed"] = true, ["objective_continuation"] = null,
            ["completed_objective_continuations"] = new JsonArray(objective.DeepClone())
        };
        var reader = typeof(StardewAI.GoalConditionedBootstrap.CropTeacherSharedSourceReturn).Assembly
            .GetType("StardewAI.GoalConditionedBootstrap.NativeExecutionActionSourceReader", true)!
            .GetMethod("VerifyNativeWorkObjectiveContinuation", BindingFlags.Static | BindingFlags.NonPublic)!;
        var completed = typeof(CropTeacherManagedSeedOwner).GetMethod("IsCompletedSharedNativeObjective",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        void VerifyNative() => reader.Invoke(null,
            [queue.Deserialize<ActionQueueEnvelope>()!, JsonSerializer.SerializeToElement(receipt), true]);
        bool VerifyOwner() => (bool)completed.Invoke(null, [queue, receipt, selected])!;
        VerifyNative();
        Assert.True(VerifyOwner());
        Assert.True(JsonNode.DeepEquals(objective, QueueReplanFilter.ReadObjectiveContinuation(terminal)));

        var fields = queue["items"]![0]!["normalized_command"]!["parameters"]!.AsArray();
        var option = Assert.Single(fields, f => (string?)f!["name"] == "continuation.option_id");
        fields.Remove(option);
        Assert.IsType<InvalidDataException>(Assert.Throws<TargetInvocationException>(VerifyNative).InnerException);
        Assert.IsType<InvalidDataException>(Assert.Throws<TargetInvocationException>(() => VerifyOwner()).InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManagedAdjacentTalkOnlyCarriesAnExistingRouteObjective(bool routed)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        var root = Directory.CreateTempSubdirectory("managed-route-proof-");
        options.Root = root.FullName;
        Directory.CreateDirectory(options.SnapshotDir);
        try
        {
            var store = app.Services.GetRequiredService<StateStore>();
            var before = routed ? IntroductionRoute(630) : ContactFrame("talk");
            store.Snapshots[before.StateHash] = before;
            var target = SocialObjective(false);
            target["target_location"] = "SeedShop";
            var selected = await ContactPlan(http, before, routed ? target : null);
            var lease = SelectedQueueDecisionLease.Create(selected.Queue, selected.Ranking);
            var first = selected.Queue["items"]![0]!;
            Assert.Equal(routed ? "executor.traverse_connector" : "executor.social_interact", (string?)first["option_id"]);
            var after = before;
            if (routed)
            {
                Assert.True(JsonNode.DeepEquals(target, lease.CandidateAt(0).ObjectiveContinuation));
                after = IntroductionRoute(910);
                var player = after.State["player"].Deserialize<JsonObject>()!;
                player["location_id"]!["value"] = "SeedShop";
                player["tile_x"]!["value"] = 11;
                after.State["player"] = JsonSerializer.SerializeToElement(player);
                var current = after.State["current_location"].Deserialize<JsonObject>()!;
                current["home_context"]!["value"]!["current_location_id"] = "SeedShop";
                after.State["current_location"] = JsonSerializer.SerializeToElement(current);
                var locations = after.State["locations"].Deserialize<JsonObject>()!;
                locations["collision_grid"]!["value"]!["location_id"] = "SeedShop";
                locations["route_connectors"]!["value"] = JsonSerializer.SerializeToNode(new
                {
                    location_id = "SeedShop", connectors = new[]
                    {
                        new { kind = "warp", tile_x = 3, tile_y = 10, target_location = "Town", target_x = 46, target_y = 7, resolved = true }
                    }
                });
                after.State["locations"] = JsonSerializer.SerializeToElement(locations);
                after.StateHash = SnapshotHash.ComputeStateHash(after.State);
                store.Snapshots[after.StateHash] = after;
                target["retry_count"] = "8";
                target["retry_game_time"] = "900";
            }
            else Assert.Null(lease.CandidateAt(0).ObjectiveContinuation);

            var refresh = await ManagedContactRefresh(http, options, after, lease, continuation: routed ? target : null);
            Assert.False(refresh.Released);
            var terminal = Assert.Single(refresh.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.social_interact", (string?)terminal["option_id"]);
            if (!routed)
            {
                Assert.Null(QueueReplanFilter.ReadObjectiveContinuation(terminal));
                return;
            }
            VerifyManagedContactJournal(terminal, lease.CandidateAt(0), target);
            var steps = refresh.Plan["steps"]!.AsArray();
            Assert.Equal(2, steps.Count);
            Assert.Equal("move_to_tile", (string?)steps[0]!["kind"]);
            Assert.Equal((string?)terminal["source_action_id"], (string?)steps[1]!["step_id"]);
            Assert.DoesNotContain(steps[0]!["parameters"]!.AsArray(),
                p => (string?)p!["name"] == "continuation.option_id");
            Assert.Contains(steps[1]!["parameters"]!.AsArray(),
                p => (string?)p!["name"] == "continuation.option_id");

            var match = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ManagedContactTerminalStep", BindingFlags.NonPublic | BindingFlags.Static)!;
            var arrivalSnapshot = JsonSerializer.SerializeToNode(after)!.AsObject();
            object? Matched() => match.Invoke(null, [refresh.Plan, terminal, arrivalSnapshot]);
            Assert.Same(steps[1], Matched());
            steps[0]!["target_tile_x"] = 10;
            Assert.Null(Matched());
            steps.RemoveAt(0);
            Assert.Same(steps[0], Matched());
            steps[0]!["step_id"] = "another-contact";
            Assert.Null(Matched());
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagedContactDirectlyReachableAfterWaitRetainsAcceptedCursor(bool gift)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        var root = Directory.CreateTempSubdirectory("managed-contact-proof-");
        options.Root = root.FullName;
        Directory.CreateDirectory(options.SnapshotDir);
        try
        {
            var store = app.Services.GetRequiredService<StateStore>();
            var before = ContactFrame(gift ? "gift" : "retry");
            BlockSocialApproach(before);
            before.StateHash = SnapshotHash.ComputeStateHash(before.State);
            store.Snapshots[before.StateHash] = before;
            var objective = SocialObjective(gift);
            objective["retry_count"] = "7";
            objective["retry_game_time"] = "850";
            var waiting = await ContactPlan(http, before, objective);
            var lease = SelectedQueueDecisionLease.Create(waiting.Queue, waiting.Ranking);
            var wait = Assert.Single(waiting.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.wait_ticks", (string?)wait["option_id"]);
            var accepted = QueueReplanFilter.RefreshAppliedObjectiveContinuation(wait, objective);
            Assert.Equal("8", (string?)accepted["retry_count"]);
            Assert.Equal("900", (string?)accepted["retry_game_time"]);

            var after = ContactFrame(gift ? "gift" : "talk");
            var time = after.State["time"].Deserialize<JsonObject>()!;
            time["time"]!["value"] = 910;
            after.State["time"] = JsonSerializer.SerializeToElement(time);
            after.StateHash = SnapshotHash.ComputeStateHash(after.State);
            store.Snapshots[after.StateHash] = after;
            var refresh = await ManagedContactRefresh(http, options, after, lease, continuation: accepted);
            Assert.False(refresh.Released);
            var terminal = Assert.Single(refresh.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.social_interact", (string?)terminal["option_id"]);
            VerifyManagedContactJournal(terminal, lease.CandidateAt(0), accepted);
            var journal = JsonSerializer.SerializeToNode(new
            {
                selected_candidate_completed = true, objective_continuation_completed = true,
                completed_objective_continuations = new[] { objective }
            })!.AsObject();
            var method = typeof(CropTeacherManagedSeedOwner).GetMethod("IsCompletedSharedNativeObjective",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            Assert.IsType<InvalidDataException>(Assert.Throws<TargetInvocationException>(() =>
                method.Invoke(null, [refresh.Queue, journal, lease.CandidateAt(0)])).InnerException);
        }
        finally { root.Delete(true); }
    }
}
