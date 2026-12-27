using System;
using System.Globalization;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class DonationMaterialSupply
{
    internal static bool IsDonation(string optionId, Func<string, string?> read) => optionId switch
    {
        "executor.donate_community_center_item" or "executor.donate_field_office_piece" or
            "executor.quest_drop_box_donate" => true,
        "executor.quest_npc_interact" => read("quest_interaction_kind") == "offer_item",
        "executor.traverse_connector" => read("continuation.option_id") switch
        {
            "community_center.donate_bundle_items" => !string.IsNullOrEmpty(read("continuation.bundle_ingredient_index")),
            "island.field_office_donate" => true,
            "quest.advance" => read("quest_interaction_kind") == "offer_item" || !string.IsNullOrEmpty(read("quest_drop_box_id")),
            _ => false
        },
        _ => false
    };

    internal static bool AllowsCommand(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger,
        string optionId, SmallModelActionParameter[] parameters)
    {
        var route = optionId == "executor.traverse_connector";
        var prefix = route ? "continuation." : "";
        var source = route ? ReadParameter(parameters, "continuation.option_id") : optionId;
        if (source is "community_center.donate_bundle_items" or "executor.donate_community_center_item" &&
            !TeacherBundleChoices.DonationStillBound(snapshot, ledger, parameters, prefix)) return false;
        var item = ReadParameter(parameters, prefix + "qualified_item_id");
        if (source is "quest.advance" or "executor.quest_drop_box_donate" or "executor.quest_npc_interact")
        {
            int? quantity;
            if (source == "executor.quest_drop_box_donate" ||
                route && !string.IsNullOrEmpty(ReadParameter(parameters, "quest_drop_box_id")))
                quantity = ReadIntParameter(parameters, "quest_drop_box_expected_accepted_count");
            else
            {
                quantity = ReadIntParameter(parameters, "quest_expected_target_count");
                if (ReadParameter(parameters, "quest_family") == "special_order")
                    quantity -= ReadIntParameter(parameters, "quest_expected_current_count");
            }
            return Allows(snapshot, ledger, ReadIntParameter(parameters, prefix + "slot_index"), item,
                ReadIntParameter(parameters, prefix + "item_stack_before"), quantity);
        }
        var piece = source is "executor.donate_field_office_piece" or "island.field_office_donate";
        return Allows(snapshot, ledger, ReadIntParameter(parameters, prefix + "inventory_slot_index"), item,
            ReadIntParameter(parameters, prefix + "expected_stack_before"),
            piece ? 1 : ReadIntParameter(parameters, prefix + "required_stack"),
            ReadIntParameter(parameters, prefix + "expected_item_quality"));
    }

    // The native click consumes the quoted quantity from this stack. A matching
    // goal alone grants no right to use another decision's reservation.
    internal static bool Allows(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger,
        int? slot, string? item, int? stack, int? quantity, int? quality = null)
    {
        var free = Available(snapshot, ledger, slot, item, stack, quality);
        return !free.HasValue || quantity is > 0 && quantity <= free.Value;
    }

    // Null means this stack is outside the reservation scope, not an inventory estimate.
    internal static int? Available(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger,
        int? slot, string? item, int? stack, int? quality)
    {
        if (ledger is null || !ledger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active))
            return null;
        if (slot is null or < 0 || string.IsNullOrWhiteSpace(item) || string.IsNullOrWhiteSpace(ledger.PlayerId) ||
            snapshot is not null && (ledger.SaveId != StrategyCommitmentLedgerSupport.SaveId(snapshot) ||
                ledger.PlayerId != StrategyCommitmentLedgerSupport.PlayerId(snapshot)))
            return 0;

        var node = "player:" + ledger.PlayerId;
        var claims = ledger.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == node && r.SlotIndex == slot).ToArray();
        if (claims.Length == 0) return null;
        if (stack is null or < 1 || claims.Any(r => r.QualifiedItemId != item || r.Quantity <= 0)) return 0;

        if (snapshot is null)
            return (int)Math.Max(0L, stack.Value - claims.Sum(r => (long)r.Quantity));

        if (!MaterialInventoryGraphReader.TryRead(snapshot, out var graph) || graph is null ||
            graph.PlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId) return 0;
        var supply = new MaterialSupplyProjection().Project(graph, claims);
        if (supply.Status != "available" ||
            quality.HasValue && !graph.InventoryNodes.Where(n => n.NodeId == node).SelectMany(n => n.Slots)
                .Any(row => row.SlotIndex == slot && row.Quality == quality.Value)) return 0;
        return supply.Slots.FirstOrDefault(row => row.NodeId == node && row.SlotIndex == slot &&
            row.QualifiedItemId == item && row.Stack == stack)?.AvailableQuantity ?? 0;
    }
}
