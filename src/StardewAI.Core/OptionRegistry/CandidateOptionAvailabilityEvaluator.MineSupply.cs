using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    internal const string MineSupply = "grandpa_skull_key_supply";

    private static IEnumerable<string> MissingMineSupplies(JsonElement inventory, MaterialInventoryNode player)
    {
        var held = inventory.EnumerateArray().Where(item =>
            item.ValueKind == JsonValueKind.Object && ReadInt(item, "stack") > 0).ToArray();
        if (!held.Any(item => ReadString(item, "runtime_type") == "StardewValley.Tools.Pickaxe"))
            yield return "pickaxe";
        // Scythes share the MeleeWeapon runtime type but the reactive executor excludes them.
        if (!held.Any(item => ReadString(item, "runtime_type") == "StardewValley.Tools.MeleeWeapon" &&
            item.TryGetProperty("context_tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
            tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.String && tag.ValueEquals("category_weapon"))))
            yield return "weapon";
        if (!player.Slots.Any(slot => IsMineSupply(slot, "food") &&
            held.Any(item => ReadInt(item, "slot_index") == slot.SlotIndex &&
                ReadString(item, "qualified_item_id") == slot.QualifiedItemId)))
            yield return "food";
    }

    private static bool IsMineSupply(MaterialInventorySlot slot, string kind) =>
        slot.Stack > 0 && kind switch
        {
            "pickaxe" => slot.RuntimeType == "StardewValley.Tools.Pickaxe",
            "weapon" => slot.RuntimeType == "StardewValley.Tools.MeleeWeapon" &&
                slot.ContextTags.Contains("category_weapon", StringComparer.Ordinal),
            "food" => slot.RuntimeType == "StardewValley.Object" && slot.Edibility > 0 &&
                slot.EdibilityProjectionStatus == "exact_object_edibility",
            _ => false
        };

    private static OptionAvailabilityCandidate? MineSupplyRequest(MaterialInventoryGraph graph,
        MaterialInventoryNode player, string[] missing, StrategyCommitmentLedger? ledger)
    {
        if (ledger?.PreparedMaterialTransfer is not null) return null;
        var bound = MaterialTransferIntentBinder.NodesRequiringPreparation(ledger).ToHashSet(StringComparer.Ordinal);
        if (bound.Contains(player.NodeId)) return null;
        var supply = new MaterialSupplyProjection().Project(graph, ledger?.MaterialReservations);
        if (supply.Status != "available") return null;

        var freeSlots = supply.Slots.Where(s => s.AvailableQuantity > 0)
            .Select(s => (s.NodeId, s.SlotIndex, s.QualifiedItemId)).ToHashSet();
        var sources = (from chest in graph.InventoryNodes
                      where chest.InventoryKind == "chest" && chest.ActorUseAuthorized && chest.SupplyState == "available"
                      where !bound.Contains(chest.NodeId)
                      from slot in chest.Slots
                      where freeSlots.Contains((chest.NodeId, slot.SlotIndex, slot.QualifiedItemId))
                      where missing.Any(kind => IsMineSupply(slot, kind))
                      orderby chest.LocationId == player.LocationId descending, slot.SalePrice, slot.SlotIndex
                      select (chest, slot)).ToArray();
        if (missing.Any(kind => !sources.Any(source => IsMineSupply(source.slot, kind)))) return null;
        foreach (var (chest, slot) in sources)
        {
            if (!IsMineSupply(slot, missing[0])) continue;
            var intent = new MaterialTransferIntent
            {
                SourceNodeId = chest.NodeId, DestinationNodeId = player.NodeId,
                SourceSlotIndex = slot.SlotIndex, QualifiedItemId = slot.QualifiedItemId,
                Quality = slot.Quality, ExpectedSourceStack = slot.Stack, Quantity = 1
            };
            var projection = new MaterialTransferProjector().Project(graph, intent);
            var parameters = MaterialTransferIntentBinder.ToParameters(intent).Append(Parameter(MineSupply, missing[0]));
            if (projection.BlockingReasons is ["material_transfer_player_not_in_chest_location"])
                parameters = parameters.Append(Parameter(MaterialTransferIntentBinder.PhaseParameter,
                    MaterialTransferIntentBinder.ApproachPhase));
            else if (projection.Status != "projected") continue;
            return new OptionAvailabilityCandidate { OptionId = "inventory.transfer_item", Parameters = parameters.ToArray() };
        }
        return null;
    }
}
