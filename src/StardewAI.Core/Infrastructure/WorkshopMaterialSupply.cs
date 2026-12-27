using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class WorkshopMaterialSupply
{
    internal const string ShardStackBinding = "forge_shard_stacks_json";

    // Carry the same native ID index used to check reservations through the menu clicks.
    internal static string? ForgeStackOrder(SnapshotEnvelope snapshot, JsonElement row) =>
        ReadInt(row, "shard_cost") > 0 &&
        ReadStateFieldValue(snapshot, "player", "forge") is { ValueKind: JsonValueKind.Object } forge &&
        forge.TryGetProperty("shard_native_stacks", out var stacks) && stacks.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Serialize(stacks) : null;

    internal static bool Applies(string option) => option is "executor.tailor_item" or "executor.forge_item";

    internal static bool Allows(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger, JsonElement row)
    {
        if (ledger is null || !ledger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active))
            return true;

        // The base boots or tool return to the player. A combined ring, including one
        // being split into components, does not return as the same physical input.
        if (ReadString(row, "tailoring_operation") is { Length: > 0 } tailoring)
            return (tailoring == "boots_stat_transfer" || CanSpend("left")) && CanSpend("right");

        var operation = ReadString(row, "forge_operation");
        if (operation is ("combine_rings" or "unforge_combined_ring") && !CanSpend("left")) return false;
        if (operation is not ("unforge_weapon" or "unforge_combined_ring") && !CanSpend("right")) return false;
        var cost = ReadInt(row, "shard_cost");
        if (cost <= 0) return true;

        const string shards = "(O)848";
        var held = ledger.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == "player:" + ledger.PlayerId && r.QualifiedItemId == shards).ToArray();
        if (held.Length == 0) return true;
        return snapshot.SaveId.Status == FieldStatus.Available && snapshot.PlayerId.Status == FieldStatus.Available &&
            snapshot.SaveId.Value == ledger.SaveId && snapshot.PlayerId.Value == ledger.PlayerId &&
            long.TryParse(ledger.PlayerId, out var owner) &&
            ReadStateFieldValue(snapshot, "player", "forge") is { ValueKind: JsonValueKind.Object } forge &&
            NativeIdReductionSupply.Check(snapshot, held, owner, forge, shards, cost,
                ReadInt(row, "shard_count_before"), "shard_native_stacks", "forge") is null;

        bool CanSpend(string side)
        {
            var source = ReadString(row, side + "_source_id");
            if (source is "equipped:left_ring" or "equipped:right_ring") return true;
            if (!source.StartsWith("inventory:", StringComparison.Ordinal) ||
                !int.TryParse(source.AsSpan(10), NumberStyles.None, CultureInfo.InvariantCulture, out var slot))
                return false;
            if (!ledger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active &&
                r.NodeId == "player:" + ledger.PlayerId && r.SlotIndex == slot)) return true;
            try
            {
                using var state = JsonDocument.Parse(ReadString(row, side + "_state_json"));
                return state.RootElement.ValueKind == JsonValueKind.Object &&
                    ReservedSlotConsumption.AllowsUnit(snapshot, ledger, slot,
                        ReadString(state.RootElement, "qualified_item_id"), ReadNullableInt(state.RootElement, "stack"));
            }
            catch (JsonException) { return false; }
        }
    }
}
