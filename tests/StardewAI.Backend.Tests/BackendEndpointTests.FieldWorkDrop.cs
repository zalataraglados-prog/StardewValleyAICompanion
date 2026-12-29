using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("unverified_walk", false)]
    [InlineData("different_work", false)]
    [InlineData("pending_objective", false)]
    [InlineData("unfinished", false)]
    [InlineData("other_head", false)]
    [InlineData("stale_receipt", false)]
    [InlineData("another_pickup", false)]
    [InlineData("broken_chain", false)]
    public void FieldWorkDropOnlyFollowsTheVerifiedTerminalWork(string scenario, bool allowed)
    {
        var before = DropFrame("empty");
        var after = DropFrame();
        var item = ProducingWork();
        item.QueueItemId = "work";
        if (scenario == "another_pickup") item.OptionId = "executor.pickup_debris";
        var receipt = JsonSerializer.SerializeToNode(new
        {
            option_id = item.OptionId, source_state_hash = before.StateHash, after_state_hash = after.StateHash,
            status = "applied", selected_candidate_completed = true, queue_progress_verified = true,
            selected_queue_decision_complete = scenario != "unfinished",
            step_results = new object[]
            {
                new
                {
                    option_id = "executor.move_to_tile", status = "applied", before_state_hash = before.StateHash,
                    after_state_hash = "walked", after_snapshot_fresh = true,
                    primitive_verification_status = scenario == "unverified_walk" ? "blocked" : "verified"
                },
                new
                {
                    option_id = item.OptionId, queue_item_id = scenario == "different_work" ? "other" : item.QueueItemId,
                    effective_queue_item = item, status = "applied", primitive_verification_status = "verified",
                    before_state_hash = scenario == "broken_chain" ? "other" : "walked",
                    after_state_hash = after.StateHash, after_snapshot_fresh = scenario != "stale_receipt"
                }
            }
        })!.AsObject();
        if (scenario == "pending_objective") receipt["objective_continuation"] = SocialObjective(false);
        var held = FieldWorkDrop.Capture(JsonSerializer.SerializeToNode(before)!.AsObject(), receipt);
        var current = scenario == "other_head" ? DropFrame("stack") : after;
        Assert.Equal(allowed, held?.Match(current) is not null);
    }

    [Theory]
    [InlineData("first", true)]
    [InlineData("remaining", true)]
    [InlineData("same_tile", true)]
    [InlineData("done", false)]
    [InlineData("earlier_work_missing", false)]
    [InlineData("another_candidate", false)]
    [InlineData("old_index", false)]
    [InlineData("stale", false)]
    [InlineData("no_gain", false)]
    [InlineData("extra", false)]
    [InlineData("unverified", false)]
    [InlineData("other_frame", false)]
    [InlineData("blocked", false)]
    [InlineData("menu", false)]
    [InlineData("late", false)]
    public async Task LastLegRechecksOnlyAnEmptyComparisonWithVerifiedPickupProgress(string scenario, bool allowed)
    {
        static JsonObject Json(SnapshotEnvelope x) => JsonSerializer.SerializeToNode(x)!.AsObject();
        static JsonObject Receipt(SnapshotEnvelope before, SnapshotEnvelope after, ActionQueueItem item, string id)
        {
            item.QueueItemId = "work-id";
            item.NormalizedCommand.StateHash = before.StateHash;
            return JsonSerializer.SerializeToNode(new
            {
                option_id = item.OptionId, selected_candidate_id = id, source_state_hash = before.StateHash,
                after_state_hash = after.StateHash, status = "applied", selected_candidate_completed = true,
                queue_progress_verified = true, selected_queue_decision_complete = true,
                primitive_verification_status = "verified", after_snapshot_fresh = true,
                step_results = new[] { new
                {
                    option_id = item.OptionId, queue_item_id = item.QueueItemId, effective_queue_item = item,
                    effective_selected_candidate_id = id, selected_queue_candidate_completed = true,
                    status = "applied", primitive_verification_status = "verified",
                    before_state_hash = before.StateHash, after_state_hash = after.StateHash, after_snapshot_fresh = true
                } }
            })!.AsObject();
        }

        SnapshotEnvelope Piles(int count)
        {
            var frame = ReturnPile(count, scenario);
            if (scenario != "same_tile") return frame;
            // Several units can land on a single tile. After the first pickup the
            // remaining group has the same candidate ID, but a different quantity.
            var here = frame.State["current_location"].Deserialize<JsonObject>()!;
            var group = here["debris"]!["value"]![0]!.DeepClone();
            group["debris_type"] = "RESOURCE";
            group["chunk_count"] = 3 - count;
            group["chunks"] = JsonSerializer.SerializeToNode(
                Enumerable.Range(0, 3 - count).Select(_ => new { tile_x = 8, tile_y = 6 }));
            here["debris"]!["value"] = new JsonArray(group);
            frame.State["current_location"] = JsonSerializer.SerializeToElement(here);
            frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
            return frame;
        }

        var origin = ReturnPile(0, "origin");
        var produced = scenario == "same_tile" ? Piles(0) : ReturnPile(0);
        var work = ProducingWork();
        var carried = FieldWorkDrop.Capture(Json(origin), Receipt(origin, produced, work, "tree"));
        var drop = Assert.IsType<StardewAI.Contracts.Options.EventCandidate>(carried!.Match(produced));
        var initial = carried;
        var frame = produced;
        if (scenario != "first")
        {
            frame = scenario switch
            {
                "no_gain" => ReturnPile(0),
                "done" => ReturnPile(3),
                _ => Piles(1)
            };
            var pickup = ReviewedPickup(drop);
            if (scenario == "old_index") pickup.NormalizedCommand.Parameters.Single(x => x.Name == "debris_index").Value = "99";
            var receipt = Receipt(produced, frame, pickup, drop.CandidateId);
            if (scenario == "another_candidate") receipt["selected_candidate_id"] = "someone-else";
            if (scenario == "unverified") receipt["step_results"]![0]!["primitive_verification_status"] = "blocked";
            if (scenario == "other_frame") receipt["source_state_hash"] = "unrelated";
            carried = FieldWorkDrop.Capture(Json(produced), receipt, null, scenario == "earlier_work_missing" ? null : carried);
            Assert.Null(carried?.Match(frame)); // Never displace the next job with a second pickup.
        }
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var review = program.GetMethod("ReviewLastLegAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var ingress = new NativeSaveIngressRecovery();
        Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)?> Compare(
            SnapshotEnvelope current, FieldWorkDrop? evidence) =>
            (Task<(JsonObject, JsonObject, JsonObject, JsonObject)?>)review.Invoke(null, [http, options, current.StateHash,
                Json(current), ingress, Array.Empty<JsonObject>(), evidence, new JsonObject()])!;
        if (scenario == "same_tile")
        {
            app.Services.GetRequiredService<StateStore>().Snapshots[produced.StateHash] = produced;
            Assert.NotNull(await Compare(produced, initial));
            Assert.Null(await Compare(produced, initial));
            Assert.NotNull(carried!.Match(frame, "FarmHouse"));
        }
        var result = await Compare(frame, carried);
        Assert.Equal(allowed, result.HasValue);
        if (!allowed) return;
        var queue = result!.Value.Queue;
        var action = Assert.Single(queue["items"]!.AsArray())!;
        Assert.Equal("executor.pickup_debris", (string?)action["option_id"]);
        Assert.Equal(frame.StateHash, (string?)action["normalized_command"]!["state_hash"]);
        var chosen = (string?)result.Value.Ranking["homebound_work_review"]!["selected_candidate_id"];
        Assert.Equal(scenario is "first" or "same_tile", chosen == drop.CandidateId);
        Assert.Null(await Compare(frame, carried));
    }
}
