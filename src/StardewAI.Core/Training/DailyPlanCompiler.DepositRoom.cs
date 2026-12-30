using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Compare the same single empty slot after each possible deposit. Removing
    // a partially filled stack can cost another slot for a guaranteed co-product.
    internal static HashSet<int> StacksNeededAfterDeposit(SnapshotEnvelope snapshot, OptionAvailabilityEnvelope options)
    {
        var keep = new HashSet<int>();
        foreach (var job in LocalYieldRoom(snapshot, options))
            if (job.Slots == 1) keep.UnionWith(job.Lost);
        return keep;
    }

    // Every row describes one job. Two unrelated single-output jobs never
    // justify two transfers. Keep any existing piles of the projected items.
    internal static IEnumerable<(int Slots, List<int> Lost, HashSet<string> Outputs)> LocalYieldRoom(
        SnapshotEnvelope snapshot, OptionAvailabilityEnvelope options)
    {
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        var rooms = new Dictionary<Product, (long Room, int? Limit, List<(int Slot, int Space, string Group)> Piles)>();
        foreach (var row in options.Options.SelectMany(o => o.EventCandidates))
        {
            if (!row.Available || row.LocationId != map || row.Kind != "clear_obstacle_tile" ||
                row.AllowedNow == false || row.AllowedToday == false ||
                row.BlockReasons.Length != 0 || row.GateReasons.Length != 0) continue;
            string Field(string name) => row.Parameters.FirstOrDefault(p => p.Name == name)?.Value ?? "";
            var json = Field("tree_chop_guaranteed_minimum_outputs_json");
            if (json.Length == 0 && Field("clear_output_projection_status") == "exact")
                json = Field("clear_output_items_json");
            if (json.Length == 0) continue;
            var drops = ReadMinimumDrops(json);
            long needed = 0;
            var lost = new List<int>();
            foreach (var (key, amount) in drops)
            {
                if (!rooms.TryGetValue(key, out var store))
                {
                    var piles = new List<(int Slot, int Space, string Group)>();
                    if (new PickupStack(key.Quality).ExistingRoom(snapshot, key.Item, piles) is not { } space)
                    {
                        needed = long.MaxValue;
                        break;
                    }
                    rooms[key] = store = (space.Room, space.Limit, piles);
                }
                var slots = Slots(amount, store.Room, store.Limit);
                needed += slots;
                if (needed > 2) break;
                foreach (var pile in store.Piles)
                    if (Slots(amount, store.Room - pile.Space, store.Limit) > slots)
                        lost.Add(pile.Slot);
            }
            if (drops.Count > 0 && needed is 1 or 2)
                yield return ((int)needed, lost, drops.Keys.Select(key => key.Item).ToHashSet());
        }
    }
}
