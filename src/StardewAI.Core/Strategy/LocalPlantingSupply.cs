using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Strategy;

// Uncommitted local work never takes ownership of a planned planting batch.
public static class LocalPlantingSupply
{
    public const string Marker = "teacher_local_planting";

    internal static string Stamp(StrategyCommitmentLedger ledger) =>
        ledger.LedgerId + ":" + ledger.Revision.ToString(CultureInfo.InvariantCulture);

    internal static bool CanSpend(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        int? slot, string? id, int? count)
    {
        if (string.IsNullOrWhiteSpace(id) || ledger is null || string.IsNullOrWhiteSpace(ledger.LedgerId) ||
            slot is not >= 0 || count is not > 0 ||
            string.IsNullOrWhiteSpace(ledger.SourceStateHash) ||
            ledger.PreparedInventoryConsumption is not null || ledger.PreparedMaterialTransfer is not null ||
            ledger.CropPlantingCommitments.Any(c => c.Status == StrategyCommitmentStatuses.Active) ||
            snapshot.SaveId.Status != FieldStatus.Available || snapshot.SaveId.Value != ledger.SaveId ||
            snapshot.PlayerId.Status != FieldStatus.Available || snapshot.PlayerId.Value != ledger.PlayerId ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } bag ||
            bag.EnumerateArray().Where(i => NullableReadInt(i, "slot_index") == slot).ToArray() is not [var item] ||
            ReadString(item, "qualified_item_id") != "(O)" + id || ReadString(item, "item_id") != id ||
            NullableReadInt(item, "stack") != count ||
            !MaterialInventoryGraphReader.TryRead(snapshot, out var graph) ||
            graph!.PlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId ||
            graph.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.NodeId != "player:" + ledger.PlayerId)
            return false;

        var supply = new MaterialSupplyProjection().Project(graph, ledger.MaterialReservations);
        return supply.Status == "available" &&
            supply.Slots.Where(s => s.NodeId == player.NodeId && s.SlotIndex == slot).ToArray() is [var source] &&
            source.QualifiedItemId == "(O)" + id && source.Stack == count && source.AvailableQuantity >= 1;
    }
}
