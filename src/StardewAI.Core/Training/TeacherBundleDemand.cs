using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

internal static class TeacherBundleDemand
{
    internal sealed record Need(string Item, int Quantity, int MinimumQuality);
    internal readonly record struct Limit(int Free, int Stack, int Quality);

    internal static IEnumerable<Need> Read(SnapshotEnvelope snapshot, TeacherBundleChoices choices)
    {
        const string section = "world_progress", field = "community_center";
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, section, field)) ||
            ReadStateFieldValue(snapshot, section, field) is not { ValueKind: JsonValueKind.Object } center ||
            ReadString(center, "max_grandpa_score_route") != "community_center" ||
            ReadString(center, "route_state") is not ("undecided" or "community_center_locked") ||
            ReadBool(center, "joja_membership_received") || ReadBool(center, "joja_membership_pending") ||
            ReadBool(center, "completed", true) || ReadBool(center, "community_center_complete_native") ||
            ReadBool(center, "community_center_complete_flag_received_or_pending") ||
            !center.TryGetProperty("areas_complete", out var areas) || areas.ValueKind != JsonValueKind.Array ||
            !center.TryGetProperty("bundle_rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            yield break;

        var remoteNotes = TeacherBundleChoices.RemoteNotes(center, rows);
        // Completion areas, not note visibility, define the route. The post-restoration
        // bundle is outside this vector. Duplicate bundle identities are not additive.
        foreach (var group in rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object)
                     .GroupBy(r => NullableReadInt(r, "bundle_id")))
        {
            if (group.Key is not >= 0 || group.ToArray() is not [var row] ||
                ReadString(row, "projection_status") != "exact" ||
                NullableReadInt(row, "area_id") is not int area || area < 0 || area >= areas.GetArrayLength() ||
                areas[area].ValueKind != JsonValueKind.False || ReadBool(row, "area_complete", true) ||
                ReadBool(row, "complete", true) ||
                !row.TryGetProperty("ingredients", out var slots) || slots.ValueKind != JsonValueKind.Array ||
                NullableReadInt(row, "required_slot_count") is not int required || required <= 0 || required > slots.GetArrayLength())
                continue;

            var entries = slots.EnumerateArray().ToArray();
            if (entries.Where((slot, index) => slot.ValueKind != JsonValueKind.Object ||
                    NullableReadInt(slot, "ingredient_index") != index ||
                    !slot.TryGetProperty("completed", out var done) ||
                    done.ValueKind is not (JsonValueKind.True or JsonValueKind.False)).Any() ||
                NullableReadInt(row, "completed_ingredient_count") != entries.Count(s => ReadBool(s, "completed")))
                continue;
            if (required < entries.Length)
            {
                choices.ReadOffers(center, row, entries, required, remoteNotes?.GetValueOrDefault(area));
                continue;
            }
            foreach (var slot in entries)
                if (Unfinished(slot) is { } need) yield return need;
        }
    }

    internal static Need? Unfinished(JsonElement slot)
    {
        var id = ReadString(slot, "item_id_or_category");
        if (ReadBool(slot, "completed") || string.IsNullOrWhiteSpace(id) || id[0] == '-' ||
            id.StartsWith("(O)-", StringComparison.Ordinal) ||
            NullableReadInt(slot, "required_stack") is not int count || count <= 0 ||
            NullableReadInt(slot, "minimum_quality") is not int quality || quality < 0) return null;
        return new Need(id[0] == '(' ? id : "(O)" + id, count, quality);
    }

    // Debit the private supply projection, not the ledger. Downstream construction
    // and production then compete only for what is still free.
    internal static Dictionary<(string Item, int Slot), Limit> Reserve(SnapshotEnvelope snapshot,
        Need[] needs, MaterialInventoryGraph graph, MaterialSupplySlot[] supply, string player, HashSet<string> accessible,
        TeacherMaterialGaps? gaps, TeacherBundleChoices choices)
    {
        var limits = new Dictionary<(string Item, int Slot), Limit>();
        var bag = ReadStateFieldValue(snapshot, "player", "inventory") is { ValueKind: JsonValueKind.Array } inventory
            ? inventory.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object)
                .ToLookup(i => NullableReadInt(i, "slot_index")) : null;
        var qualities = graph.InventoryNodes.Where(n => n.SupplyState == "available" && n.ActorUseAuthorized)
            .SelectMany(n => n.Slots.Select(s => (Key: (n.NodeId, s.SlotIndex), s.Quality)))
            .ToDictionary(p => p.Key, p => p.Quality);
        var stockByItem = supply.Where(s => s.NodeId == player || accessible.Contains(s.NodeId))
            .ToLookup(s => s.QualifiedItemId, StringComparer.Ordinal);
        foreach (var group in needs.GroupBy(n => n.Item, StringComparer.Ordinal))
        {
            var stock = stockByItem[group.Key].ToArray();
            var held = stock.Where(s => s.NodeId == player).ToArray();
            foreach (var slot in held)
            {
                if (bag is null || bag[slot.SlotIndex].ToArray() is not [var item] ||
                    ReadString(item, "qualified_item_id") != group.Key || NullableReadInt(item, "stack") != slot.Stack ||
                    NullableReadInt(item, "quality") != qualities[(player, slot.SlotIndex)])
                    slot.AvailableQuantity = 0;
            }
            Allocate(group, stock, qualities, player, gaps);
            foreach (var slot in held)
                limits[(group.Key, slot.SlotIndex)] = new Limit(slot.AvailableQuantity, slot.Stack,
                    qualities[(player, slot.SlotIndex)]);
        }
        choices.Bind(supply.Where(s => s.NodeId == player), qualities, bag, limits);
        return limits;
    }

    private static void Allocate(IEnumerable<Need> needs, MaterialSupplySlot[] stock,
        IReadOnlyDictionary<(string Node, int Slot), int> qualities, string player, TeacherMaterialGaps? gaps)
    {
        foreach (var need in needs.OrderByDescending(n => n.MinimumQuality))
        {
            var missing = need.Quantity;
            foreach (var slot in stock.Where(s => s.AvailableQuantity > 0 &&
                         qualities[(s.NodeId, s.SlotIndex)] >= need.MinimumQuality)
                     .OrderBy(s => s.NodeId == player)
                     .ThenBy(s => qualities[(s.NodeId, s.SlotIndex)])
                     .ThenByDescending(s => s.AvailableQuantity).ThenBy(s => s.SlotIndex))
            {
                var take = Math.Min(missing, slot.AvailableQuantity);
                slot.AvailableQuantity -= take;
                missing -= take;
                if (missing == 0) break;
            }
            gaps?.Add(need.Item, need.MinimumQuality, missing);
        }
    }
}
