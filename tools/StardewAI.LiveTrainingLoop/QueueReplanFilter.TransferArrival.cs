using System.Text.Json.Nodes;
using StardewAI.Core.Execution;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    // After walking, recompile the selected interaction from the arrival snapshot.
    // Never copy the newer hash onto the original command.
    internal static bool IsBoundApproach(JsonObject move, JsonObject next, string candidateId, string optionId) =>
        ReadString(move, "option_id") == "executor.move_to_tile" &&
        !string.IsNullOrWhiteSpace(candidateId) &&
        EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(move) == candidateId &&
        IsBoundInteraction(next, candidateId, optionId) &&
        ReadParameter(move, "target_location") == ReadParameter(next, "location_id") &&
        ReadParameter(move, "target_tile_x") == ReadParameter(next, "stand_tile_x") &&
        ReadParameter(move, "target_tile_y") == ReadParameter(next, "stand_tile_y");

    internal static bool MatchesBoundArrival(JsonObject original, JsonObject[] compiled,
        string candidateId, string stateHash, string optionId)
    {
        if (compiled is not [var current] || string.IsNullOrWhiteSpace(stateHash) ||
            ReadString(current["normalized_command"] as JsonObject, "state_hash") != stateHash ||
            !IsBoundInteraction(original, candidateId, optionId) || !IsBoundInteraction(current, candidateId, optionId))
            return false;
        var fields = optionId == "inventory.transfer_item" ? TransferLockFields : CastLockFields;
        return fields.All(name => ReadParameter(original, name) == ReadParameter(current, name));
    }

    // A new decision after a failed rebind may only reprice the same whole
    // stack at the same stand. Retain its identity, never a dispatch command.
    internal sealed record Deposit(string[] Identity, int Stack)
    {
        public bool GrewTo(Deposit? next) => next is not null && next.Stack > Stack &&
            Identity.SequenceEqual(next.Identity);
    }

    internal static Deposit? ReadDeposit(JsonObject item, string id, string hash)
    {
        if (!IsBoundInteraction(item, id, "inventory.transfer_item") ||
            ReadString(item["normalized_command"] as JsonObject, "state_hash") != hash ||
            !int.TryParse(ReadParameter(item, "quantity"), out var count) || count <= 0 ||
            ReadParameter(item, "quantity") != ReadParameter(item, "expected_source_stack") ||
            !ReadParameter(item, "source_node_id").StartsWith("player:", StringComparison.Ordinal) ||
            !ReadParameter(item, "destination_node_id").StartsWith("chest:", StringComparison.Ordinal)) return null;
        return new Deposit(TransferLockFields
            .Where(key => key is not ("quantity" or "expected_source_stack" or "material_transfer_intent_json"))
            .Select(key => ReadParameter(item, key)).ToArray(), count);
    }

    private static readonly string[] TransferLockFields = MaterialTransferIntentBinder.RequiredParameterNames
        .Concat(new[] { "location_id", "target_tile_x", "target_tile_y", "stand_tile_x", "stand_tile_y",
            "material_transfer_intent_json" }).ToArray();

    // Route length and the projected catch distribution are recalculated at the stand.
    private static readonly string[] CastLockFields =
    [
        "location_id", "stand_tile_x", "stand_tile_y", "bobber_tile_x", "bobber_tile_y",
        "rod_slot_index", "rod_qualified_item_id", "rod_is_efficient", "rule_key",
        "cast_direction", "cast_distance_tiles", "target_casting_power", "max_cast_requested"
    ];

    private static bool IsBoundInteraction(JsonObject item, string candidateId, string optionId)
    {
        if (string.IsNullOrWhiteSpace(candidateId) ||
            EffectiveDecisionArtifactTracker.ReadRawQueueItemCandidateId(item) != candidateId ||
            item["normalized_command"]?["parameters"] is not JsonArray parameters) return false;
        var rows = parameters.OfType<JsonObject>().ToArray();
        bool Complete(string name) => rows.Count(row => ReadString(row, "name") == name) == 1 &&
            !string.IsNullOrWhiteSpace(ReadParameter(item, name));
        return optionId switch
        {
            "inventory.transfer_item" => ReadString(item, "option_id") == "executor.transfer_material" &&
                !rows.Any(row => ActionQueueDispatchReadinessService.IsControlledTransferParameter(ReadString(row, "name"))) &&
                TransferLockFields.All(Complete),
            "fishing.catch_fish" => ReadString(item, "option_id") == "executor.catch_fish" &&
                CastLockFields.All(Complete),
            _ => false
        };
    }
}
