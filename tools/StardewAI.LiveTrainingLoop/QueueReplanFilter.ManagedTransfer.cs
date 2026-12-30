using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Core.Execution;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    internal const string ManagedTransfer = "managed_transfer";
    private const string TransferOption = "inventory.transfer_item";

    // Retain intent and the physical interaction, never a source hash, inventory
    // projection or reservation. The latter belong to the next compilation.
    internal static JsonObject? ManagedTransferObjective(JsonObject candidate, SmallModelPlanStep? move,
        SmallModelPlanStep transfer)
    {
        if (ManagedTransferObjective(candidate) is not { } cursor ||
            transfer.Parameters.Concat(move?.Parameters ?? []).Any(p =>
                ActionQueueDispatchReadinessService.IsControlledTransferParameter(p.Name))) return null;
        bool Target(SmallModelPlanStep step, string role) =>
            step.TargetLocation == ReadString(cursor, "location_id") &&
            step.TargetTileX?.ToString() == ReadString(cursor, role + "_tile_x") &&
            step.TargetTileY?.ToString() == ReadString(cursor, role + "_tile_y");
        if (move is not null && !Target(move, "stand") || !Target(transfer, "target") ||
            MaterialTransferIntentBinder.RequiredParameterNames.Concat(["stand_tile_x", "stand_tile_y"]).Any(key =>
                transfer.Parameters.Where(p => p.Name == key).ToArray() is not [var field] ||
                field.Value != ReadString(cursor, key)))
            throw new InvalidDataException("Selected transfer plan conflicts with its ranked stack or stand.");
        return cursor;
    }

    private static JsonObject? ManagedTransferObjective(JsonObject candidate)
    {
        if (ReadString(candidate, "option_id") != TransferOption ||
            ReadString(candidate, "kind") != "transfer_inventory_item" ||
            candidate["parameters"] is not JsonArray parameters ||
            parameters.OfType<JsonObject>().Any(p => ActionQueueDispatchReadinessService.IsControlledTransferParameter(
                ReadString(p, "name")))) return null;
        return TransferCursor(ReadString(candidate, "candidate_id"), parameters, "");
    }

    private static JsonObject? TransferCursor(string id, JsonArray parameters, string prefix)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var result = new JsonObject { ["kind"] = ManagedTransfer, ["option_id"] = TransferOption,
            ["transfer_candidate_id"] = id };
        foreach (var key in TransferLockFields)
        {
            if (key == "material_transfer_intent_json") continue;
            if (parameters.OfType<JsonObject>().Where(p => ReadString(p, "name") == prefix + key)
                    .Take(2).ToArray() is not [var field] || ReadString(field, "value") is not { Length: > 0 } value)
                return null;
            result[key] = value;
        }
        return MaterialTransferIntentBinder.TryBuildIntent(MaterialTransferIntentBinder.RequiredParameterNames.Select(
            key => new SmallModelActionParameter { Name = key, Value = ReadString(result, key) }), out var intent) &&
            intent is { SourceSlotIndex: >= 0, Quantity: > 0, Quality: >= 0 } && intent.Quantity <= intent.ExpectedSourceStack
            ? result : null;
    }

    internal static bool TransferMatchesCursor(JsonObject item, JsonObject cursor)
    {
        var id = ReadString(cursor, "transfer_candidate_id");
        if (!IsBoundInteraction(item, id, TransferOption) ||
            item["normalized_command"]?["parameters"] is not JsonArray parameters ||
            !JsonNode.DeepEquals(cursor, TransferCursor(id, parameters, ""))) return false;
        try
        {
            return MaterialTransferIntentBinder.TryBuildIntent(parameters.Deserialize<SmallModelActionParameter[]>()!,
                out var intent) && JsonNode.DeepEquals(JsonSerializer.SerializeToNode(intent),
                    JsonNode.Parse(ReadParameter(item, "material_transfer_intent_json")));
        }
        catch (JsonException) { return false; }
    }

    private static JsonObject? ReadManagedTransferCursor(JsonObject? item)
    {
        if (item?["normalized_command"]?["parameters"] is not JsonArray parameters ||
            parameters.OfType<JsonObject>().Any(p =>
                ActionQueueDispatchReadinessService.IsControlledTransferParameter(ReadString(p, "name"))) ||
            parameters.OfType<JsonObject>().Count(p => ReadString(p, "name") == "continuation.option_id") != 1 ||
            parameters.OfType<JsonObject>().Count(p => ReadString(p, "name") == "continuation.transfer_candidate_id") != 1 ||
            ReadParameter(item, "continuation.transfer_candidate_id") is not { Length: > 0 } id ||
            id != EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(item) ||
            TransferCursor(id, parameters, "continuation.") is not { } cursor) return null;
        if (ReadString(item, "option_id") == "executor.move_to_tile")
            return ReadParameter(item, "target_location") == ReadString(cursor, "location_id") &&
                ReadParameter(item, "target_tile_x") == ReadString(cursor, "stand_tile_x") &&
                ReadParameter(item, "target_tile_y") == ReadString(cursor, "stand_tile_y") ? cursor : null;
        return TransferMatchesCursor(item, cursor) ? cursor : null;
    }
}
