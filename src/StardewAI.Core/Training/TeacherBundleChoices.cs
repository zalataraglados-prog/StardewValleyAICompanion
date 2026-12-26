using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

// A choice is a condition on the remaining stock, not a list of acquisition
// targets. Only a native donation offer proves which slot can fill which column.
internal sealed class TeacherBundleChoices
{
    private sealed record Offer(int Column, int Slot, string Item, int Quantity, int Stack, int Quality);
    private sealed record Bundle(int Id, int Missing, Offer[] Offers);
    private readonly List<Bundle> bundles = new();
    private readonly Dictionary<int, int> free = new();
    private (List<Bundle> Sets, Dictionary<int, int> Free)? afterProduction;
    internal bool Any => bundles.Count != 0;

    internal static Dictionary<int, bool?>? RemoteNotes(JsonElement center, JsonElement rows) =>
        ReadBool(center, "community_center_is_current_location") ? null :
            CandidateOptionAvailabilityEvaluator.RemoteCommunityCenterNotes(center, rows);

    internal void ReadOffers(JsonElement center, JsonElement row, JsonElement[] columns, int required, bool? remoteNote)
    {
        var local = ReadBool(center, "community_center_is_current_location");
        var done = ReadInt(row, "completed_ingredient_count");
        if (done >= required || !ReadBool(center, "can_read_junimo_text") ||
            !local && center.TryGetProperty("lifecycle", out var lifecycle) &&
                lifecycle.ValueKind == JsonValueKind.Object && !ReadBool(lifecycle, "door_unlock_received") ||
            !(remoteNote ?? ReadBool(row, "note_appears")) || ReadBool(row, "area_mutex_locked") ||
            NullableReadInt(center, "unavailable_bundle_row_count") != 0 ||
            NullableReadInt(center, "projected_bundle_row_count") != center.GetProperty("bundle_rows").GetArrayLength() ||
            NullableReadInt(center, "bundle_data_row_count") != NullableReadInt(center, "projected_bundle_row_count") ||
            !row.TryGetProperty("donation_candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array)
            return;

        var offers = new List<Offer>();
        var completes = done + 1 == required;
        var expected = completes ? columns.Length : done + 1;
        foreach (var candidate in candidates.EnumerateArray())
        {
            if (candidate.ValueKind != JsonValueKind.Object ||
                ReadString(candidate, "action_status") != (local ? "ready" : "community_center_not_current_location") ||
                NullableReadInt(candidate, "ingredient_index") is not int index || index < 0 || index >= columns.Length ||
                TeacherBundleDemand.Unfinished(columns[index]) is not { } need ||
                ReadString(candidate, "qualified_item_id") != need.Item ||
                NullableReadInt(candidate, "required_stack") != need.Quantity ||
                NullableReadInt(candidate, "quality") is not int quality || quality < need.MinimumQuality ||
                NullableReadInt(candidate, "inventory_slot_index") is not int slot ||
                NullableReadInt(candidate, "stack_before") is not int stack || stack < need.Quantity ||
                NullableReadInt(candidate, "completed_ingredient_count_before") != done ||
                ReadBool(candidate, "completes_bundle") != completes ||
                !CandidateOptionAvailabilityEvaluator.CommunityCenterDonationProjectionIsValid(
                    center, row, candidate, slot, index, required, columns.Length,
                    ReadInt(candidate, "completed_ingredient_count_after"), expected, completes)) continue;
            offers.Add(new(index, slot, need.Item, need.Quantity, stack, quality));
        }
        if (offers.Select(o => o.Column).Distinct().Count() >= required - done &&
            offers.Select(o => o.Slot).Distinct().Count() == offers.Count)
            bundles.Add(new(ReadInt(row, "bundle_id"), required - done, offers.ToArray()));
    }

    internal void Bind(IEnumerable<MaterialSupplySlot> held, IReadOnlyDictionary<(string Node, int Slot), int> qualities,
        ILookup<int?, JsonElement>? bag, Dictionary<(string Item, int Slot), TeacherBundleDemand.Limit> limits)
    {
        if (!Any) return;
        if (bag is null)
        {
            bundles.Clear();
            return;
        }

        // Supply already excludes ledger reservations and mandatory ingredients.
        // Never merge stacks for one donation or credit a possible future transfer.
        var slots = held.ToDictionary(s => s.SlotIndex);
        bool Available(Offer o) =>
            slots.TryGetValue(o.Slot, out var s) && s.QualifiedItemId == o.Item && s.Stack == o.Stack &&
            s.AvailableQuantity >= o.Quantity && qualities[(s.NodeId, o.Slot)] == o.Quality &&
            bag[o.Slot].ToArray() is [var item] && ReadString(item, "qualified_item_id") == o.Item &&
            NullableReadInt(item, "stack") == o.Stack && NullableReadInt(item, "quality") == o.Quality;

        var ready = bundles.Select(b => b with { Offers = b.Offers.Where(Available).ToArray() })
            .OrderBy(b => b.Offers.Select(o => o.Column).Distinct().Count() - b.Missing).ThenBy(b => b.Id).ToArray();
        bundles.Clear();
        var remaining = slots.ToDictionary(p => p.Key, p => p.Value.AvailableQuantity);
        foreach (var bundle in ready)
        {
            if (!Allocate(bundle, remaining)) continue;
            bundles.Add(bundle);
            foreach (var o in bundle.Offers)
            {
                free[o.Slot] = slots[o.Slot].AvailableQuantity;
                limits[(o.Item, o.Slot)] = new(free[o.Slot], o.Stack, o.Quality);
            }
        }
    }

    // A set possible after building commitments must remain possible after
    // ordinary sales too. Keep the original physical check for other uses.
    internal void ShareProduction(IReadOnlyDictionary<(string Item, int Slot), int> surplus)
    {
        if (!Any || !surplus.Keys.Any(k => free.ContainsKey(k.Slot))) return;
        var net = new Dictionary<int, int>(free);
        foreach (var pair in surplus)
            if (net.ContainsKey(pair.Key.Slot)) net[pair.Key.Slot] = pair.Value;
        var remaining = new Dictionary<int, int>(net);
        var funded = new List<Bundle>();
        foreach (var bundle in bundles)
            if (Allocate(bundle, remaining)) funded.Add(bundle);
        if (funded.Count > 0) afterProduction = (funded, net);
    }

    // Commit a complete witness only. Multiple stacks for one ingredient count
    // once, and overlapping bundles must draw from the same physical balance.
    private static bool Allocate(Bundle bundle, Dictionary<int, int> remaining)
    {
        var selected = bundle.Offers.Where(o => remaining[o.Slot] >= o.Quantity)
            .OrderByDescending(o => remaining[o.Slot]).ThenBy(o => o.Quality)
            .GroupBy(o => o.Column).Select(g => g.First()).Take(bundle.Missing).ToArray();
        if (selected.Length != bundle.Missing) return false;
        foreach (var o in selected) remaining[o.Slot] -= o.Quantity;
        return true;
    }

    internal bool Allows(int slot, int amount, Func<int, int>? spent = null, bool ordinaryTrade = false)
    {
        if (!free.ContainsKey(slot)) return true;
        bool Fits(List<Bundle> sets, Dictionary<int, int> stock)
        {
            var remaining = stock.ToDictionary(p => p.Key, p => p.Value - (spent?.Invoke(p.Key) ?? 0));
            remaining[slot] -= amount;
            return remaining[slot] >= 0 && sets.All(b => Allocate(b, remaining));
        }
        return Fits(bundles, free) && (!ordinaryTrade || afterProduction is not { } net || Fits(net.Sets, net.Free));
    }
}
