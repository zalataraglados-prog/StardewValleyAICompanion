using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;

namespace StardewAI.GoalConditionedBootstrap;

public static partial class NativeOutputObservationBoundary
{
    // The map in the inventory endpoint changes; both debris cuts belong to the
    // original GameLocation. The destination's debris is never a substitute.
    public static NativePickupResourceSummary ReadConnectorPickups(TrainingExecutionRequest request,
        TrainingExecutionResult result, SnapshotEnvelope before, SnapshotEnvelope after)
    {
        Require(NativeConnectorPickupContract.IsCompleteRequest(request) &&
            result.RunId == request.RunId && result.QueueId == request.QueueId && result.QueueItemId == request.QueueItemId &&
            result.BeforeStateHash == before.StateHash && result.OptionId == request.OptionId &&
            result.Status == "applied" && result.PrimitiveVerificationStatus == "verified" &&
            result.PrimitiveKind == "traverse_connector" && result.ProductAfterGameTick == after.GameTick &&
            result.ProductAfterStateHash == after.StateHash && result.ActionOriginObservation is not null,
            "connector collection requires an original verified hop and its destination anchor");
        var receipt = result.ActionOriginObservation!;
        var origin = request.LocationId;
        var observed = NativeOutputObservationSnapshotBoundary.ReadEndpoints(request, receipt, before, after,
            origin, request.ExpectedTargetLocation);
        var evidence = ResourceEvidence(request, receipt, before, origin, observed);
        Require(receipt.ConnectorArrivalStateHash == after.StateHash &&
                receipt.ClearanceToolCalls is { Length: 0 } && receipt.Collections.Length > 0 &&
                receipt.ConnectorOriginRemainingGroups == receipt.AfterDebris.Length,
            "connector collection lacks its original tail or contains a tool operation");
        VerifyOriginResidual(before, receipt);
        var pickup = ReadPickupInventory(request, receipt, before, after, origin, evidence);
        VerifyEndpoint(before, origin, pickup.Payload.Before);
        VerifyEndpoint(after, request.ExpectedTargetLocation, pickup.Payload.After);
        Require(pickup.Slots.Sum(row => (long)row.StackAfter - row.StackBefore) == receipt.Collections.Length &&
                pickup.Payload.Before.SelectedSlotIndex == pickup.Payload.After.SelectedSlotIndex,
            "connector collection changed selection or differs from admitted stock");
        CropSeedResourceBoundary.VerifyConnectorStock(before, after, pickup);
        return new(pickup);
    }

    private static void VerifyEndpoint(SnapshotEnvelope snapshot, string location, NativeObservedInventoryPayloadState payload)
    {
        var identity = NativeExecutionSourceSupport.Value(snapshot, "current_location", "identity");
        Require(identity.TryGetProperty("name_or_unique_name", out var name) && name.GetString() == location &&
                NativeExecutionSourceSupport.Value(snapshot, "player", "current_tool_index").TryGetInt32(out var selected) &&
                selected == payload.SelectedSlotIndex, "connector map or selected slot differs from its native endpoint");
    }

    // Debris.updateChunks expires cosmetic CHUNKS; subtype 8 instead follows a player.
    // These groups never fund an admission, even if another item is collected in the same hop.
    private static bool IsTransientChunk(JsonElement source, ActionOriginObservedDebris group) =>
        group is { DebrisType: "CHUNKS", ChunkType: >= 0 and not 8, RawItemId: "", ItemQuality: 0, HeldItem: null } &&
        source.TryGetProperty("item_id", out var id) && id.ValueKind == JsonValueKind.Null &&
        source.TryGetProperty("qualified_item_id", out var qualified) && qualified.ValueKind == JsonValueKind.Null &&
        source.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Null &&
        source.TryGetProperty("is_essential_item", out var essential) && essential.ValueKind == JsonValueKind.False;

    private static void VerifyOriginResidual(SnapshotEnvelope before, ActionOriginObservationReceipt receipt)
    {
        var source = NativeExecutionSourceSupport.Value(before, "current_location", "debris");
        Require(source.ValueKind == System.Text.Json.JsonValueKind.Array && source.GetArrayLength() == receipt.BeforeDebris.Length,
            "connector origin debris scope differs from the original snapshot");
        var remaining = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var original = new Dictionary<string, ActionOriginObservedDebris>(StringComparer.Ordinal);
        var identities = new HashSet<Guid>();
        var transient = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < receipt.BeforeDebris.Length; i++)
        {
            var group = receipt.BeforeDebris[i];
            var raw = source[i];
            var effect = IsTransientChunk(raw, group);
            Require(raw.GetProperty("debris_index").GetInt32() == i &&
                raw.GetProperty("debris_type").GetString() == group.DebrisType &&
                raw.GetProperty("chunk_type").GetInt32() == group.ChunkType &&
                raw.GetProperty("item_quality").GetInt32() == group.ItemQuality &&
                raw.GetProperty("chunk_count").GetInt32() == group.ChunkIds.Length &&
                (effect || group is { HeldItem: null, DebrisType: "OBJECT" or "RESOURCE", RawItemId: not null } &&
                    group.RawItemId.StartsWith("(O)", StringComparison.Ordinal) &&
                    raw.GetProperty("item_id").GetString() == group.RawItemId &&
                    raw.GetProperty("qualified_item_id").GetString() == group.RawItemId) &&
                group.ChunkIds.Length > 0 && identities.Add(Guid.ParseExact(group.DebrisId, "N")) &&
                group.ChunkIds.All(id => identities.Add(Guid.ParseExact(id, "N"))),
                "connector origin group is ambiguous or differs from its source projection");
            if (effect) transient.Add(group.DebrisId);
            original.Add(group.DebrisId, group);
            remaining.Add(group.DebrisId, group.ChunkIds.ToHashSet(StringComparer.Ordinal));
        }

        HashSet<string> Match(ActionOriginObservedDebris row)
        {
            Require(original.TryGetValue(row.DebrisId, out var group) && row.HeldItem is null &&
                group.RawItemId == row.RawItemId && group.ItemQuality == row.ItemQuality &&
                group.DebrisType == row.DebrisType && group.ChunkType == row.ChunkType &&
                remaining[row.DebrisId].SetEquals(row.ChunkIds), "connector debris identity or remaining chunks changed");
            return remaining[row.DebrisId];
        }

        foreach (var call in receipt.Collections)
        {
            var row = call.DebrisBefore!;
            Require(!transient.Contains(row.DebrisId), "connector cannot collect a cosmetic chunk");
            var chunks = Match(row);
            Require(call.NativeReturn == true && call.BeforeGameTick == call.AfterGameTick &&
                call.ChunkId is not null && chunks.Remove(call.ChunkId) &&
                call.InventoryAdmissions is [{ NativeReturn: true, OfferedQuantity: 1 } admission] &&
                admission.InventoryAfter - admission.InventoryBefore == 1 && admission.ItemStackAfterCall <= 1 &&
                admission.Item!.QualifiedItemId == row.RawItemId && admission.Item.Quality == row.ItemQuality,
                "connector pickup lacks a unique original chunk and matching unit admission");
        }
        foreach (var tail in receipt.AfterDebris)
        {
            var chunks = Match(tail);
            Require(chunks.Count > 0, "connector tail retained an exhausted group");
            remaining.Remove(tail.DebrisId);
        }
        Require(remaining.All(pair => pair.Value.Count == 0 || transient.Contains(pair.Key)), "connector lost uncollected debris in the origin");
    }
}
