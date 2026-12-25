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
        return NativeIdReductionSupply.Check(snapshot, held, owner, detail, id, ReadInt(detail, "trade_item_amount"),
            ReadInt(detail, "trade_item_available", -1), "trade_item_native_stacks", "tool_upgrade");
    }
}
