using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Loose drops need not enter the bag when work finishes. For discretionary
    // work only, price its minimum yield together. Unknowns cannot prove overflow.
    // Pair scoring shares one bag and does not commit either hypothetical pickup.
    private sealed class MinimumYieldCapacity(SnapshotEnvelope snapshot, int? empty)
    {
        private readonly Dictionary<Product, (long Room, int? Limit)?> rooms = new();

        // After Fits, rooms contains the same quality-aware stack evidence.
        // Unknown space authorizes neither a new reservation nor a preference.
        internal bool? UsesLastSlot(Dictionary<Product, int> drops)
        {
            if (empty != 1 || drops.Count == 0) return null;
            var uses = false;
            foreach (var pair in drops)
            {
                if (rooms.GetValueOrDefault(pair.Key) is not { } space) return null;
                uses |= pair.Value > space.Room;
            }
            return uses;
        }

        // Unknown room does not prove overflow, but cannot justify deferring
        // a real slot release. Fits has already read the matching stacks.
        internal bool FitsExistingStacks(Dictionary<Product, int> drops) =>
            empty == 0 && drops.Count > 0 && drops.All(p =>
                rooms.GetValueOrDefault(p.Key) is { } space && space.Room >= p.Value);

        public bool Fits(Dictionary<Product, int> drops, Dictionary<Product, int>? next = null)
        {
            if (empty is not int free) return true;
            long slots = 0;
            bool Add(Product key, long quantity)
            {
                if (!rooms.TryGetValue(key, out var space))
                    rooms[key] = space = new PickupStack(key.Quality).ExistingRoom(snapshot, key.Item);
                if (space is { } known) slots += Slots(quantity, known.Room, known.Limit);
                return slots <= free;
            }
            foreach (var pair in drops)
                if (!Add(pair.Key, (long)pair.Value + (next?.GetValueOrDefault(pair.Key) ?? 0))) return false;
            if (next is not null)
                foreach (var pair in next)
                    if (!drops.ContainsKey(pair.Key) && !Add(pair.Key, pair.Value)) return false;
            return true;
        }
    }

    // Without a known limit, count one new stack, never one slot per item.
    private static long Slots(long count, long room, int? limit) => count <= room ? 0 :
        limit is > 0 ? 1 + (count - room - 1) / limit.Value : 1;

    // A lower bound on new stacks, not a prediction of which slot the game will pick.
    // Never credit an intervening sale or deposit until a fresh inventory confirms it.
    private sealed class PickupCapacity
    {
        private readonly Dictionary<(string Id, int Quality, string Group), long> accepted = new();
        public long NewSlots { get; private set; }

        internal readonly record struct Projection((string Id, int Quality, string Group) Key, long Quantity,
            long SlotsAfter, long RequiredSlots);

        public Projection? Project(SnapshotEnvelope snapshot, SmallModelPlanStep[] work)
        {
            // A machine approach and its collection are one quote. Refuse or accept both.
            if (work is not [.., { Kind: "harvest_crop" or "collect_spawned_object" or "collect_machine_output" or "collect_crab_pot"
                or "collect_fish_pond_output" or "collect_animal_product" } step])
                return null;
            var harvest = step.Kind == "harvest_crop";
            var id = ReadParameter(step.Parameters, harvest ? "harvest_item_qualified_id" : "qualified_item_id");
            var amount = harvest ? 1 : ReadIntParameter(step.Parameters, "quantity");
            List<(int Slot, int Space, string Group)>? piles = step.Kind == "collect_crab_pot" &&
                amount > 1 ? new() : null;
            if (string.IsNullOrWhiteSpace(id) ||
                amount is not int quantity || quantity <= 0 ||
                step.TargetLocation != ReadStateFieldString(snapshot, "player", "location_id") ||
                BoundOutput(snapshot, step, id, quantity) is not { } output || output.Quality < 0 ||
                output.ExistingRoom(snapshot, id, piles) is not { } available)
                return null;
            var (room, limit) = available;

            var key = (id, output.Quality, output.Group);
            var prior = accepted.GetValueOrDefault(key);
            var after = NewSlots + Slots(prior + quantity, room, limit) - Slots(prior, room, limit);

            // CrabPot.checkForAction checks the double against a single pile or a free
            // slot before adding it. Insertion itself may split, so don't charge that
            // temporary slot to later work. Machine output has no such precondition.
            // An unrelated pickup can take the last free slot even when prior is zero.
            var needsEmpty = piles is not null && prior + quantity <= room &&
                piles.All(p => p.Group.Length == 0) && !FitsOnePile(piles, prior, quantity);
            return new(key, prior + quantity, after, needsEmpty ? NewSlots + 1 : after);
        }

        private static bool FitsOnePile(List<(int Slot, int Space, string Group)> piles, long prior, int quantity)
        {
            // Farmer.addItemToInventory fills earlier compatible inventory slots first.
            foreach (var pile in piles.OrderBy(p => p.Slot))
            {
                if (pile.Space - prior >= quantity) return true;
                prior = Math.Max(0, prior - pile.Space);
            }
            return false;
        }

        // Lowering can default missing projections to one ordinary item. Only
        // charge a ready source with its own quantity and quality evidence.
        private static PickupStack? BoundOutput(SnapshotEnvelope snapshot, SmallModelPlanStep step, string id, int quantity)
        {
            var (section, field) = step.Kind switch
            {
                "harvest_crop" => ("current_location", "crops"),
                "collect_machine_output" => ("farm", "machines"),
                "collect_animal_product" => ("farm", "animals"),
                "collect_fish_pond_output" => ("farm", "buildings"),
                _ => ("current_location", "objects")
            };
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, section, field)) ||
                ReadStateFieldValue(snapshot, section, field) is not { ValueKind: JsonValueKind.Array } rows)
                return null;
            var pond = step.Kind == "collect_fish_pond_output";
            var x = pond ? ReadIntParameter(step.Parameters, "building_tile_x") : step.TargetTileX;
            var y = pond ? ReadIntParameter(step.Parameters, "building_tile_y") : step.TargetTileY;
            if (x is null || y is null) return null;
            var source = rows.EnumerateArray().FirstOrDefault(row =>
                row.ValueKind == JsonValueKind.Object && ReadNullableInt(row, "tile_x") == x &&
                ReadNullableInt(row, "tile_y") == y &&
                (field is not ("machines" or "animals") || ReadString(row, "location_id") == step.TargetLocation));
            if (source.ValueKind != JsonValueKind.Object) return null;

            switch (step.Kind)
            {
                case "harvest_crop":
                    // Only this verified player Grab creates one known item directly
                    // in the bag. Crop data's min stack is not an inventory receipt.
                    if (id != SpringOnionHarvestPolicy.QualifiedItemId ||
                        ReadParameter(step.Parameters, "harvest_method") != "Grab" ||
                        ReadParameter(step.Parameters, "harvest_item_projection_status") != SpringOnionHarvestPolicy.Projection ||
                        !ReadBool(source, "ready_for_harvest") || ReadBool(source, "is_garden_pot") ||
                        !ActionQueueCompiler.IsSpringOnionGrab(source)) return null;
                    var (botanist, level) = ActionQueueCompiler.SpringOnionSkills(snapshot);
                    return SpringOnionHarvestPolicy.CertainQuality(botanist, level) is int quality
                        ? new(quality) : null;

                case "collect_machine_output":
                    if (ReadParameter(step.Parameters, "machine_location_id") != step.TargetLocation ||
                        ReadIntParameter(step.Parameters, "output_stack") != quantity ||
                        !ReadBool(source, "ready_for_harvest") ||
                        !source.TryGetProperty("held_item", out var held) || held.ValueKind != JsonValueKind.Object ||
                        ReadString(held, "qualified_item_id") != id || ReadNullableInt(held, "stack") != quantity)
                        return null;
                    return MachineOutputCapacity.Read(source, held);

                case "collect_spawned_object":
                    if (!ReadBool(source, "is_spawned_object") || ReadString(source, "qualified_item_id") != id ||
                        ReadString(source, "spawned_object_pickup_status") != "ready" ||
                        ReadNullableInt(source, "projected_harvest_quality") is not int grade ||
                        ReadIntParameter(step.Parameters, "projected_harvest_quality") != grade ||
                        ReadNullableInt(source, "projected_total_quantity") != quantity)
                        return null;
                    return new(grade, ReadNullableInt(source, "maximum_stack_size"));
            }

            var expected = ReadParameter(step.Parameters, "expected_output_items_json");
            if (string.IsNullOrWhiteSpace(expected)) return null;
            if (step.Kind == "collect_crab_pot")
            {
                if (ReadString(source, "crab_pot_collect_status") != "ready" ||
                    !ReadBool(source, "crab_pot_ready_for_harvest") ||
                    ReadString(source, "crab_pot_output_qualified_item_id") != id ||
                    ReadNullableInt(source, "crab_pot_output_stack_on_collect") != quantity ||
                    ReadNullableInt(source, "crab_pot_output_quality") is not int grade ||
                    ReadString(source, "crab_pot_output_state_context") != "post_inventory_receive" ||
                    ReadString(source, "crab_pot_expected_output_items_json") != expected)
                    return null;
                return new(grade);
            }

            if (ReadIntParameter(step.Parameters, "expected_output_quality") is not int projected) return null;
            if (pond)
            {
                if (ReadStateFieldValue(snapshot, "farm", "farm_identity") is not { } farm ||
                    ReadString(farm, "location_id") != step.TargetLocation ||
                    !source.TryGetProperty("fish_pond", out var fish) || fish.ValueKind != JsonValueKind.Object ||
                    ReadNullableInt(fish, "preferred_target_tile_x") != step.TargetTileX ||
                    ReadNullableInt(fish, "preferred_target_tile_y") != step.TargetTileY ||
                    ReadString(fish, "output_status") != "ready" || ReadString(fish, "output_qualified_item_id") != id ||
                    ReadNullableInt(fish, "output_stack") != quantity || ReadNullableInt(fish, "output_quality") != projected ||
                    ReadString(fish, "output_items_json") != expected)
                    return null;
            }
            else if (step.Kind != "collect_animal_product" ||
                !source.TryGetProperty("animal_id", out var animal) || animal.ToString() != ReadParameter(step.Parameters, "target_runtime_identity") ||
                ReadString(source, "harvest_status") != "ready" || ReadString(source, "harvest_output_qualified_item_id") != id ||
                ReadNullableInt(source, "harvest_output_quantity") != quantity || ReadNullableInt(source, "harvest_output_quality") != projected ||
                ReadString(source, "harvest_expected_output_items_json") != expected)
                return null;
            return new(projected);
        }

        public void Accept(Projection projection)
        {
            accepted[projection.Key] = projection.Quantity;
            NewSlots = projection.SlotsAfter;
        }
    }
}
