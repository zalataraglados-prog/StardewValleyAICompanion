using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class ToolUpgradeSupply
{
    internal const string StackBinding = "tool_upgrade_trade_stacks_json";
    internal const string RouteStage = "tool_upgrade_route_stage";

    internal static string TradeStacks(JsonElement detail) =>
        detail.TryGetProperty("trade_item_native_stacks", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Serialize(rows) : string.Empty;

    internal static string? BlockReason(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger)
    {
        if (ledger is null) return null;
        var moneyHeld = ledger.CurrencyReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.CurrencyId == NativeShopCurrencies.Money);
        var playerNode = "player:" + snapshot.PlayerId.Value;
        var held = ledger.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == playerNode).ToArray();
        if (!moneyHeld && held.Length == 0) return null;

        if (snapshot.SaveId.Status != FieldStatus.Available || snapshot.SaveId.Value != ledger.SaveId ||
            snapshot.PlayerId.Status != FieldStatus.Available || snapshot.PlayerId.Value != ledger.PlayerId ||
            !long.TryParse(snapshot.PlayerId.Value, out var owner))
            return "tool_upgrade_reservation_identity_mismatch";
        if (ReadStateFieldValue(snapshot, "player", "tool_upgrade") is not { ValueKind: JsonValueKind.Object } projection ||
            !projection.TryGetProperty("next_axe_upgrade", out var detail) || detail.ValueKind != JsonValueKind.Object)
            return "tool_upgrade_quote_unavailable";

        if (moneyHeld)
        {
            var balances = CurrencyReservationLedgerService.TryReadBalances(snapshot, new List<string>());
            if (balances is null || balances[NativeShopCurrencies.Money] != NullableReadInt(projection, "money_before"))
                return "tool_upgrade_currency_projection_unavailable";
            var supply = new NativeCurrencySupplyProjection().Project(balances, owner, ledger.CurrencyReservations);
            if (supply.Status != "available" || ReadInt(detail, "price_gold") <= 0 ||
                supply.Balances.Single(b => b.CurrencyId == NativeShopCurrencies.Money).AvailableAmount < ReadInt(detail, "price_gold"))
                return "tool_upgrade_money_reserved";
        }

        var sourceSlot = ReadInt(detail, "source_slot_index", -1);
        if (held.Any(r => r.SlotIndex == sourceSlot)) return "tool_upgrade_source_reserved";
        var id = ReadString(detail, "trade_item_qualified_item_id");
        if (!held.Any(r => r.QualifiedItemId == id)) return null;
        if (!MaterialInventoryGraphReader.TryRead(snapshot, out var graph) || graph!.PlayerId != owner ||
            graph.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.NodeId != playerNode || !player.ActorUseAuthorized || player.SupplyState != "available" ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } bag)
            return "tool_upgrade_inventory_projection_unavailable";
        var material = new MaterialSupplyProjection().Project(graph, held);
        if (material.Status != "available") return "tool_upgrade_reservation_invalid";
        var stacks = material.Slots.Where(s => s.NodeId == playerNode && s.QualifiedItemId == id)
            .ToDictionary(s => s.SlotIndex);
        var seen = new HashSet<int>();
        foreach (var row in bag.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || ReadString(row, "qualified_item_id") != id) continue;
            var slot = ReadInt(row, "slot_index", -1);
            if (slot < 0 || !seen.Add(slot) || !stacks.TryGetValue(slot, out var match) ||
                match.Stack <= 0 || match.Stack != NullableReadInt(row, "stack"))
                return "tool_upgrade_trade_inventory_drifted";
        }
        var remaining = ReadInt(detail, "trade_item_amount");
        if (remaining <= 0 || seen.Count != stacks.Count ||
            stacks.Values.Sum(s => (long)s.Stack) != ReadInt(detail, "trade_item_available", -1))
            return "tool_upgrade_trade_inventory_drifted";

        // ReduceId walks the live ID index, not sorted slots. Without that index
        // a legacy snapshot must be safe for every possible first stack.
        if (!detail.TryGetProperty("trade_item_native_stacks", out var order))
            return stacks.Values.Sum(s => (long)s.AvailableQuantity) >= remaining &&
                stacks.Values.All(s => Math.Min(s.Stack, remaining) <= s.AvailableQuantity)
                ? null : "tool_upgrade_material_reserved_or_order_unknown";
        if (order.ValueKind != JsonValueKind.Array) return "tool_upgrade_trade_order_invalid";
        foreach (var row in order.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || NullableReadInt(row, "slot_index") is not int slot ||
                !seen.Remove(slot) || stacks[slot].Stack != NullableReadInt(row, "stack"))
                return "tool_upgrade_trade_order_invalid";
            int take = Math.Min(remaining, stacks[slot].Stack);
            if (take > stacks[slot].AvailableQuantity) return "tool_upgrade_material_reserved";
            remaining -= take;
        }
        return seen.Count == 0 && remaining == 0 ? null : "tool_upgrade_trade_order_invalid";
    }
}
