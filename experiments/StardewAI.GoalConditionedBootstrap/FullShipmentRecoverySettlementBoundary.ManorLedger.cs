using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class FullShipmentRecoverySettlementBoundaryProjector
{
    // Only validated routes may compare the two location-dependent LedgerBook fields.
    // Do not change the general persistence hash, save readback, or spending checks.
    internal static bool MatchesManorLedgerVisit(SnapshotEnvelope before, SnapshotEnvelope after,
        QueueExecutionStepReceipt[]? steps)
    {
        if (before.GameVersion != "1.6.15" || after.GameVersion != before.GameVersion ||
            steps is not { Length: > 0 } || steps[0].SourceStateHash != before.StateHash ||
            steps[^1].AfterStateHash != after.StateHash || steps[0].BeforeGameTick != before.GameTick ||
            steps[^1].AfterGameTick != after.GameTick || after.GameTick <= before.GameTick ||
            steps.Count(s => s.OptionId == "executor.traverse_connector") != 1 ||
            steps.Any(s => s.OptionId is not ("executor.move_to_tile" or "executor.traverse_connector") ||
                s.Status != "applied" || !s.AfterSnapshotFresh || s.PrimitiveVerificationStatus != "verified") ||
            !TryLedgerAccess(before, out var from, out var original) ||
            !TryLedgerAccess(after, out var to, out var observed) || from == to ||
            !TryProject(before, out var first) || !TryProject(after, out var next))
            return false;

        // Only the copied envelopes change. A different wallet, ledger, fingerprint,
        // balance, pending operation or unknown field must still fail comparison.
        foreach (var key in new[] { "is_current_location", "service_status" })
            observed["value"]![key] = original["value"]![key]!.DeepClone();
        if (!JsonNode.DeepEquals(original, observed)) return false;
        var rows = PersistentStateRows(after).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        rows["player.multiplayer_wallet"] = JsonSerializer.SerializeToElement(original);
        return first == next! with { PersistentStateSha256 = HashCanonical(rows) };
    }

    private static bool TryLedgerAccess(SnapshotEnvelope snapshot, out string? location, out JsonObject envelope)
    {
        location = null;
        envelope = null!;
        if (!TryStateValue(snapshot, "player", "location_id", out var map) || map.ValueKind != JsonValueKind.String ||
            (location = map.GetString()) is not ("Town" or "ManorHouse") ||
            !TryStateValue(snapshot, "player", "multiplayer_wallet", out var raw) || raw.ValueKind != JsonValueKind.Object)
            return false;
        var normalized = NormalizePersistentEnvelope("player", "multiplayer_wallet",
            snapshot.State["player"].GetProperty("multiplayer_wallet"));
        envelope = JsonNode.Parse(normalized.GetRawText())!.AsObject();
        var inside = location == "ManorHouse";
        return envelope["value"] is JsonObject wallet &&
            StringEquals(wallet["schema_version"], "multiplayer_wallet.v1") &&
            StringEquals(wallet["projection_status"], "complete_locked_base_1.6.15") &&
            StringEquals(wallet["invocation_policy"], "player_command_only") &&
            StringEquals(wallet["location_id"], "ManorHouse") &&
            wallet["ledger_action_tiles"] is JsonArray { Count: > 0 } tiles &&
            tiles.All(t => t is JsonObject tile && StringEquals(tile["action_token"], "LedgerBook") &&
                StringEquals(tile["action_raw"], "LedgerBook")) &&
            wallet["is_current_location"] is JsonValue flag && flag.TryGetValue<bool>(out var current) && current == inside &&
            StringEquals(wallet["service_status"], inside ? "ready" : "route_to_manor_house_required");
    }
}
