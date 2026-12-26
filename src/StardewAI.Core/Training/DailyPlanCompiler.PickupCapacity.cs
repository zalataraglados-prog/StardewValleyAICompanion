using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // A lower bound on new stacks, not a prediction of which slot the game will pick.
    // Never credit an intervening sale or deposit until a fresh inventory confirms it.
    private sealed class PickupCapacity
    {
        private readonly Dictionary<(string Id, int Quality), long> accepted = new();
        public long NewSlots { get; private set; }

        internal readonly record struct Projection((string Id, int Quality) Key, long Quantity, long SlotsAfter);

        public Projection? Project(SnapshotEnvelope snapshot, SmallModelPlanStep step)
        {
            var id = ReadParameter(step.Parameters, "qualified_item_id");
            if (string.IsNullOrWhiteSpace(id) ||
                ReadIntParameter(step.Parameters, "quantity") is not int quantity || quantity <= 0 ||
                ReadIntParameter(step.Parameters, "projected_harvest_quality") is not int quality || quality < 0 ||
                step.TargetLocation != ReadStateFieldString(snapshot, "player", "location_id") ||
                ReadStateFieldValue(snapshot, "player", "inventory_capacity") is not { ValueKind: JsonValueKind.Object } capacity ||
                !ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "objects")) ||
                ReadStateFieldValue(snapshot, "current_location", "objects") is not { ValueKind: JsonValueKind.Array } objects ||
                !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
                ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } inventory)
                return null;

            // Legacy lowering can default missing projections to one ordinary item.
            // Only charge the actual, bound source projection, never those defaults.
            var source = objects.EnumerateArray().FirstOrDefault(row =>
                row.ValueKind == JsonValueKind.Object && ReadNullableInt(row, "tile_x") == step.TargetTileX &&
                ReadNullableInt(row, "tile_y") == step.TargetTileY && ReadString(row, "qualified_item_id") == id);
            if (source.ValueKind != JsonValueKind.Object || !ReadBool(source, "is_spawned_object") ||
                ReadString(source, "spawned_object_pickup_status") != "ready" ||
                ReadNullableInt(source, "projected_harvest_quality") != quality ||
                ReadNullableInt(source, "projected_total_quantity") != quantity)
                return null;

            long room = 0;
            int? limit = ReadNullableInt(source, "maximum_stack_size");
            var size = ReadNullableInt(capacity, "max_items");
            var seen = new HashSet<int>();
            foreach (var item in inventory.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return null;
                if (ReadBool(item, "is_empty")) continue;
                if (ReadNullableInt(item, "slot_index") is not int slot || slot < 0) return null;
                if (slot >= size) continue;
                var itemId = ReadString(item, "qualified_item_id");
                if (!seen.Add(slot) || string.IsNullOrWhiteSpace(itemId)) return null;
                if (itemId != id) continue;
                if (ReadNullableInt(item, "quality") is not int grade) return null;
                if (grade != quality) continue;
                if (ReadNullableInt(item, "stack") is not int stack || stack <= 0 ||
                    ReadNullableInt(item, "maximum_stack_size") is not int max || max < stack ||
                    limit.HasValue && limit != max) return null;
                room += max - stack;
                limit = max;
            }
            if (ReadNullableInt(capacity, "occupied_item_stacks") is int occupied && seen.Count != occupied)
                return null;

            // A newly seen kind/quality needs at least one slot. Without a known
            // stack limit, don't assume a fixed maximum or one slot per pickup.
            long Slots(long count) => count <= room ? 0 :
                limit is > 0 ? 1 + (count - room - 1) / limit.Value : 1;
            var key = (id, quality);
            var prior = accepted.GetValueOrDefault(key);
            return new(key, prior + quantity, NewSlots + Slots(prior + quantity) - Slots(prior));
        }

        public void Accept(Projection projection)
        {
            accepted[projection.Key] = projection.Quantity;
            NewSlots = projection.SlotsAfter;
        }
    }
}
