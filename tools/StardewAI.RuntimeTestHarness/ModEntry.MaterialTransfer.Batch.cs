using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.SharedNative;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private readonly HashSet<(string Run, string Queue, string Item)> attemptedTransfers = new();

    private sealed class TransferBatch
    {
        internal TrainingExecutionRequest[] Requests { get; }
        internal Item[] Sources { get; }
        internal List<TrainingExecutionResult> Completed { get; } = new();
        internal List<int> SourceTotals { get; } = new();
        internal TrainingExecutionRequest Current => Requests[Completed.Count];

        internal TransferBatch(TrainingExecutionRequest[] requests, Item[] sources)
        {
            Requests = requests;
            Sources = sources;
        }
    }

    private TransferBatch? BindTransferBatch(PendingExecution pending, IList<Item?> source,
        IList<Item?> destination, out string? failure)
    {
        var head = pending.Request;
        var batch = head.MaterialTransferBatch;
        failure = "material_transfer_already_attempted";
        if (attemptedTransfers.Contains((head.RunId, head.QueueId, head.QueueItemId))) return null;
        if (batch is null)
        {
            failure = null;
            return null;
        }

        failure = "material_transfer_batch_scope_invalid";
        if (!NativeMaterialTransferBatch.Compatible(head, batch)) return null;
        var requests = batch.Following.Prepend(head).ToArray();
        var sources = new Item[requests.Length];
        for (var i = 0; i < requests.Length; i++)
        {
            var request = requests[i];
            if (ValidateExecutionRequest(request).Count > 0 ||
                attemptedTransfers.Contains((request.RunId, request.QueueId, request.QueueItemId))) return null;
            var intent = request.MaterialTransferIntent!;
            var item = ItemAt(source, intent.SourceSlotIndex);
            if (!MatchesMaterialTransferItem(item, intent) || item!.Stack != intent.ExpectedSourceStack ||
                MaterialQuantity(destination, intent) != request.MaterialTransferProjection!.DestinationQuantityBefore)
                return null;
            if (!ReferenceEquals(source, Game1.player.Items))
            {
                // Grabbing a recipe or special pickup can consume it instead of transferring it.
                Game1.player.GetItemReceiveBehavior(item, out var normal, out _);
                if (!normal || item.IsRecipe || NativeMaterialTransferBatch.SpecialPickup(intent)) return null;
            }
            // The chest compacts after withdrawal. Follow the same instance, not whatever occupies the old index.
            sources[i] = item;
        }
        failure = null;
        return new TransferBatch(requests, sources);
    }

    private static bool TransferFits(ActiveMaterialTransfer active, IList<Item?> destination, Item item, int units)
    {
        var capacity = active.SourceIsPlayer ? active.Chest.GetActualCapacity() : Game1.player.MaxItems;
        var free = capacity;
        long available = 0;
        foreach (var stack in destination)
        {
            if (stack is null) continue;
            free--;
            if (stack.canStackWith(item)) available += Math.Max(0, stack.maximumStackSize() - stack.Stack);
        }
        return available + (long)Math.Max(0, free) * item.maximumStackSize() >= units;
    }

    private bool ContinueTransferBatch(ActiveMaterialTransfer active, IList<Item?> source)
    {
        var batch = active.Batch;
        if (batch is null || batch.Completed.Count + 1 == batch.Requests.Length) return false;
        var transfer = active.Request.MaterialTransferIntent!;
        var receipt = MaterialTransferResult(active, "applied",
            MaterialSourceReferenceStack(source, active.SourceItem, transfer),
            active.DestinationQuantityBefore + active.Transferred, Array.Empty<string>());
        batch.SourceTotals.Add(active.SourceQuantityBefore - active.Transferred);
        batch.Completed.Add(receipt);
        var next = batch.Current;
        var intent = next.MaterialTransferIntent!;
        var bound = batch.Sources[batch.Completed.Count];
        var row = new ActiveMaterialTransfer(active.Pending, active.Location, active.Chest, active.Target,
            active.Stand, active.Path, active.SourceIsPlayer, intent.ExpectedSourceStack,
            next.MaterialTransferProjection!.DestinationQuantityBefore, bound, MaterialQuantity(source, intent), batch)
        {
            NativeMenuOpened = true, Stage = MaterialTransferStage.Transfer
        };
        activeMaterialTransfer = row;
        if (ValidateExecutionRequest(next).Count > 0 || MaterialSourceReferenceIndex(source, bound) < 0 ||
            !MatchesMaterialTransferItem(bound, intent) || bound.Stack != intent.ExpectedSourceStack)
            CompleteMaterialTransferBlocked(row, "material_transfer_batch_source_or_actor_changed");
        return true;
    }

    private void FinishTransferReceipt(ActiveMaterialTransfer active, int sourceAfter, int destinationAfter, string[] reasons)
    {
        var released = !active.Chest.GetMutex().IsLockHeld();
        if (!released) reasons = reasons.Append("material_transfer_native_lock_release_timeout").Distinct().ToArray();
        var result = MaterialTransferResult(active, reasons.Length == 0 ? "applied" : "blocked",
            sourceAfter, destinationAfter, reasons);
        if (active.Batch is { } batch)
        {
            batch.SourceTotals.Add(active.SourceQuantityBefore - active.Transferred);
            batch.Completed.Add(result);
            var source = active.SourceIsPlayer ? Game1.player.Items : active.Chest.GetItemsForPlayer(active.ActorId);
            var destination = active.SourceIsPlayer ? active.Chest.GetItemsForPlayer(active.ActorId) : Game1.player.Items;
            for (var i = 0; i < batch.Completed.Count; i++)
            {
                var receipt = batch.Completed[i];
                var intent = receipt.MaterialTransferIntent!;
                if (receipt.Status == "applied" &&
                    (MaterialQuantity(destination, intent) != receipt.MaterialTransferDestinationQuantityAfter ||
                     MaterialQuantity(source, intent) != batch.SourceTotals[i]))
                {
                    receipt.Status = receipt.PrimitiveVerificationStatus = "blocked";
                    receipt.BlockReasons = receipt.PrimitiveVerificationReasons = new[] { "material_transfer_batch_final_drift" };
                }
            }
            result = NativeMaterialTransferBatch.Settle(active.Pending.Request, batch.Completed, released);
        }
        active.Pending.Completion.SetResult(result);
    }
}
