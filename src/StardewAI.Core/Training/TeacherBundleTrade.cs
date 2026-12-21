using System;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.Training;

// Only autonomous producers issue this parameter. Manual orders retain their own contract.
public static class TeacherBundleTrade
{
    public const string Marker = "teacher_bundle_surplus";

    internal static string Stamp(string hash, StrategyCommitmentLedger ledger) =>
        FormattableString.Invariant($"{hash}:{ledger.LedgerId}:{ledger.Revision}");

    internal static SmallModelActionParameter Proof(string stamp, string item, int slot, int quantity, bool shipping) =>
        new() { Name = Marker, Value = FormattableString.Invariant($"{stamp}:{shipping}:{slot}:{quantity}:{item}") };

    internal static SmallModelActionParameter GiftProof(string stamp, string item, int slot, int stack, int quality) =>
        new() { Name = Marker, Value = FormattableString.Invariant($"{stamp}:gift:{slot}:{stack}:{quality}:{item}") };

    internal static bool Matches(PolicyEventCandidatePrediction row, string hash, StrategyCommitmentLedger? ledger) =>
        row.Parameters?.Any(p => p.Name == Marker) != true ||
        ledger is not null && row.SlotIndex is int slot &&
        row.Parameters.Where(p => p.Name == Marker).ToArray() is [var proof] &&
        (row.OptionId is "social.gift_npc" or "quest.advance"
            ? row.Quantity == 1 && MatchesGift(row.Parameters, hash, ledger, row.QualifiedItemId, slot, null, null)
            : proof.Value == Proof(Stamp(hash, ledger), row.QualifiedItemId, slot, row.Quantity,
                row.OptionId == "economy.ship_items").Value);

    private static bool MatchesGift(SmallModelActionParameter[] parameters, string hash,
        StrategyCommitmentLedger ledger, string item, int slot, SnapshotEnvelope? current, StrategyCommitmentRead? read)
    {
        string? Unique(string name) => parameters.Where(p => p.Name == name).ToArray() is [var p] ? p.Value : null;
        if (slot < 0 || string.IsNullOrWhiteSpace(item) || Unique("qualified_item_id") != item ||
            !int.TryParse(Unique("slot_index"), out var index) || index != slot ||
            !int.TryParse(Unique("item_stack_before"), out var stack) || stack <= 0 ||
            !int.TryParse(Unique("item_quality"), out var quality) || quality < 0 ||
            Unique(Marker) != GiftProof(Stamp(hash, ledger), item, slot, stack, quality).Value) return false;
        return current is null || TeacherProductionTradeBudget.Create(current, ledger, null, read)
            ?.GiftSurplus(item, slot, stack, quality) == true;
    }

    internal static bool Matches(string option, SmallModelActionParameter[] parameters,
        string hash, StrategyCommitmentLedger? ledger, SnapshotEnvelope? current = null, StrategyCommitmentRead? read = null)
    {
        string? Unique(string name) => parameters.Where(p => p.Name == name).ToArray() is [var p] ? p.Value : null;
        if (ledger is null) return false;
        if (option is "executor.social_interact" or "executor.quest_npc_interact")
            return Unique(option == "executor.social_interact" ? "social_action_kind" : "quest_interaction_kind") == "gift" &&
                int.TryParse(Unique("slot_index"), out var giftSlot) &&
                MatchesGift(parameters, hash, ledger, Unique("qualified_item_id") ?? "", giftSlot, current, read);
        if (option is not ("executor.ship_inventory_item_to_bin" or "executor.sell_shop_item") ||
            !int.TryParse(Unique("slot_index"), out var slot) || slot < 0 ||
            !int.TryParse(Unique("quantity"), out var amount) || amount <= 0 ||
            Unique("qualified_item_id") is not { Length: > 0 } item ||
            Unique(Marker) != Proof(Stamp(hash, ledger), item, slot, amount,
                option == "executor.ship_inventory_item_to_bin").Value)
            return false;
        if (current is null) return true;

        // Walking to the bin can change the state hash. Check the current free
        // quantity rather than either trusting the old stock or vetoing movement.
        var budget = TeacherProductionTradeBudget.Create(current, ledger,
            StorageExpansionDemandProjection.Evaluate(current), read);
        return budget?.BundleSurplus(item, slot, amount, option == "executor.ship_inventory_item_to_bin") == true;
    }
}
