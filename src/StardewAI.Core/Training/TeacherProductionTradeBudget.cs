using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Training;

internal sealed class TeacherProductionTradeBudget
{
    private const string CollectionOnly = "teacher_first_shipment_only";
    private const string Reserved = "teacher_production_material_required";
    private readonly Dictionary<(string Item, int Slot), int> surplus = new();
    private readonly Dictionary<string, string> evidence = new(StringComparer.Ordinal);
    private readonly HashSet<string> noSurplus = new(StringComparer.Ordinal);
    private readonly Lazy<TeacherReplacementQuotes> quotes;

    private TeacherProductionTradeBudget(SnapshotEnvelope snapshot, MaterialInventoryNode player)
    {
        quotes = new Lazy<TeacherReplacementQuotes>(() =>
            new TeacherReplacementQuotes(snapshot, player, evidence.Keys.ToHashSet(StringComparer.Ordinal)));
    }

    internal static TeacherProductionTradeBudget? Create(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        StorageExpansionDemandResult? storage)
    {
        if (string.IsNullOrWhiteSpace(ledger.LedgerId) || snapshot.PlayerId.Status != FieldStatus.Available ||
            snapshot.SaveId.Status != FieldStatus.Available || ledger.PlayerId != snapshot.PlayerId.Value ||
            ledger.SaveId != snapshot.SaveId.Value) return null;
        var needs = TeacherProductionDemand.Read(snapshot, ledger, storage)
            .Where(n => n.Quantity > 0 && !string.IsNullOrWhiteSpace(n.Item)).ToArray();
        if (needs.Length == 0 || !MaterialInventoryGraphReader.TryRead(snapshot, out var graph) ||
            graph!.PlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId ||
            graph.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.NodeId != "player:" + ledger.PlayerId)
            return null;

        var supply = new MaterialSupplyProjection().Project(graph, ledger.MaterialReservations);
        if (supply.Status != "available") return null;
        var chests = graph.InventoryNodes.Where(n => n.InventoryKind == "chest")
            .Select(n => n.NodeId).ToHashSet(StringComparer.Ordinal);
        var accessible = graph.AccessPoints.Where(p => chests.Contains(p.NodeId)).GroupBy(p => p.NodeId, StringComparer.Ordinal)
            .Where(group => group.ToArray() is [{ AccessKind: "placed_chest", SpecialChestType: "None",
                ActorUseAuthorized: true, LockedByOtherPlayer: false }])
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var budget = new TeacherProductionTradeBudget(snapshot, player);
        foreach (var group in needs.GroupBy(n => n.Item, StringComparer.Ordinal))
        {
            var stock = supply.Slots.Where(s => s.QualifiedItemId == group.Key).ToArray();
            var held = stock.Where(s => s.NodeId == player.NodeId).ToArray();
            if (held.Length == 0) continue;
            var required = group.Sum(n => n.Quantity);
            var stored = stock.Where(s => accessible.Contains(s.NodeId)).Sum(s => (long)s.AvailableQuantity);
            var missing = Math.Max(0, required - stored);
            if (missing == 0) continue;
            var free = held.Sum(s => (long)s.AvailableQuantity);
            if (free <= missing) budget.noSurplus.Add(group.Key);
            // Allocate once across the bag. Leave intact small stacks for native
            // whole-stack sales; never present each slot with the same surplus.
            foreach (var slot in held.OrderByDescending(s => s.AvailableQuantity).ThenBy(s => s.SlotIndex))
            {
                var keep = (int)Math.Min(missing, slot.AvailableQuantity);
                missing -= keep;
                if (keep > 0) budget.surplus[(group.Key, slot.SlotIndex)] = slot.AvailableQuantity - keep;
            }
            budget.evidence[group.Key] = $"item={group.Key};required={required};stored={stored};free_in_bag={free};shortfall={missing};" +
                "sources=" + string.Join(",", group.Select(n => n.Source).Distinct(StringComparer.Ordinal));
        }
        return budget.surplus.Count > 0 ? budget : null;
    }

    internal void Apply(string optionId, EventCandidate[] events, EconomicCandidate[] economic, List<string> notes)
    {
        var reported = new HashSet<(string, int)>();
        bool Held(string item, int? slot, int quantity, int price, string shop)
        {
            if (!slot.HasValue || !surplus.TryGetValue((item, slot.Value), out var left) || quantity <= left) return false;
            if (reported.Add((item, slot.Value)))
                notes.Add($"{Reserved};slot={slot};tradeable={left};{evidence[item]}" +
                    quotes.Value.Compare(item, slot.Value, quantity, left, price, shop, optionId == "economy.ship_items"));
            return true;
        }

        var exceptions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in events)
        {
            if (!row.Available && row.AllowedToday != true ||
                !Held(row.QualifiedItemId, row.SlotIndex, row.Quantity, row.UnitPrice, row.ShopId)) continue;
            if (optionId == "economy.ship_items" && row.Available && row.FullShipmentContributes == true &&
                noSurplus.Contains(row.QualifiedItemId) && row.Quantity == 1 && exceptions.Add(row.QualifiedItemId))
            {
                row.Parameters = row.Parameters.Append(new SmallModelActionParameter
                    { Name = CollectionOnly, Value = "true" }).ToArray();
                continue;
            }
            row.Available = false;
            row.AllowedNow = false;
            row.BlockReasons = row.BlockReasons.Append(Reserved).ToArray();
        }
        foreach (var row in economic)
        {
            if (!row.Available || !Held(row.QualifiedItemId, row.SlotIndex, row.Quantity, row.UnitPrice, row.ShopId)) continue;
            row.Available = false;
            row.BlockReasons = row.BlockReasons.Append(Reserved).ToArray();
        }
    }

    internal static PolicyEventCandidatePrediction[] WithoutCollectionOnly(
        PolicyEventCandidatePrediction[] rows, string[]? bound = null)
    {
        bool Exclude(PolicyEventCandidatePrediction row) => row.OptionId == "economy.ship_items" &&
            row.Parameters?.Any(p => p.Name == CollectionOnly && p.Value == "true") == true &&
            bound?.Contains(row.CandidateId, StringComparer.Ordinal) != true;
        return rows.Any(Exclude) ? rows.Where(row => !Exclude(row)).ToArray() : rows;
    }
}
