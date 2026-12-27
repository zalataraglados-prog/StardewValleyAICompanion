using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class NativeIdReductionSupply
{
    internal const string HouseStackBinding = "farmhouse_upgrade_material_stacks_json";

    internal static string? HouseStacks(JsonElement upgrade) =>
        ReadInt(upgrade, "required_item_count") > 0 &&
        upgrade.TryGetProperty("required_item_native_stacks", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Serialize(rows) : null;

    internal static string? HouseUpgrade(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger, JsonElement upgrade)
    {
        if (ledger is null || ReadInt(upgrade, "required_item_count") <= 0) return null;
        var id = ReadString(upgrade, "required_item_id");
        var held = ledger.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == "player:" + ledger.PlayerId).ToArray();
        if (!held.Any(r => r.QualifiedItemId == id)) return null;
        if (snapshot.SaveId.Status != FieldStatus.Available || snapshot.SaveId.Value != ledger.SaveId ||
            snapshot.PlayerId.Status != FieldStatus.Available || snapshot.PlayerId.Value != ledger.PlayerId ||
            !long.TryParse(snapshot.PlayerId.Value, out var owner))
            return "farmhouse_upgrade_reservation_identity_mismatch";
        return Check(snapshot, held, owner, upgrade, id, ReadInt(upgrade, "required_item_count"),
            ReadInt(upgrade, "inventory_item_count", -1), "required_item_native_stacks", "farmhouse_upgrade");
    }

    internal static string? Check(SnapshotEnvelope snapshot, MaterialReservation[] held, long owner, JsonElement detail,
        string id, int remaining, int total, string orderField, string prefix)
    {
        var error = ReadLimit(snapshot, held, owner, detail, id, total, orderField, prefix, out var available);
        if (error is not null) return error;
        if (remaining <= 0) return prefix + "_trade_inventory_drifted";
        return remaining <= available ? null : prefix +
            (detail.TryGetProperty(orderField, out _) ? "_material_reserved" : "_material_reserved_or_order_unknown");
    }

    internal static string? ReadLimit(SnapshotEnvelope snapshot, MaterialReservation[] held, long owner, JsonElement detail,
        string id, int total, string orderField, string prefix, out int available, ISet<int>? afterBarrier = null)
    {
        available = 0;
        var playerNode = "player:" + snapshot.PlayerId.Value;
        if (!MaterialInventoryGraphReader.TryRead(snapshot, out var graph) || graph!.PlayerId != owner ||
            graph.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.NodeId != playerNode || !player.ActorUseAuthorized || player.SupplyState != "available" ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } bag)
            return prefix + "_inventory_projection_unavailable";
        var material = new MaterialSupplyProjection().Project(graph, held);
        if (material.Status != "available") return prefix + "_reservation_invalid";
        var stacks = material.Slots.Where(s => s.NodeId == playerNode && s.QualifiedItemId == id)
            .ToDictionary(s => s.SlotIndex);
        var seen = new HashSet<int>();
        foreach (var row in bag.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || ReadString(row, "qualified_item_id") != id) continue;
            var slot = ReadInt(row, "slot_index", -1);
            if (slot < 0 || !seen.Add(slot) || !stacks.TryGetValue(slot, out var match) ||
                match.Stack <= 0 || match.Stack != NullableReadInt(row, "stack"))
                return prefix + "_trade_inventory_drifted";
        }
        if (seen.Count != stacks.Count ||
            stacks.Values.Sum(s => (long)s.Stack) != total)
            return prefix + "_trade_inventory_drifted";

        // ReduceId walks the live ID index, not sorted slots. Without that index
        // a legacy snapshot must be safe for every possible first stack.
        if (!detail.TryGetProperty(orderField, out var order))
        {
            available = stacks.Values.Where(s => s.AvailableQuantity < s.Stack)
                .Select(s => s.AvailableQuantity).DefaultIfEmpty(total).Min();
            return null;
        }
        if (order.ValueKind != JsonValueKind.Array) return prefix + "_trade_order_invalid";
        bool blocked = false;
        foreach (var row in order.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || NullableReadInt(row, "slot_index") is not int slot ||
                !seen.Remove(slot) || stacks[slot].Stack != NullableReadInt(row, "stack"))
                return prefix + "_trade_order_invalid";
            if (blocked)
            {
                afterBarrier?.Add(slot);
                continue;
            }
            available += stacks[slot].AvailableQuantity;
            blocked = stacks[slot].AvailableQuantity < stacks[slot].Stack;
        }
        return seen.Count == 0 ? null : prefix + "_trade_order_invalid";
    }
}
