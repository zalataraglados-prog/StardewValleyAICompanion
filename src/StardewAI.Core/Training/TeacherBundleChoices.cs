using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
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
    private readonly Dictionary<int, string> items = new();
    private readonly Dictionary<string, long> production = new(StringComparer.Ordinal);
    private readonly List<Bundle> afterProduction = new();
    internal bool Any => bundles.Count != 0;
    internal const string DonationMarker = "teacher_shared_bundle_donation";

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
        var stock = slots.ToDictionary(p => p.Key, p => p.Value.AvailableQuantity);
        foreach (var bundle in ready)
        {
            if (!CanAdd(bundles, bundle, stock, null)) continue;
            bundles.Add(bundle);
            foreach (var o in bundle.Offers)
            {
                free[o.Slot] = slots[o.Slot].AvailableQuantity;
                items[o.Slot] = o.Item;
                limits[(o.Item, o.Slot)] = new(free[o.Slot], o.Stack, o.Quality);
            }
        }
    }

    // Construction needs a total, not a particular quality or slot. Only pool
    // its share of these slots; explicit ledger claims were already removed.
    internal void ShareProduction(Dictionary<(string Item, int Slot), int> surplus)
    {
        foreach (var pair in surplus.Where(p => free.ContainsKey(p.Key.Slot)).ToArray())
        {
            production[pair.Key.Item] = production.GetValueOrDefault(pair.Key.Item) + free[pair.Key.Slot] - pair.Value;
            // Allows now accounts for this debit on every sale, including prior
            // steps. Keeping its arbitrary source lock would charge it twice.
            surplus.Remove(pair.Key);
        }
        if (production.Count == 0) return;
        var capacity = Capacity(free);
        foreach (var bundle in bundles)
            if (CanAdd(afterProduction, bundle, free, capacity)) afterProduction.Add(bundle);
    }

    private Dictionary<string, long> Capacity(Dictionary<int, int> stock)
    {
        var capacity = production.ToDictionary(p => p.Key, p => -p.Value);
        foreach (var pair in stock)
            if (items.TryGetValue(pair.Key, out var item) && capacity.ContainsKey(item))
                capacity[item] += pair.Value;
        return capacity;
    }

    // Reconsider earlier assignments, but only in the connected set of bundles
    // sharing a source. Independent bundles never multiply the search space.
    private static IEnumerable<Bundle> Connected(List<Bundle> sets, IEnumerable<string> affected)
    {
        var shared = new HashSet<string>(affected, StringComparer.Ordinal);
        var pending = new List<Bundle>(sets);
        int before;
        do
        {
            before = pending.Count;
            for (var i = pending.Count - 1; i >= 0; i--)
            {
                var bundle = pending[i];
                if (!bundle.Offers.Any(o => shared.Contains(o.Item))) continue;
                pending.RemoveAt(i);
                shared.UnionWith(bundle.Offers.Select(o => o.Item));
                yield return bundle;
            }
        } while (pending.Count < before);
    }

    private static bool CanAdd(List<Bundle> sets, Bundle next, Dictionary<int, int> stock,
        Dictionary<string, long>? capacity) =>
        Fits(Connected(sets, next.Offers.Select(o => o.Item)).Append(next), stock, capacity);

    private static bool Fits(IEnumerable<Bundle> sets, Dictionary<int, int> stock,
        Dictionary<string, long>? capacity)
    {
        var live = sets.Where(b => b.Missing > 0).Select(b => b with
        {
            Offers = b.Offers.Where(o => stock[o.Slot] >= o.Quantity &&
                (capacity == null || !capacity.TryGetValue(o.Item, out var room) || room >= o.Quantity)).ToArray()
        }).ToArray();
        if (live.Length == 0) return true;
        var offers = live.SelectMany(b => b.Offers).ToArray();
        var scarce = offers.GroupBy(o => o.Slot).Where(g => g.Sum(o => (long)o.Quantity) > stock[g.Key])
            .Select(g => g.Key).ToHashSet();
        var limited = offers.GroupBy(o => o.Item).Where(g => capacity != null &&
            capacity.TryGetValue(g.Key, out var room) && g.Sum(o => (long)o.Quantity) > room)
            .Select(g => g.Key).ToHashSet();

        // Columns with a noncompeting offer are always safe. Branch only on
        // contested columns, trying the most constrained, largest demand first.
        var pending = new List<Bundle>();
        foreach (var b in live)
        {
            var columns = b.Offers.GroupBy(o => o.Column).ToArray();
            if (columns.Length < b.Missing) return false;
            var contested = columns.Where(g => g.All(o => scarce.Contains(o.Slot) || limited.Contains(o.Item))).ToArray();
            int need = b.Missing - (columns.Length - contested.Length);
            if (need > 0) pending.Add(b with { Missing = need, Offers = contested.SelectMany(g => g).ToArray() });
        }
        if (pending.Count == 0) return true;
        var next = pending.OrderBy(b => b.Offers.Select(o => o.Column).Distinct().Count() - b.Missing)
            .ThenBy(b => b.Offers.Length).ThenByDescending(b => b.Offers.Max(o => o.Quantity)).First();
        var column = next.Offers.GroupBy(o => o.Column).OrderBy(g => g.Count())
            .ThenByDescending(g => g.First().Quantity).First();
        pending.Remove(next);
        var rest = next with { Offers = next.Offers.Where(o => o.Column != column.Key).ToArray() };
        // The native projection identifies at most one column per slot in a
        // bundle. Equal balances are interchangeable only if every remaining
        // bundle accepts them for exactly the same column (including quality).
        var tried = new List<int>();
        foreach (var o in column.OrderBy(o => stock[o.Slot]))
        {
            if (tried.Any(slot => stock[slot] == stock[o.Slot] && pending.All(b =>
                    b.Offers.FirstOrDefault(a => a.Slot == slot)?.Column ==
                    b.Offers.FirstOrDefault(a => a.Slot == o.Slot)?.Column))) continue;
            tried.Add(o.Slot);
            var pooled = capacity?.ContainsKey(o.Item) == true;
            stock[o.Slot] -= o.Quantity;
            if (pooled) capacity![o.Item] -= o.Quantity;
            var fits = Fits(pending.Append(rest with { Missing = rest.Missing - 1 }), stock, capacity);
            if (pooled) capacity![o.Item] += o.Quantity;
            stock[o.Slot] += o.Quantity;
            if (fits) return true;
        }
        return rest.Offers.Select(o => o.Column).Distinct().Count() >= rest.Missing &&
            Fits(pending.Append(rest), stock, capacity);
    }

    // Pin the exact donated column before solving the remaining obligations.
    // Completing a bundle may light every column; it does not consume them all.
    private bool AllowsDonation(int id, int column, int slot, int quantity)
    {
        var remaining = new Dictionary<int, int>(free);
        remaining[slot] -= quantity;
        if (remaining[slot] < 0) return false;
        IEnumerable<Bundle> After(List<Bundle> sets) => Connected(sets, [items[slot]]).Select(b =>
            b.Id != id ? b : b with
            {
                Missing = b.Missing - 1,
                Offers = b.Offers.Where(o => o.Column != column).ToArray()
            });
        if (!Fits(After(bundles), remaining, null)) return false;
        if (!afterProduction.Any(b => b.Id == id)) return true;
        var capacity = Capacity(remaining);
        return capacity.GetValueOrDefault(items[slot]) >= 0 && Fits(After(afterProduction), remaining, capacity);
    }

    internal void GuardDonation(EventCandidate row, string stamp)
    {
        if (row.Kind is not ("donate_community_center_item" or "route_connector_tile") ||
            row.SlotIndex is not int slot || !items.ContainsKey(slot)) return;
        var prefix = row.Kind == "route_connector_tile" ? "continuation." : "";
        if (ReadIntParameter(row.Parameters, prefix + "bundle_id") is not int id ||
            ReadIntParameter(row.Parameters, prefix + "bundle_ingredient_index") is not int column ||
            !bundles.Any(b => b.Id == id && b.Offers.Any(o => o.Slot == slot && o.Column == column)) ||
            !bundles.Any(b => b.Id != id && b.Offers.Any(o => o.Item == items[slot]))) return;
        if (!AllowsDonation(id, column, slot, row.Quantity))
        {
            row.Available = false;
            row.AllowedNow = row.AllowedToday = false;
            row.BlockReasons = row.BlockReasons.Append("teacher_bundle_material_required").ToArray();
            return;
        }
        row.Parameters = row.Parameters.Append(new SmallModelActionParameter
        {
            Name = prefix + DonationMarker,
            Value = DonationProof(stamp, id, column, slot, row.Quantity)
        }).ToArray();
    }

    private static string DonationProof(string stamp, int id, int column, int slot, int quantity) =>
        FormattableString.Invariant($"{stamp}:{id}:{column}:{slot}:{quantity}");

    internal static bool DonationStillBound(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger,
        SmallModelActionParameter[] parameters, string prefix)
    {
        var proofs = parameters.Where(p => p.Name == prefix + DonationMarker).ToArray();
        return proofs.Length == 0 || proofs is [var proof] && snapshot != null && ledger != null &&
            ReadIntParameter(parameters, prefix + "bundle_id") is int id &&
            ReadIntParameter(parameters, prefix + "bundle_ingredient_index") is int column &&
            ReadIntParameter(parameters, prefix + "inventory_slot_index") is int slot &&
            ReadIntParameter(parameters, prefix + "required_stack") is int quantity &&
            proof.Value == DonationProof(TeacherBundleTrade.Stamp(snapshot.StateHash, ledger), id, column, slot, quantity);
    }

    internal bool Allows(int slot, int amount, Func<int, int>? spent = null, bool ordinaryTrade = false)
    {
        if (!items.TryGetValue(slot, out var item)) return true;
        var remaining = free.ToDictionary(p => p.Key, p => p.Value - (spent?.Invoke(p.Key) ?? 0));
        remaining[slot] -= amount;
        if (remaining[slot] < 0 || !Fits(Connected(bundles, [item]), remaining, null)) return false;
        if (!ordinaryTrade || production.Count == 0) return true;
        var capacity = Capacity(remaining);
        return capacity.GetValueOrDefault(item) >= 0 && Fits(Connected(afterProduction, [item]), remaining, capacity);
    }
}
