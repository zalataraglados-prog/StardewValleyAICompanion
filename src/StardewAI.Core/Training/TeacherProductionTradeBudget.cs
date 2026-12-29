using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

// Keep minimum grades separate until matching an acquisition. A total alone
// cannot show whether an ordinary drop would help a remaining gold-only slot.
internal sealed class TeacherMaterialGaps
{
    private readonly Dictionary<(string Item, int Minimum), long> missing = new();

    internal void Add(string item, int minimum, long quantity)
    {
        if (quantity > 0) missing[(item, minimum)] = missing.GetValueOrDefault((item, minimum)) + quantity;
    }

    // Only actual player stock can fund a backpack craft. Keep this separate
    // from the combined building, bundle and machine totals.
    internal (string Item, long Missing)? StorageIngredient { get; set; }

    internal bool Needs(string item, int quality) => missing.Keys.Any(k => k.Item == item && k.Minimum <= quality);

    internal void WriteTotals(IDictionary<string, long> totals)
    {
        foreach (var group in missing.GroupBy(m => m.Key.Item, StringComparer.Ordinal))
            totals[group.Key] = group.Sum(m => m.Value);
    }
}

internal sealed class TeacherProductionTradeBudget
{
    internal const string CollectionOnly = "teacher_first_shipment_only";
    private const string Reserved = "teacher_production_material_required";
    private readonly Dictionary<(string Item, int Slot), int> surplus = new();
    private Dictionary<(string Item, int Slot), TeacherBundleDemand.Limit> bundleFree = new();
    internal TeacherBundleChoices Choices { get; } = new();
    private string bundleStamp = string.Empty;
    private readonly Dictionary<string, string> evidence = new(StringComparer.Ordinal);
    private readonly HashSet<string> noSurplus = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> development = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Item, int Slot), int> replaceable = new();
    private Lazy<TeacherReplacementQuotes>? quotes;
    internal Dictionary<string, long> ReplacementGold { get; } = new(StringComparer.Ordinal);

    private TeacherProductionTradeBudget(SnapshotEnvelope snapshot)
    {
        if (ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } items)
            return;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || ReadBool(item, "is_empty") ||
                ReadString(item, "qualified_item_id") is not { Length: > 0 } id) continue;
            var category = NullableReadInt(item, "category");
            var uses = RecurringCraftInputs.OutputCount(snapshot.GameVersion, id, category);
            // A single possible craft (e.g. seasonal seeds) is not by itself
            // reason to withhold ordinary produce. Do not sum recipe costs.
            if (uses > 1 || category == -16 ||
                item.TryGetProperty("context_tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
                tags.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String &&
                    t.GetString() is "category_building_resources" or "category_metal_resources"))
                development[id] = uses;
        }
    }

    internal static TeacherProductionTradeBudget? Create(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        StorageExpansionDemandResult? storage, StrategyCommitmentRead? read = null,
        IDictionary<string, long>? shortfalls = null)
    {
        var gaps = shortfalls is null ? null : new TeacherMaterialGaps();
        var budget = Allocate(snapshot, ledger, storage, read, gaps);
        gaps?.WriteTotals(shortfalls!);
        return budget;
    }

    internal static TeacherMaterialGaps AcquisitionGaps(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        StrategyCommitmentRead? read)
    {
        var gaps = new TeacherMaterialGaps();
        Allocate(snapshot, ledger, StorageExpansionDemandProjection.Evaluate(snapshot), read, gaps);
        return gaps;
    }

    // Detached envelopes have no joint-calendar debits. Their proofs pin the
    // snapshot and ledger revision, even if the ledger was created on an earlier
    // frame. This check can only veto; each action still needs its own proof.
    internal static bool PreservesChoices(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        SmallModelAction[] actions)
    {
        if (ledger is null || actions.Length < 2) return true;
        var bound = actions.Where(a => a.Parameters.Any(p => p.Name == TeacherBundleTrade.Marker)).ToArray();
        if (bound.Length < 2 || !bound.All(a =>
            TeacherBundleTrade.Matches(a.OptionId, a.Parameters, snapshot.StateHash, ledger))) return true;
        var choices = Allocate(snapshot, ledger, StorageExpansionDemandProjection.Evaluate(snapshot),
            null, null, verifiedBatch: true)?.Choices;
        if (choices?.Any != true) return true;
        var spent = new Dictionary<int, int>();
        foreach (var action in bound)
        {
            string? Value(string name) => action.Parameters.FirstOrDefault(p => p.Name == name)?.Value;
            var trade = action.OptionId is "executor.ship_inventory_item_to_bin" or "executor.sell_shop_item";
            if (!int.TryParse(Value("slot_index"), out var slot)) return false;
            var quantity = 1;
            if (trade && !int.TryParse(Value("quantity"), out quantity)) return false;
            var ordinary = trade && Value(TeacherBundleTrade.Marker)?.StartsWith("first:", StringComparison.Ordinal) != true;
            if (!choices.Allows(slot, quantity, s => spent.GetValueOrDefault(s), ordinary)) return false;
            spent[slot] = spent.GetValueOrDefault(slot) + quantity;
        }
        return true;
    }

    private static TeacherProductionTradeBudget? Allocate(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        StorageExpansionDemandResult? storage, StrategyCommitmentRead? read, TeacherMaterialGaps? gaps,
        bool verifiedBatch = false)
    {
        var budget = new TeacherProductionTradeBudget(snapshot);
        var fallback = budget.development.Count > 0 ? budget : null;
        if (ledger is null || string.IsNullOrWhiteSpace(ledger.LedgerId) ||
            string.IsNullOrWhiteSpace(ledger.SourceStateHash) || string.IsNullOrWhiteSpace(snapshot.StateHash) ||
            !verifiedBatch && !(read?.Matches(snapshot, ledger) ?? (ledger.SourceStateHash == snapshot.StateHash)) ||
            snapshot.PlayerId.Status != FieldStatus.Available ||
            snapshot.SaveId.Status != FieldStatus.Available || ledger.PlayerId != snapshot.PlayerId.Value ||
            ledger.SaveId != snapshot.SaveId.Value) return fallback;
        var needs = TeacherProductionDemand.Read(snapshot, ledger, storage)
            .Where(n => n.Quantity > 0 && !string.IsNullOrWhiteSpace(n.Item)).ToArray();
        var bundles = TeacherBundleDemand.Read(snapshot, budget.Choices).ToArray();
        if ((needs.Length == 0 && bundles.Length == 0 && !budget.Choices.Any && fallback is null) ||
            !MaterialInventoryGraphReader.TryRead(snapshot, out var graph) ||
            graph!.PlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId ||
            graph.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.NodeId != "player:" + ledger.PlayerId)
            return fallback;

        var supply = new MaterialSupplyProjection().Project(graph, ledger.MaterialReservations);
        if (supply.Status != "available") return fallback;
        budget.noSurplus.UnionWith(budget.development.Keys);
        budget.quotes = new Lazy<TeacherReplacementQuotes>(() => new TeacherReplacementQuotes(snapshot, player,
            budget.evidence.Keys.Concat(budget.development.Keys).ToHashSet(StringComparer.Ordinal)));
        if (budget.development.Count > 0 &&
            !ledger.CurrencyReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active && r.CurrencyId == 0) &&
            ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) &&
            ReadStateFieldValue(snapshot, "player", "inventory") is { ValueKind: JsonValueKind.Array } inventory)
        {
            var bag = inventory.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object)
                .ToLookup(i => NullableReadInt(i, "slot_index"));
            foreach (var slot in supply.Slots.Where(s => s.NodeId == player.NodeId &&
                         s.AvailableQuantity == s.Stack && budget.development.ContainsKey(s.QualifiedItemId)))
            {
                if (bag[slot.SlotIndex].ToArray() is [var item] && ReadString(item, "qualified_item_id") == slot.QualifiedItemId &&
                    NullableReadInt(item, "stack") == slot.Stack && NullableReadInt(item, "quality") == 0)
                    budget.replaceable[(slot.QualifiedItemId, slot.SlotIndex)] = slot.Stack;
            }
        }
        var chests = graph.InventoryNodes.Where(n => n.InventoryKind == "chest")
            .Select(n => n.NodeId).ToHashSet(StringComparer.Ordinal);
        var accessible = graph.AccessPoints.Where(p => chests.Contains(p.NodeId)).GroupBy(p => p.NodeId, StringComparer.Ordinal)
            .Where(group => group.ToArray() is [{ AccessKind: "placed_chest", SpecialChestType: "None",
                ActorUseAuthorized: true, LockedByOtherPlayer: false }])
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        // The supply projection already excludes active ledger commitments.
        // Bundle sale protection below consumes a working copy of free quantities.
        // It must not erase inventory from the native backpack recipe estimate.
        if (gaps is not null && storage?.AcquisitionRequired == true &&
            needs.Where(n => n.Source == "ordinary_storage").ToArray() is [var recipe])
        {
            var available = supply.Slots.Where(s => s.NodeId == player.NodeId && s.QualifiedItemId == recipe.Item)
                .Sum(s => (long)s.AvailableQuantity);
            if (available < recipe.Quantity) gaps.StorageIngredient = (recipe.Item, recipe.Quantity - available);
        }
        if (bundles.Length > 0 || budget.Choices.Any)
        {
            budget.bundleFree = TeacherBundleDemand.Reserve(snapshot, bundles, graph, supply.Slots, player.NodeId,
                accessible, gaps, budget.Choices);
            budget.bundleStamp = TeacherBundleTrade.Stamp(snapshot.StateHash, ledger);
        }
        foreach (var group in needs.GroupBy(n => n.Item, StringComparer.Ordinal))
        {
            var stock = supply.Slots.Where(s => s.QualifiedItemId == group.Key).ToArray();
            var held = stock.Where(s => s.NodeId == player.NodeId).ToArray();
            var required = group.Sum(n => n.Quantity);
            var stored = stock.Where(s => accessible.Contains(s.NodeId)).Sum(s => (long)s.AvailableQuantity);
            var free = held.Sum(s => (long)s.AvailableQuantity);
            gaps?.Add(group.Key, 0, required - stored - free);
            if (held.Length == 0) continue;
            // A quantified use supersedes the precautionary hold. Allocate the
            // exact deficit after accessible stores and existing reservations.
            budget.development.Remove(group.Key);
            budget.noSurplus.Remove(group.Key);
            var missing = Math.Max(0, required - stored);
            if (missing == 0) continue;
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
        budget.Choices.ShareProduction(budget.surplus);
        return budget.surplus.Count > 0 || budget.development.Count > 0 || budget.bundleFree.Count > 0 ? budget : null;
    }

    internal bool TradeSurplus(string item, int slot, int amount, bool shipping, bool collectionOnly) =>
        BundleSurplus(item, slot, amount, shipping) &&
        (collectionOnly && shipping || (!surplus.TryGetValue((item, slot), out var free) || amount <= free) &&
            Choices.Allows(slot, amount, ordinaryTrade: true));

    private bool BundleSurplus(string item, int slot, int amount, bool shipping) =>
        bundleFree.TryGetValue((item, slot), out var limit) &&
        amount == (shipping ? 1 : limit.Stack) && amount <= limit.Free && Choices.Allows(slot, amount);

    internal bool GiftSurplus(string item, int slot, int stack, int quality) =>
        bundleFree.TryGetValue((item, slot), out var limit) &&
        limit.Free >= 1 && limit.Stack == stack && limit.Quality == quality && Choices.Allows(slot, 1);

    internal void GuardBundleGift(EventCandidate row)
    {
        if (bundleFree.Count == 0) return;
        var slot = row.SlotIndex;
        var item = row.QualifiedItemId;
        // A last-observed NPC can provide a travel lock but not a current gift.
        if (slot is null && row.AvailabilityClass == "last_observed_social_target_route_only")
        {
            if (!int.TryParse(row.Parameters.FirstOrDefault(p => p.Name == "continuation.slot_index")?.Value,
                    out var locked)) return;
            slot = locked;
            item = row.Parameters.FirstOrDefault(p => p.Name == "continuation.qualified_item_id")?.Value ?? "";
        }
        if (slot is not int index || !bundleFree.TryGetValue((item, index), out var limit)) return;
        if (limit.Free < 1 || !Choices.Allows(index, 1))
        {
            row.Available = false;
            row.AllowedNow = false;
            row.BlockReasons = row.BlockReasons.Append("teacher_bundle_material_required").ToArray();
        }
        else if (row.SlotIndex.HasValue && (row.Available || row.Kind == "social_gift_current" &&
                     row.BlockReasons.Contains("social_npc_not_in_player_location")))
        {
            row.Parameters = row.Parameters.Append(TeacherBundleTrade.GiftProof(bundleStamp, item, index,
                limit.Stack, limit.Quality)).ToArray();
        }
    }

    internal void Apply(string optionId, EventCandidate[] events, EconomicCandidate[] economic, List<string> notes)
    {
        var reported = new HashSet<(string, int)>();
        var shipping = optionId == "economy.ship_items";
        bool BundleHeld(string item, int? slot, int quantity, out SmallModelActionParameter? proof)
        {
            proof = null;
            if (slot is not int index || !bundleFree.TryGetValue((item, index), out var limit)) return false;
            if (BundleSurplus(item, index, quantity, shipping))
            {
                proof = TeacherBundleTrade.Proof(bundleStamp, item, index, quantity, shipping);
                return false;
            }
            if (reported.Add((item, index)))
                notes.Add($"teacher_bundle_material_required;item={item};slot={index};tradeable={limit.Free}");
            return true;
        }
        bool Held(string id, string item, int? slot, int quantity, int price, string shop)
        {
            if (development.TryGetValue(item, out var uses))
            {
                // Unclaimed is not surplus. Only compare a complete, currently
                // funded replacement; do not spend the sale proceeds in advance.
                if (slot is int index && replaceable.TryGetValue((item, index), out var stack) &&
                    quantity == (shipping ? 1 : stack) && quantity > 0 &&
                    quotes?.Value.FundedCost(item, index, quantity, shop, shipping) is long cost &&
                    cost < (long)quantity * price)
                {
                    ReplacementGold[id] = cost;
                    return false;
                }
                if (reported.Add((item, slot ?? -1)))
                    notes.Add($"teacher_development_stock_retained;item={item};slot={slot};no_proven_net_surplus" +
                        (uses > 1 ? $";recurring_craft_outputs={uses}" : ""));
                return true;
            }
            if (slot is int source && !Choices.Allows(source, quantity, ordinaryTrade: true))
            {
                if (reported.Add((item, source))) notes.Add($"teacher_bundle_material_required;item={item};slot={source}");
                return true;
            }
            if (!slot.HasValue || !surplus.TryGetValue((item, slot.Value), out var left) || quantity <= left) return false;
            if (reported.Add((item, slot.Value)))
                notes.Add($"{Reserved};slot={slot};tradeable={left};{evidence[item]}" +
                    quotes!.Value.Compare(item, slot.Value, quantity, left, price, shop, shipping));
            return true;
        }

        var exceptions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in events)
        {
            if (!row.Available && row.AllowedToday != true) continue;
            var required = BundleHeld(row.QualifiedItemId, row.SlotIndex, row.Quantity, out var proof);
            if (!required && !Held(row.CandidateId, row.QualifiedItemId, row.SlotIndex, row.Quantity, row.UnitPrice, row.ShopId))
            {
                if (proof is not null) row.Parameters = row.Parameters.Append(proof).ToArray();
                continue;
            }
            if (!required && shipping && row.Available && row.FullShipmentContributes == true &&
                noSurplus.Contains(row.QualifiedItemId) && row.Quantity == 1 && exceptions.Add(row.QualifiedItemId))
            {
                if (proof is not null && row.SlotIndex is int slot)
                    row.Parameters = row.Parameters.Append(TeacherBundleTrade.Proof(bundleStamp, row.QualifiedItemId,
                        slot, 1, true, collectionOnly: true)).ToArray();
                row.Parameters = row.Parameters.Append(new SmallModelActionParameter
                    { Name = CollectionOnly, Value = "true" }).ToArray();
                continue;
            }
            row.Available = false;
            row.AllowedNow = false;
            row.BlockReasons = row.BlockReasons.Append(required ? "teacher_bundle_material_required" : Reserved).ToArray();
        }
        foreach (var row in economic)
        {
            if (!row.Available) continue;
            var required = BundleHeld(row.QualifiedItemId, row.SlotIndex, row.Quantity, out var proof);
            if (proof is not null) row.Parameters = row.Parameters.Append(proof).ToArray();
            if (!required && !Held(row.CandidateId, row.QualifiedItemId, row.SlotIndex, row.Quantity, row.UnitPrice, row.ShopId)) continue;
            row.Available = false;
            row.BlockReasons = row.BlockReasons.Append(required ? "teacher_bundle_material_required" : Reserved).ToArray();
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
