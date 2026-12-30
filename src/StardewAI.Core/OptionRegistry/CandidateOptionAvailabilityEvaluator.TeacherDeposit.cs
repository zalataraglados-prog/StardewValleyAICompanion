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
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    internal const string YieldWorkSlot = "reserve_local_yield_space";
    internal const string EntryWorkSlot = "reserve_entry_work_slot";

    internal bool TryOfferStorageDeposit(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        OptionAvailabilityEnvelope availability)
    {
        if (ledger.PreparedMaterialTransfer is not null || DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int empty)
            return false;
        var prepare = empty > 0;
        var entry = prepare && ReadStateFieldString(snapshot, "player", "location_id") == "Farm" &&
            EntryGiftCapacity.Preparation(snapshot) is not null;
        if (prepare && !entry && empty != 1) return false;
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
        // Preserve the original building-material order. A recurring ingredient
        // is a fallback only when the bag is already full.
        var ordinary = player.Slots
            .Select(s => (Slot: s, Kind: DepositKind(snapshot, s, inventory, prepare ? null : snapshot.GameVersion, allowSeed: false)))
            .Where(x => x.Kind.HasValue).OrderBy(x => x.Kind)
            .ThenBy(x => x.Slot.Stack).ThenBy(x => x.Slot.SlotIndex).Select(x => x.Slot).ToArray();
        if (entry && ordinary.Length == 0) return false;
        // Preserve the ordinary order unless it would strand a proven minimum
        // yield. Consider sale-protected tree seeds only for that comparison.
        var materials = ordinary;
        var yieldSlots = 0;
        HashSet<string>[] protectedOutputs = [];
        if (!entry && (empty == 1 || ordinary.Length == 0))
        {
            // No ordinary full-bag release, or one slot left at the chest.
            // Prove all remaining stacks can move before offering just the
            // first. A new snapshot must justify another deposit independently.
            yieldSlots = 2 - empty;
            var safe = player.Slots
                .Select(s => (Slot: s, Kind: DepositKind(snapshot, s, inventory, snapshot.GameVersion)))
                .Where(s => s.Kind.HasValue && s.Slot.Stack <= s.Slot.MaximumStackSize)
                .OrderBy(s => s.Kind).ThenBy(s => s.Slot.Stack).ThenBy(s => s.Slot.SlotIndex)
                .Select(s => s.Slot).ToArray();
            if (safe.Length < yieldSlots) return false;
            protectedOutputs = DailyPlanCompiler.LocalYieldRoom(snapshot, availability)
                .Where(job => job.Slots == 2).Select(job => job.Outputs).ToArray();
            if (protectedOutputs.Length == 0) return false;
            materials = safe;
        }
        else if (!prepare)
        {
            var keep = DailyPlanCompiler.StacksNeededAfterDeposit(snapshot, availability);
            if (keep.Contains(ordinary[0].SlotIndex))
            {
                var spare = player.Slots.Where(s => !keep.Contains(s.SlotIndex) &&
                    DepositKind(snapshot, s, inventory, snapshot.GameVersion) == DepositMaterial.StoredTreeSeed)
                    .OrderBy(s => s.Stack).ThenBy(s => s.SlotIndex);
                materials = ordinary.Where(s => !keep.Contains(s.SlotIndex)).Concat(spare)
                    .Concat(ordinary.Where(s => keep.Contains(s.SlotIndex))).ToArray();
            }
        }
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
            MaterialTransferIntent ToChest(MaterialInventorySlot slot) => new()
            {
                SourceNodeId = player.NodeId, DestinationNodeId = chest.NodeId,
                SourceSlotIndex = slot.SlotIndex, QualifiedItemId = slot.QualifiedItemId,
                Quality = slot.Quality, ExpectedSourceStack = slot.Stack, Quantity = slot.Stack
            };
            // Preserve material order, but choose only after checking this chest.
            // Existing partial piles may accept a later stack even with no free slots.
            var projections = new Dictionary<int, MaterialTransferProjection>();
            MaterialTransferProjection Quote(MaterialInventorySlot slot)
            {
                if (!projections.TryGetValue(slot.SlotIndex, out var result))
                    projections[slot.SlotIndex] = result = projector.Project(graph, ToChest(slot));
                return result;
            }
            bool FitsOneJob(MaterialInventorySlot slot, MaterialTransferProjection first)
            {
                foreach (var outputs in protectedOutputs)
                {
                    if (outputs.Contains(slot.QualifiedItemId)) continue;
                    if (yieldSlots == 1) return true;
                    foreach (var other in materials)
                    {
                        if (other.SlotIndex == slot.SlotIndex || outputs.Contains(other.QualifiedItemId)) continue;
                        if (MaterialTransferProjector.FitTogether(chest, slot, first, other, Quote(other))) return true;
                    }
                }
                return false;
            }
            foreach (var slot in materials)
            {
                var first = Quote(slot);
                if (first.Status != "projected" || yieldSlots > 0 && !FitsOneJob(slot, first)) continue;
                var intent = ToChest(slot);
                var transfer = EvaluateOne(snapshot, new OptionAvailabilityCandidate
                {
                    OptionId = "inventory.transfer_item", Parameters = MaterialTransferIntentBinder.ToParameters(intent)
                }, ledger);
                if (!transfer.Available || transfer.EventCandidates is not [{ Available: true } row]) continue;
                if (prepare && (!row.Parameters.Any(p => p.Name == "stand_tile_x" && p.Value == x.ToString()) ||
                    !row.Parameters.Any(p => p.Name == "stand_tile_y" && p.Value == y.ToString()))) continue;
                row.Parameters = row.Parameters.Append(
                    Parameter(TeacherStorage, entry ? EntryWorkSlot : yieldSlots > 0 ? YieldWorkSlot : "release_inventory_slot")).ToArray();
                availability.Options[index] = transfer;
                return true;
            }
        }
        return false;
    }

    private enum DepositMaterial { Building, RecurringIngredient, StoredTreeSeed }

    internal static bool CanDepositResource(SnapshotEnvelope snapshot, MaterialInventorySlot slot, JsonElement inventory,
        string? fullBagVersion = null) => DepositKind(snapshot, slot, inventory, fullBagVersion).HasValue;

    // A special order can use a carried stack before any ledger reservation exists.
    // Reuse the same context-tag rules as the native drop box, delivery and shipping binders.
    private static bool OrderNeedsStack(SnapshotEnvelope snapshot, JsonElement item)
    {
        // Older inventory-only planning inputs contain no quest section.
        if (!snapshot.State.TryGetValue("quests", out var quests) || quests.ValueKind != JsonValueKind.Object ||
            !quests.TryGetProperty("special_orders", out _)) return false;
        if (!TryReadStrictStateFieldValue(snapshot, "quests", "special_orders", out var orders) ||
            orders.ValueKind != JsonValueKind.Array) return true;
        foreach (var row in orders.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) return true;
            var state = ReadString(row, "quest_state");
            if (state is "Complete" or "Failed" or "1" or "2" || ReadBool(row, "ready_for_removal") == true) continue;
            if (state is not ("InProgress" or "0") ||
                !row.TryGetProperty("objectives", out var objectives) || objectives.ValueKind != JsonValueKind.Array)
                return true;
            foreach (var objective in objectives.EnumerateArray())
            {
                if (objective.ValueKind != JsonValueKind.Object) return true;
                var kind = ReadString(objective, "runtime_type");
                if (kind is not ("DonateObjective" or "DeliverObjective" or "ShipObjective") ||
                    ReadBool(objective, "complete") == true || ReadBool(objective, "fail_on_completion") == true ||
                    ReadNullableInt(objective, "max_count") is int count && count > 0 &&
                    ReadNullableInt(objective, "current_count") >= count) continue;
                if (!objective.TryGetProperty("per_type_fields", out var fields) ||
                    fields.ValueKind != JsonValueKind.Object || ReadBool(fields, "available") != true ||
                    !fields.TryGetProperty("acceptable_context_tag_sets", out var sets) ||
                    sets.ValueKind != JsonValueKind.Array || sets.GetArrayLength() == 0 ||
                    sets.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(x.GetString()))) return true;
                var tags = sets.EnumerateArray().Select(t => t.GetString()!).ToArray();
                if (kind == "DonateObjective" ? QuestContextTagMatcher.MatchesDonateObjective(item, tags)
                    : QuestContextTagMatcher.Matches(item, tags)) return true;
            }
        }
        return false;
    }

    private static DepositMaterial? DepositKind(SnapshotEnvelope snapshot, MaterialInventorySlot slot, JsonElement inventory,
        string? fullBagVersion, bool allowSeed = true)
    {
        if (slot.RuntimeType != "StardewValley.Object" || slot.Stack <= 0 || slot.MaximumStackSize <= 1 ||
            slot.EdibilityProjectionStatus != "exact_object_edibility" || slot.Edibility is not <= 0)
            return null;
        if (inventory.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object &&
                ReadNullableInt(item, "slot_index") == slot.SlotIndex).Take(2).ToArray() is not [var item] ||
            ReadString(item, "qualified_item_id") != slot.QualifiedItemId ||
            ReadNullableInt(item, "quality") != slot.Quality || ReadNullableInt(item, "stack") != slot.Stack ||
            !item.TryGetProperty("context_tags", out var tags) || tags.ValueKind != JsonValueKind.Array ||
            OrderNeedsStack(snapshot, item))
            return null;
        if (ReadNullableBool(item, "protected_from_auto_sell") != false)
            return allowSeed && fullBagVersion is not null && CanStowTreeSeed(snapshot, slot, item, tags)
                ? DepositMaterial.StoredTreeSeed : null;
        if (tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.String &&
            tag.ValueEquals("category_building_resources"))) return DepositMaterial.Building;

        // A forage category alone cannot identify an ingredient. Reuse the
        // versioned item + category evidence that also informs production stock.
        if (fullBagVersion is null || ReadNullableBool(item, "object_quest_item") != false ||
            ReadNullableBool(item, "special_item") != false || ReadNullableBool(item, "object_big_craftable") != false ||
            slot.ContextTagsProjectionStatus != "exact_item_get_context_tags" || slot.ContextTags is not { Length: > 0 } ||
            !tags.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String &&
                t.GetString() is { } tag && tag.StartsWith("category_", StringComparison.Ordinal) && slot.ContextTags.Contains(tag)) ||
            RecurringCraftInputs.OutputCount(fullBagVersion, slot.QualifiedItemId, ReadNullableInt(item, "category")) <= 1)
            return null;
        return DepositMaterial.RecurringIngredient;
    }

    // A sale restriction alone does not consume a tree seed. No crop stock,
    // mixed protection reason, delivery, donation or unverified seed is eligible.
    private static bool CanStowTreeSeed(SnapshotEnvelope snapshot, MaterialInventorySlot slot,
        JsonElement item, JsonElement tags)
    {
        const string seedTag = "tree_seed_item";
        if (ReadNullableBool(item, "protected_from_auto_sell") != true ||
            !item.TryGetProperty("auto_sell_protection_reasons", out var reasons) ||
            reasons.ValueKind != JsonValueKind.Array || reasons.GetArrayLength() != 1 ||
            reasons[0].ValueKind != JsonValueKind.String ||
            !reasons[0].ValueEquals("plantable_seed_requires_explicit_surplus_authorization") ||
            ReadNullableBool(item, "object_quest_item") != false || ReadNullableBool(item, "special_item") != false ||
            ReadNullableBool(item, "object_big_craftable") != false || ReadNullableInt(item, "category") != -74 ||
            slot.ContextTagsProjectionStatus != "exact_item_get_context_tags" ||
            slot.ContextTags is not { Length: > 0 } || !slot.ContextTags.Contains(seedTag) ||
            !tags.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.ValueEquals(seedTag)) ||
            !TryReadStrictStateFieldValue(snapshot, "player", "seed_inventory", out var seeds) ||
            seeds.ValueKind != JsonValueKind.Array ||
            seeds.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object &&
                ReadNullableInt(s, "slot_index") == slot.SlotIndex).Take(2).ToArray() is not [var seed] ||
            ReadNullableBool(seed, "crop_catalog_match") != false ||
            ReadString(seed, "qualified_item_id") != slot.QualifiedItemId ||
            ReadNullableInt(seed, "stack") != slot.Stack || ReadNullableInt(seed, "quality") != slot.Quality)
            return false;
        return DailyPlanCompiler.FreeOfCarriedDemand(snapshot, slot.QualifiedItemId,
            slot.SlotIndex, slot.Quality, slot.Stack);
    }
}
