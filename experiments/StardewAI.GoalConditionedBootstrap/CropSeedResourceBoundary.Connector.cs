using System.Text.Json.Nodes;
using StardewAI.Contracts.State;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class CropSeedResourceBoundary
{
    internal static void VerifyConnectorStock(SnapshotEnvelope before, SnapshotEnvelope after, NativePickupInventorySummary pickup) =>
        VerifyObservedPickupCore(before, after, pickup, null, connector: true);

    // PlayerReadAdapter also lists tree seeds that are not in Data/Crops. Rebuild just
    // the admitted slots, never reinterpret these as a change in a crop commitment.
    private static void VerifyConnectorSeeds(SnapshotEnvelope before, SnapshotEnvelope after, NativePickupInventorySummary pickup)
    {
        var expected = Field(before, "player", "seed_inventory")!;
        var seeds = Rows(Value(expected));
        var inventory = Rows(Value(Field(after, "player", "inventory")!));
        var catalog = Array(Value(Field(before, "farm", "crop_catalog")!), "crop catalog")
            .Select(row => row!["seed_id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        foreach (var slot in pickup.Slots)
        {
            var row = inventory[slot.SlotIndex];
            var id = row["item_id"]!.GetValue<string>();
            var crop = catalog.Contains(id);
            if (Int(row, "category") != -74 && !crop)
            {
                Require(!seeds.ContainsKey(slot.SlotIndex), "Non-seed pickup has a seed inventory entry.");
                continue;
            }
            var seed = new JsonObject { ["seed_id"] = id, ["crop_catalog_match"] = crop };
            foreach (var name in new[] { "slot_index", "item_id", "qualified_item_id", "display_name", "quality", "category" })
                seed[name] = row[name]!.DeepClone();
            seed["stack"] = slot.StackBefore;
            Require(slot.StackBefore == 0 ? !seeds.ContainsKey(slot.SlotIndex) :
                seeds.TryGetValue(slot.SlotIndex, out var old) && JsonNode.DeepEquals(old, seed),
                "Original connector seed row differs from its native inventory slot.");
            seed["stack"] = slot.StackAfter;
            seeds[slot.SlotIndex] = seed;
        }
        expected["value"] = new JsonArray(seeds.OrderBy(pair => pair.Key).Select(pair => pair.Value.DeepClone()).ToArray());
        EqualField(expected, Field(after, "player", "seed_inventory"), "connector seed inventory mirror");
    }
}
