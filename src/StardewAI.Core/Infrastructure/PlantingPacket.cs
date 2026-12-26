using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// Seed results in pre-fix snapshots contain an independently rolled crop ID.
// Only the inventory slot identifies the packet that would actually be spent.
internal readonly struct PlantingPacket
{
    public string Id { get; }
    public int Stack { get; }
    public bool Mature { get; }
    public bool Mixed => MixedSeedOutcomes.IsMixed(Id);

    private PlantingPacket(string id, int stack, bool mature) =>
        (Id, Stack, Mature) = (id, stack, mature);

    public static PlantingPacket Read(SnapshotEnvelope snapshot, JsonElement result)
    {
        var projected = ReadString(result, "seed_id");
        var slot = NullableReadInt(result, "slot_index");
        var mature = ReadBool(result, "can_mature_before_season_end_with_paddy_if_eligible", true);
        var missing = new PlantingPacket(projected, 0, false);
        if (ReadStateFieldValue(snapshot, "player", "seed_inventory") is not { ValueKind: JsonValueKind.Array } inventory)
            return missing;

        // Some older ordinary seed fixtures only identify the item. Do not infer a mixed packet this way.
        if (!slot.HasValue)
        {
            if (MixedSeedOutcomes.IsMixed(projected)) return missing;
            var count = inventory.EnumerateArray().Where(row => ReadString(row, "item_id") == projected)
                .Sum(row => Math.Max(0, ReadInt(row, "stack")));
            return new PlantingPacket(projected, count, mature);
        }

        JsonElement selected = default;
        foreach (var row in inventory.EnumerateArray())
        {
            if (NullableReadInt(row, "slot_index") != slot) continue;
            if (selected.ValueKind != JsonValueKind.Undefined) return missing;
            selected = row;
        }
        var id = ReadString(selected, "item_id");
        if (slot < 0 || string.IsNullOrEmpty(id) || ReadString(selected, "qualified_item_id") != "(O)" + id)
            return missing;
        if (MixedSeedOutcomes.IsMixed(id))
            mature = ReadBool(result, "can_mature_before_season_end_with_paddy_if_eligible");
        if (id != projected)
        {
            if (!MixedSeedOutcomes.IsMixed(id)) return missing;
            mature &= LegacyOutcomesFit(snapshot, result, id, projected);
        }
        return new PlantingPacket(id, Math.Max(0, ReadInt(selected, "stack")), mature);
    }

    private static bool LegacyOutcomesFit(SnapshotEnvelope snapshot, JsonElement result, string id, string projected)
    {
        if (ReadStateFieldValue(snapshot, "current_location", "planting_context") is not { } context ||
            ReadStateFieldValue(snapshot, "farm", "crop_catalog") is not { ValueKind: JsonValueKind.Array } catalog)
            return false;
        // Old recordings only checked one random outcome. Restrict recovery to the ordinary farm
        // and require enough days for every possible crop without relying on speed bonuses.
        if (ReadString(context, "location_id") != "Farm") return false;
        var days = ReadInt(result, "days_remaining_in_season", -1);
        var possible = MixedSeedOutcomes.Possible(id, ReadString(context, "season"), false);
        return possible.Contains(projected) && possible.All(seed =>
            catalog.EnumerateArray().Any(crop => ReadString(crop, "seed_id") == seed &&
                NullableReadInt(crop, "grow_days") is int grow && grow > 0 && grow <= days));
    }
}
