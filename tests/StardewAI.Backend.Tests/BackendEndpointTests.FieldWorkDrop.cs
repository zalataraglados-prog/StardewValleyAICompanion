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
}
