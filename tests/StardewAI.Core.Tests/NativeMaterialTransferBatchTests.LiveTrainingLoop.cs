using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;
using StardewAI.SharedNative;

namespace StardewAI.Core.Tests;

public sealed partial class NativeMaterialTransferBatchTests
{
    private static TrainingExecutionResult Done(TrainingExecutionRequest row) => new()
    {
        QueueItemId = row.QueueItemId, QueueId = row.QueueId, OptionId = row.OptionId, RunId = row.RunId,
        BeforeStateHash = row.BeforeStateHash, Status = "applied", PrimitiveVerificationStatus = "verified",
        MaterialTransferIntent = row.MaterialTransferIntent, MaterialTransferProjection = row.MaterialTransferProjection,
        MaterialTransferSourceStackBefore = 17, MaterialTransferSourceStackAfter = 0,
        MaterialTransferDestinationQuantityBefore = 2, MaterialTransferDestinationQuantityAfter = 19,
        MaterialTransferNativeMenuOpened = true, MaterialTransferClickCount = 1, ActualTicks = 2
    };

    private static JsonObject Record(TrainingExecutionRequest head, TrainingExecutionResult result, bool fresh = true)
    {
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var record = program.GetMethod("RecordMaterialBatch", BindingFlags.NonPublic | BindingFlags.Static)!;
        var execution = JsonSerializer.SerializeToNode(result)!.AsObject();
        var items = head.MaterialTransferBatch!.Following.Prepend(head).Select(_ => new JsonObject()).ToArray();
        record.Invoke(null, new object[] { execution, head, items, fresh });
        return execution;
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(5, true)]
    [InlineData(2, false)]
    public void SingleSessionPreservesEachConfirmedLine(int count, bool withdraw)
    {
        var head = Group(count, withdraw);
        var batch = head.MaterialTransferBatch!;
        Assert.True(NativeMaterialTransferBatch.Compatible(head, batch));
        var rows = batch.Following.Prepend(head).Select(Done).ToList();
        var result = NativeMaterialTransferBatch.Settle(head, rows, true);
        Assert.Equal("applied", result.Status);
        Assert.Equal(count, result.MaterialTransferClickCount);
        Assert.Equal(count, result.MaterialTransferReceipts!.Length);
        Assert.Single(rows.Where(r => r.ObservedEffect.Contains("menu_session=first")));
        Assert.All(rows, r => Assert.True(r.MaterialTransferNativeLockReleased));
        Assert.True(Record(head, result)["selected_queue_candidate_completed"]!.GetValue<bool>());
        Assert.Equal("blocked", Record(head, result, false)["status"]!.ToString());
        result.QueueItemId = "different";
        Assert.Equal("blocked", Record(head, result)["status"]!.ToString());
        result.QueueItemId = head.QueueItemId;
        rows[1].MaterialTransferClickCount = 0;
        Assert.Equal("blocked", Record(head, result)["status"]!.ToString());
        rows[1].MaterialTransferClickCount = 1;
        rows[1].MaterialTransferSourceStackAfter = 1;
        Assert.Equal("blocked", Record(head, result)["status"]!.ToString());
        Assert.Equal("blocked", Record(head, Done(head))["status"]!.ToString());
    }

    [Fact]
    public void PartialFailureKeepsPrefixAndDoesNotInventTailOrUnlock()
    {
        var head = Group();
        var rows = head.MaterialTransferBatch!.Following.Prepend(head).Select(Done).ToList();
        var failed = rows[1];
        failed.Status = failed.PrimitiveVerificationStatus = "blocked";
        failed.BlockReasons = ["capacity_changed"];
        failed.MaterialTransferSourceStackAfter = 14;
        var result = NativeMaterialTransferBatch.Settle(head, [rows[0], failed], true);
        Assert.Equal("blocked", result.Status);
        Assert.Equal(2, result.MaterialTransferReceipts!.Length);
        Assert.Equal("applied", rows[0].Status);
        Assert.Equal(14, result.MaterialTransferReceipts[1].MaterialTransferSourceStackAfter);
        Assert.Contains("material_transfer_batch_tail_not_attempted", result.BlockReasons);
        Assert.True(Record(head, result)["selected_queue_redecision_required"]!.GetValue<bool>());
        var locked = NativeMaterialTransferBatch.Settle(head, head.MaterialTransferBatch.Following.Prepend(head).Select(Done).ToList(), false);
        Assert.Equal("blocked", locked.Status);
        Assert.All(locked.MaterialTransferReceipts!, r => Assert.Equal("blocked", r.Status));
    }
}
