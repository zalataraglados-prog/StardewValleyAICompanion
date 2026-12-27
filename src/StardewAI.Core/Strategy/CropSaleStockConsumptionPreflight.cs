using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Strategy;

// The crop protocol checks the whole projection. Other commitments protect
// their own player slots only; they don't authorize a crop transfer or sale.
internal sealed class PlayerMaterialClaimScope
{
    private readonly MaterialReservation[] claims;
    private readonly bool cropStock;

    private PlayerMaterialClaimScope(MaterialReservation[] claims)
    {
        this.claims = claims;
        cropStock = claims.Any(row => CropSaleStockReservationContract.TryRead(row, out _));
    }

    internal static PlayerMaterialClaimScope? Read(StrategyCommitmentLedger ledger, SnapshotEnvelope? current = null)
    {
        if (ledger.MaterialReservations is not { Length: > 0 }) return null;
        var node = "player:" + ledger.PlayerId;
        // A mismatched header must not hide a claim on the actor's actual slot
        // before the identity checks run. Other inventory nodes stay unrelated.
        var actor = current?.PlayerId.Status == FieldStatus.Available ? "player:" + current.PlayerId.Value : node;
        var rows = ledger.MaterialReservations.Where(row => row.Status == StrategyCommitmentStatuses.Active &&
            (row.NodeId == node || row.NodeId == actor)).ToArray();
        return rows.Length == 0 ? null : new(rows);
    }

    internal bool Guards(int slot) => cropStock || claims.Any(row => row.SlotIndex == slot);
    internal bool HasOtherClaim(int slot) => claims.Any(row => row.SlotIndex == slot &&
        !CropSaleStockReservationContract.TryRead(row, out _));
    internal string Reserved => cropStock ? "inventory_item_reserved_for_crop_sale" : "inventory_item_reserved_for_other_goal";
    internal string Unavailable => cropStock ? "crop_sale_stock_material_supply_unavailable" : "reserved_material_supply_unavailable";
}

public static class CropSaleStockConsumptionPreflight
{
    // A connector only checks supply for a bound gift. The terminal rechecks
    // the slot on arrival; travel itself neither consumes nor reserves a unit.
    internal static string? SocialItemKind(string optionId, Func<string, string?> read)
    {
        if (optionId == "executor.social_interact")
        {
            var kind = read("social_action_kind");
            return kind is "gift" or "bouquet" or "propose_marriage" or "propose_roommate" ? kind : null;
        }
        if (optionId == "executor.quest_npc_interact")
            return read("quest_interaction_kind") == "gift" ? "gift" : null;
        if (optionId != "executor.traverse_connector") return null;
        return read("continuation.option_id") switch
        {
            "quest.advance" when read("quest_interaction_kind") == "gift" => "gift",
            "social.gift_npc" when !string.IsNullOrEmpty(read("continuation.slot_index")) => "gift",
            _ => null
        };
    }

    internal static bool IsTrade(string optionId) =>
        optionId is "executor.sell_shop_item" or "executor.ship_inventory_item_to_bin";

    public static string[] Evaluate(string optionId, SmallModelActionParameter[] parameters,
        SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger, StrategyCommitmentRead? read = null) =>
        Check(optionId, parameters, snapshot, ledger, liveTrade: false, read);

    // At dispatch the repository has re-read the ledger. Its creation hash may
    // predate travel to the bin; check the current inventory and graph together.
    internal static string[] RecheckTrade(string optionId, SmallModelActionParameter[] parameters,
        SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger) =>
        Check(optionId, parameters, snapshot, ledger, liveTrade: true);

    private static string[] Check(string optionId, SmallModelActionParameter[] parameters,
        SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger, bool liveTrade, StrategyCommitmentRead? read = null)
    {
        var social = SocialItemKind(optionId, name => ReadParameter(parameters, name));
        var consumesOne = social != null || optionId is "social.gift_npc" or "social.advance_partnership" or "executor.consume_food";
        var trade = IsTrade(optionId);
        if ((!consumesOne && !trade) || ledger is null || PlayerMaterialClaimScope.Read(ledger, trade ? snapshot : null) is not { } scope)
            return Array.Empty<string>();
        var prefix = optionId == "executor.traverse_connector" ? "continuation." : "";
        var slots = parameters.Where(row => row.Name == prefix + "slot_index").ToArray();
        var items = parameters.Where(row => row.Name == prefix + "qualified_item_id").ToArray();
        if (slots.Length != 1 || items.Length != 1 || string.IsNullOrWhiteSpace(items[0].Value) ||
            !int.TryParse(slots[0].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index < 0)
            return new[] { "crop_sale_stock_consumption_intent_unavailable" };
        // Dedicated crop settlement owns its terminal actions. A new ordinary
        // claim on this slot still invalidates a stale automatic trade.
        if (trade ? !scope.HasOtherClaim(index) : !scope.Guards(index)) return Array.Empty<string>();
        var required = 1;
        if (trade)
        {
            var amounts = parameters.Where(row => row.Name == "quantity").ToArray();
            if (amounts.Length != 1 || !int.TryParse(amounts[0].Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out required) || required < 1)
                return new[] { "reserved_material_trade_quantity_unavailable" };
        }
        // A gift can be rebound after travel without a ledger edit. Its source
        // is the current bag and matching material graph, not the last edit's frame.
        var gift = optionId == "social.gift_npc" || social == "gift";
        if (snapshot.SaveId.Status != FieldStatus.Available || snapshot.PlayerId.Status != FieldStatus.Available ||
            snapshot.SaveId.Value != ledger.SaveId || snapshot.PlayerId.Value != ledger.PlayerId ||
            (!liveTrade && !gift && !StrategyCommitmentRead.IsCurrent(snapshot, ledger, trade ? read : null)) ||
            !MaterialInventoryGraphReader.TryRead(snapshot, out var graph) ||
            graph!.PlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId)
            return new[] { scope.Unavailable };
        var supply = new MaterialSupplyProjection().Project(graph, ledger.MaterialReservations);
        var node = graph.InventoryNodes.Where(row => row.NodeId == "player:" + ledger.PlayerId).ToArray();
        var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
        if (supply.Status != "available" || node.Length != 1 || node[0].InventoryKind != "player_inventory" ||
            node[0].OwnerPlayerId != graph.PlayerId || inventory?.ValueKind != JsonValueKind.Array)
            return new[] { scope.Unavailable };
        var physical = node[0].Slots.Where(row => row.SlotIndex == index && row.QualifiedItemId == items[0].Value).ToArray();
        var actual = inventory.Value.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty("slot_index", out var slot) && slot.TryGetInt32(out var number) && number == index).ToArray();
        if (physical.Length != 1 || actual.Length != 1 ||
            !actual[0].TryGetProperty("qualified_item_id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() != items[0].Value ||
            !actual[0].TryGetProperty("stack", out var stack) || !stack.TryGetInt32(out var count) || count != physical[0].Stack ||
            !actual[0].TryGetProperty("quality", out var quality) || !quality.TryGetInt32(out var grade) || grade != physical[0].Quality)
            return new[] { scope.Unavailable };
        var available = supply.Slots.Single(row => row.NodeId == node[0].NodeId && row.SlotIndex == index);
        return available.AvailableQuantity >= required ? Array.Empty<string>() : new[] { scope.Reserved };
    }
}
