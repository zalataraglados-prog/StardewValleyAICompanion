using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;
using StardewAI.SharedNative;

namespace StardewAI.Core.Tests;

public sealed class NativeMaterialTransferBatchTests
{
    private static TrainingExecutionRequest Group(int count = 3, bool withdraw = false)
    {
        var rows = Enumerable.Range(0, count).Select(i => new TrainingExecutionRequest
        {
            RunId = "run", QueueId = "queue", QueueItemId = "item" + i,
            BeforeStateHash = "state", OptionId = "executor.transfer_material", SaveIsolationPath = "isolated",
            LocationId = "Farm", StandTileX = 8, StandTileY = 7, TargetTileX = 8, TargetTileY = 8,
            MaterialTransferIntent = new()
            {
                SourceNodeId = withdraw ? "chest:Farm:8,8" : "player:1",
                DestinationNodeId = withdraw ? "player:1" : "chest:Farm:8,8",
                SourceSlotIndex = i, QualifiedItemId = "(O)" + (380 + i), Quality = i % 2,
                ExpectedSourceStack = 17, Quantity = 17
            },
            MaterialTransferProjection = new() { Status = "projected", SourceStackAfter = 0,
                DestinationQuantityBefore = 2, DestinationQuantityAfter = 19 }
        }).ToArray();
        rows[0].MaterialTransferBatch = new()
        {
            Following = rows[1..],
            DispatchChecks = rows.Select(row => new ActionQueueDispatchReadiness
            {
                Ready = true, Status = "not_applicable", QueueId = row.QueueId, QueueItemId = row.QueueItemId,
                OptionId = row.OptionId, StateHash = row.BeforeStateHash, CurrentLedgerId = "ledger", CurrentLedgerRevision = 5
            }).ToArray()
        };
        return rows[0];
    }

    [Theory]
    [InlineData(17, 17, true, 1)]
    [InlineData(55, 55, true, 1)]
    [InlineData(55, 17, true, 17)]
    [InlineData(17, 17, false, 17)]
    [InlineData(1, 1, true, 1)]
    public void FullOrdinaryStacksOnly(int stack, int quantity, bool ordinary, int expectedClicks)
    {
        var intent = new MaterialTransferIntent { QualifiedItemId = "(O)388", ExpectedSourceStack = stack, Quantity = quantity };
        var moved = 0;
        var clicks = 0;
        while (moved < quantity && clicks <= quantity)
        {
            moved += NativeMaterialTransferBatch.ClickUnits(intent, moved, ordinary);
            clicks++;
        }
        Assert.Equal(quantity, moved);
        Assert.Equal(expectedClicks, clicks);
        intent.QualifiedItemId = "(O)102";
        Assert.Equal(1, NativeMaterialTransferBatch.ClickUnits(intent, 0, true));
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("queue")]
    [InlineData("stamp")]
    [InlineData("duplicate")]
    [InlineData("chest")]
    [InlineData("stand")]
    [InlineData("direction")]
    [InlineData("source")]
    [InlineData("identity")]
    [InlineData("missing")]
    [InlineData("quantity")]
    [InlineData("reserved")]
    [InlineData("ledger")]
    [InlineData("denied")]
    [InlineData("nested")]
    [InlineData("location")]
    [InlineData("scope")]
    [InlineData("empty-item")]
    public void RejectsCrossContextOrIneligibleRequests(string mismatch)
    {
        var head = Group();
        var batch = head.MaterialTransferBatch!;
        var check = batch.DispatchChecks[1];
        var next = batch.Following[0];
        Assert.True(NativeMaterialTransferBatch.Compatible(head, batch));
        switch (mismatch)
        {
            case "actor": next.Actor = "other"; break;
            case "queue": next.QueueId = check.QueueId = "other"; break;
            case "stamp": next.BeforeStateHash = check.StateHash = "later"; break;
            case "duplicate": next.QueueItemId = check.QueueItemId = head.QueueItemId; break;
            case "chest": next.TargetTileX++; break;
            case "stand": next.StandTileY++; break;
            case "direction": next.MaterialTransferIntent!.SourceNodeId = "chest:Farm:8,8"; break;
            case "source": next.MaterialTransferIntent!.SourceSlotIndex = 0; break;
            case "identity": next.MaterialTransferIntent = head.MaterialTransferIntent; break;
            case "missing": batch.DispatchChecks = batch.DispatchChecks[1..]; break;
            case "quantity": next.MaterialTransferProjection!.DestinationQuantityAfter++; break;
            case "reserved": check.Status = "ready"; check.RequiredLedgerRevision = 5; break;
            case "ledger": check.CurrentLedgerRevision++; break;
            case "denied": check.Ready = false; break;
            case "nested": next.MaterialTransferBatch = new(); break;
            case "location": head.LocationId = next.LocationId = batch.Following[1].LocationId = ""; break;
            case "scope": next.SourcePlanningOptionId = "other"; break;
            case "empty-item": next.MaterialTransferIntent!.QualifiedItemId = ""; break;
        }
        Assert.False(NativeMaterialTransferBatch.Compatible(head, batch));
    }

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
