using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("refilled", true)]
    [InlineData("beside", true)]
    [InlineData("immediate", false)]
    [InlineData("old_frame", false)]
    [InlineData("partial", false)]
    [InlineData("wrong_slot", false)]
    [InlineData("wrong_item", false)]
    [InlineData("short_credit", false)]
    [InlineData("no_intent", false)]
    [InlineData("unverified", false)]
    [InlineData("no_progress", false)]
    [InlineData("protected", false)]
    [InlineData("late", false)]
    public async Task HomeboundDepositRequiresVerifiedClearAndFurtherWorkForSameId(string variant, bool expected)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var client = app.CreateClient();
        var options = JointStockOptions(client);
        options.RequireNativeSaveBoundary = true;
        var ingress = new NativeSaveIngressRecovery();
        var review = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("ReviewLastLegAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<JsonArray?> Quote(SnapshotEnvelope frame)
        {
            app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
            var result = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)?>)review.Invoke(null,
                [client, options, frame.StateHash, JsonSerializer.SerializeToNode(frame), ingress,
                    Array.Empty<JsonObject>(), null, new JsonObject()])!;
            return result?.Item3["items"]!.AsArray();
        }

        var source = FullBagOnReturn(JointDailyCalendarIntegrationTests.Arrival(1440, false), "beside");
        var first = Assert.Single((await Quote(source))!)!.AsObject();
        const string transfer = "executor.transfer_material";
        Assert.Equal(transfer, (string?)first["option_id"]);
        var id = EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(first);
        var encoded = first["normalized_command"]!["parameters"]!.AsArray()
            .Single(p => (string?)p!["name"] == "material_transfer_intent_json")!["value"];
        var intent = JsonNode.Parse((string)encoded!)!.AsObject();
        var count = (int)intent["quantity"]!;
        if (variant == "wrong_slot") intent["source_slot_index"] = 99;
        if (variant == "wrong_item") intent["qualified_item_id"] = "(O)999";

        var later = variant == "old_frame" ? source : FullBagOnReturn(
            JointDailyCalendarIntegrationTests.Arrival(variant == "late" ? 2500 : 1510, false),
            variant is "protected" or "beside" ? variant : "ready");
        var put = Completed(source.StateHash, variant == "immediate" ? later.StateHash : "stored", id, transfer);
        var step = put["step_results"]![0]!;
        if (variant != "no_intent") step["material_transfer_intent"] = intent;
        step["material_transfer_source_stack_before"] = count;
        step["material_transfer_source_stack_after"] = variant == "partial" ? 1 : 0;
        step["material_transfer_destination_quantity_before"] = 7;
        step["material_transfer_destination_quantity_after"] = 7 + count - (variant == "short_credit" ? 1 : 0);
        if (variant == "unverified") step["primitive_verification_status"] = "blocked";
        ingress.ObserveLocalWork(put);

        if (variant != "immediate")
        {
            const string clear = "executor.clear_obstacle";
            var bind = typeof(NativeSaveIngressRecovery).GetMethod("BindReviewedWork",
                BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.True((bool)bind.Invoke(ingress, ["stored", "tree", clear, null, new JsonArray()])!);
            var work = Completed("stored", later.StateHash, "tree", clear);
            if (variant == "no_progress") work["queue_progress_verified"] = false;
            ingress.ObserveLocalWork(work);
        }
        var quote = await Quote(later);
        Assert.Equal(expected, quote is not null);
        if (!expected) return;
        var next = quote!.Last()!.AsObject();
        Assert.Equal(id, EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(next));
        Assert.Equal(later.StateHash, (string?)next["normalized_command"]!["state_hash"]);
        Assert.Null(await Quote(later));

        static JsonObject Completed(string before, string after, string candidate, string option) =>
            JsonSerializer.SerializeToNode(new
            {
                source_state_hash = before, after_state_hash = after, selected_candidate_id = candidate,
                selected_queue_decision_complete = true, selected_candidate_completed = true, queue_progress_verified = true,
                status = "applied", option_id = option, primitive_verification_status = "verified", after_snapshot_fresh = true,
                step_results = new[] { new { option_id = option, status = "applied", primitive_verification_status = "verified",
                    after_snapshot_fresh = true, effective_selected_candidate_id = candidate, selected_queue_candidate_completed = true,
                    before_state_hash = before, after_state_hash = after } }
            })!.AsObject();
    }
}
