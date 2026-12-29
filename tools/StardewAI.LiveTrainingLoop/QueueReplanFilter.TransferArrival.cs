using System.Text.Json.Nodes;
using StardewAI.Core.Execution;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    // A walk changes the physical inventory projection even when the selected
    // stack is untouched (e.g. automatic debris pickup). Recompile that one
    // transfer under the original selection; never copy a newer hash onto it.
    internal static bool IsTransferApproach(JsonObject move, JsonObject next, string candidateId) =>
        ReadString(move, "option_id") == "executor.move_to_tile" &&
        !string.IsNullOrWhiteSpace(candidateId) &&
        EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(move) == candidateId &&
        OrdinaryTransfer(next, candidateId) &&
        ReadParameter(move, "target_location") == ReadParameter(next, "location_id") &&
        ReadParameter(move, "target_tile_x") == ReadParameter(next, "stand_tile_x") &&
        ReadParameter(move, "target_tile_y") == ReadParameter(next, "stand_tile_y");

    internal static bool MatchesTransferAtArrival(JsonObject original, JsonObject[] compiled,
        string candidateId, string stateHash)
    {
        if (compiled is not [var current] || string.IsNullOrWhiteSpace(stateHash) ||
            ReadString(current["normalized_command"] as JsonObject, "state_hash") != stateHash ||
            !OrdinaryTransfer(original, candidateId) || !OrdinaryTransfer(current, candidateId))
            return false;
        return TransferLockFields.All(name => ReadParameter(original, name) == ReadParameter(current, name));
    }

    private static readonly string[] TransferLockFields = MaterialTransferIntentBinder.RequiredParameterNames
        .Concat(new[] { "location_id", "target_tile_x", "target_tile_y", "stand_tile_x", "stand_tile_y",
            "material_transfer_intent_json" }).ToArray();

    private static bool OrdinaryTransfer(JsonObject item, string candidateId)
    {
        if (ReadString(item, "option_id") != "executor.transfer_material" ||
            EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(item) != candidateId ||
            item["normalized_command"]?["parameters"] is not JsonArray parameters) return false;
        var rows = parameters.OfType<JsonObject>().ToArray();
        return !rows.Any(row => ActionQueueDispatchReadinessService.IsControlledTransferParameter(ReadString(row, "name"))) &&
            TransferLockFields.All(name => rows.Count(row => ReadString(row, "name") == name) == 1 &&
                !string.IsNullOrWhiteSpace(ReadParameter(item, name)));
    }
}
