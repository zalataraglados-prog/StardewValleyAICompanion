using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    internal const string EntryWorkSlot = "reserve_entry_work_slot";

    private bool TryOfferStorageDeposit(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        OptionAvailabilityEnvelope availability)
    {
        if (ledger.PreparedMaterialTransfer is not null || DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int empty)
            return false;
        var prepare = empty > 0;
        if (prepare && (ReadStateFieldString(snapshot, "player", "location_id") != "Farm" ||
            EntryGiftCapacity.Preparation(snapshot) is null)) return false;
        // Only fill an unbound transfer. A mine supply withdrawal already has its own purpose.
        var index = Array.FindIndex(availability.Options, o =>
            o.OptionId == "inventory.transfer_item" && o.Parameters.Length == 0);
        if (index < 0 || !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } inventory ||
            !MaterialTransferIntentBinder.TryReadGraph(snapshot, out var graph) ||
            graph!.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.Capacity <= 0 || player.Capacity - player.Slots.Length != empty ||
            player.LocationId != ReadStateFieldString(snapshot, "player", "location_id"))
            return false;

        var bound = MaterialTransferIntentBinder.NodesRequiringPreparation(ledger).ToHashSet(StringComparer.Ordinal);
        if (bound.Contains(player.NodeId)) return false;
        var materials = player.Slots.Where(s => CanDepositResource(s, inventory))
            .OrderBy(s => s.Stack).ThenBy(s => s.SlotIndex).ToArray();
        if (materials.Length == 0) return false;
        var x = ReadStateFieldInt(snapshot, "player", "tile_x");
        var y = ReadStateFieldInt(snapshot, "player", "tile_y");
        var projector = new MaterialTransferProjector();
        var chests = graph.InventoryNodes.Where(n => n.InventoryKind == "chest" && n.ActorUseAuthorized &&
                n.SupplyState == "available" && n.LocationId == player.LocationId && !bound.Contains(n.NodeId) &&
                n.TileX.HasValue && n.TileY.HasValue)
            .OrderBy(n => Math.Abs(n.TileX!.Value - x) + Math.Abs(n.TileY!.Value - y))
            .ThenBy(n => n.NodeId, StringComparer.Ordinal);
        foreach (var chest in chests)
        {
            if (prepare && (ReadStateFieldIntOptional(snapshot, "player", "tile_x") is null ||
                ReadStateFieldIntOptional(snapshot, "player", "tile_y") is null ||
                Math.Abs((long)chest.TileX!.Value - x) + Math.Abs((long)chest.TileY!.Value - y) != 1)) continue;
            foreach (var slot in materials)
            {
                var intent = new MaterialTransferIntent
                {
                    SourceNodeId = player.NodeId, DestinationNodeId = chest.NodeId,
                    SourceSlotIndex = slot.SlotIndex, QualifiedItemId = slot.QualifiedItemId,
                    Quality = slot.Quality, ExpectedSourceStack = slot.Stack, Quantity = slot.Stack
                };
                if (projector.Project(graph, intent).Status != "projected") continue;
                var transfer = EvaluateOne(snapshot, new OptionAvailabilityCandidate
                {
                    OptionId = "inventory.transfer_item", Parameters = MaterialTransferIntentBinder.ToParameters(intent)
                }, ledger);
                if (!transfer.Available || transfer.EventCandidates is not [{ Available: true } row]) break;
                if (prepare && (!row.Parameters.Any(p => p.Name == "stand_tile_x" && p.Value == x.ToString()) ||
                    !row.Parameters.Any(p => p.Name == "stand_tile_y" && p.Value == y.ToString()))) continue;
                row.Parameters = row.Parameters.Append(
                    Parameter(TeacherStorage, prepare ? EntryWorkSlot : "release_inventory_slot")).ToArray();
                availability.Options[index] = transfer;
                return true;
            }
        }
        return false;
    }

    internal static bool CanDepositResource(MaterialInventorySlot slot, JsonElement inventory) =>
        slot.RuntimeType == "StardewValley.Object" && slot.Stack > 0 && slot.MaximumStackSize > 1 &&
        slot.EdibilityProjectionStatus == "exact_object_edibility" && slot.Edibility is <= 0 &&
        inventory.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object &&
            ReadNullableInt(item, "slot_index") == slot.SlotIndex &&
            ReadString(item, "qualified_item_id") == slot.QualifiedItemId &&
            ReadNullableInt(item, "quality") == slot.Quality && ReadNullableInt(item, "stack") == slot.Stack &&
            item.TryGetProperty("protected_from_auto_sell", out var flag) && flag.ValueKind == JsonValueKind.False &&
            item.TryGetProperty("context_tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
            tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.String && tag.ValueEquals("category_building_resources")));
}
