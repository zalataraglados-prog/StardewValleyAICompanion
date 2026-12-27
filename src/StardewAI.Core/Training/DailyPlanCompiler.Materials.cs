using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Only a measured stack can be split between repeated actions. Exact
    // recipe/transfer bindings must be refreshed after their source changes.
    private readonly record struct MaterialDebit(string Node, int? Slot, string Item, int Amount,
        int? Stack = null, int? InventoryTotal = null, HashSet<int>? AfterBarrier = null);

    private sealed class MaterialReservations(TeacherBundleChoices? choices = null,
        SnapshotEnvelope? snapshot = null, StrategyCommitmentLedger? ledger = null)
    {
        private const string Player = "player:";
        private readonly Dictionary<(string Node, int Slot), MaterialDebit> slots = new();
        private readonly Dictionary<string, long> spent = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MaterialDebit> limits = new(StringComparer.OrdinalIgnoreCase);

        public MaterialDebit[] Project(PolicyEventCandidatePrediction candidate)
        {
            var item = candidate.QualifiedItemId;
            if (candidate.Kind == "complete_fish_pond_request")
            {
                var counts = candidate.Parameters.FirstOrDefault(p => p.Name == FishPondRequestAllocation.CountsParameter);
                if (!FishPondRequestAllocation.TryBind(CandidateParameter(candidate, "request_item_toolbar_slots_json"),
                    item, candidate.Quantity, counts?.Value, out var allocation))
                    return [new(Player, null, item, 0)];
                // A later use must rebind to the post-delivery physical stacks.
                return allocation.Where(row => row.Take > 0)
                    .Select(row => new MaterialDebit(Player, row.Slot, item, row.Take)).ToArray();
            }

            if (candidate.Kind == "load_machine_input_tile")
            {
                var slot = MachineInputSlot(candidate);
                var required = MachineInputCount(candidate) ?? 1;
                if (string.IsNullOrWhiteSpace(item)) item = ParseValue(candidate.ExpectedEffect, "qualified_item_id=");
                var use = new List<MaterialDebit>
                {
                    new(Player, slot, item, required, CandidateInt(candidate, CandidateOptionAvailabilityEvaluator.MachineFreeUnits)
                        ?? (candidate.Quantity > 0 ? candidate.Quantity : EffectCount(candidate, "input_stack_available")))
                };
                var extras = MachineAdditionalConsumedItems(candidate);
                var outside = extras.Length > 0 ? SlotsAfterBarrier(candidate, slot, extras) : null;
                foreach (var extra in extras)
                    use.Add(new(Player, null, extra.QualifiedItemId, extra.Amount, InventoryTotal: extra.Available,
                        AfterBarrier: outside?.GetValueOrDefault(extra.QualifiedItemId)));
                return use.ToArray();
            }

            if (candidate.Kind == "apply_fertilizer_tile")
                return [new(Player, candidate.SlotIndex, item, 1, FarmStack(candidate, CandidateInt(candidate, "fertilizer_stack_available")))];

            if (candidate.Kind == "plant_seed_tile")
            {
                var seed = PlantSeedId(candidate);
                var node = candidate.SlotIndex.HasValue ? Player : "seed:" + seed;
                return [new(node, candidate.SlotIndex ?? 0, item.Length == 0 ? seed : item, 1,
                    FarmStack(candidate, candidate.Quantity > 0 ? candidate.Quantity : null))];
            }

            if (candidate.Kind is "craft_machine_item" or "craft_storage_item" or "craft_quest_item" or
                "craft_crab_pot" or "craft_rain_totem" or "cook_recipe")
                return Recipe(candidate);

            if (candidate.Kind == "transfer_inventory_item" && candidate.SlotIndex is int sourceSlot &&
                CandidateParameter(candidate, "source_node_id") is { Length: > 0 } source)
                return [new(NodeKey(source), sourceSlot, item, Math.Max(1, candidate.Quantity))];

            if (InventorySlotReservationKey(candidate) is not int index) return [];
            if (string.IsNullOrEmpty(item)) item = CandidateParameter(candidate, "continuation.qualified_item_id");
            var amount = candidate.Kind is "ship_inventory_item_to_bin" or "sell_shop_item" or "transfer_inventory_item" ||
                candidate.OptionId is "economy.sell_items" or "economy.ship_items"
                ? Math.Max(1, candidate.Quantity) : 1;
            return [new(Player, index, item, amount)];
        }

        // A ReduceId limit is a reachable prefix, not necessarily the bag total.
        // Only a current native order validated against the claims can separate it
        // from an exact-slot use. Old scalar plans retain the shared limit.
        private Dictionary<string, HashSet<int>>? SlotsAfterBarrier(PolicyEventCandidatePrediction candidate,
            int? slot, AdditionalConsumedReservation[] extras)
        {
            if (snapshot is null || ledger is null || !ledger.MaterialReservations.Any(r =>
                    r.Status == StrategyCommitmentStatuses.Active && r.NodeId == "player:" + ledger.PlayerId &&
                    extras.Any(e => e.QualifiedItemId == r.QualifiedItemId)) ||
                CandidateParameter(candidate, "material_reservation_ledger_id") != ledger.LedgerId ||
                CandidateInt(candidate, "material_reservation_ledger_revision") != ledger.Revision ||
                candidate.TileX is not int x || candidate.TileY is not int y || slot is not int index ||
                ActionQueueCompiler.MachineAt(snapshot, candidate.LocationId, x, y) is not { } machine ||
                ActionQueueCompiler.MachineLoadableInputAt(machine, index) is not { } input ||
                SnapshotValueReader.ReadString(input, "qualified_item_id") != candidate.QualifiedItemId ||
                !machine.TryGetProperty("machine_data", out var data)) return null;
            var outside = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            if (CandidateOptionAvailabilityEvaluator.MachineExtras(snapshot, ledger, data, input,
                    out var available, out var amounts, afterBarrier: outside) is not null ||
                extras.Length != amounts.Count || extras.Any(e => e.Amount != amounts.GetValueOrDefault(e.QualifiedItemId) ||
                    e.Available != available.GetValueOrDefault(e.QualifiedItemId))) return null;
            return outside;
        }

        private MaterialDebit Limit(MaterialDebit debit)
        {
            if (!limits.TryGetValue(debit.Item, out var prior)) return debit;
            if (debit.InventoryTotal is not int total) return prior;
            return prior with
            {
                InventoryTotal = Math.Min(total, prior.InventoryTotal!.Value),
                AfterBarrier = prior.AfterBarrier is not null && debit.AfterBarrier is not null &&
                    prior.AfterBarrier.SetEquals(debit.AfterBarrier) ? prior.AfterBarrier : null
            };
        }

        private static int? FarmStack(PolicyEventCandidatePrediction candidate, int? physical) =>
            CandidateInt(candidate, FarmInputSupply.Limit) is int free && physical.HasValue
                ? Math.Min(free, physical.Value) : physical;

        private static int? EffectCount(PolicyEventCandidatePrediction row, string key) =>
            int.TryParse(ParseValue(row.ExpectedEffect, key + "="), out var value) ? value : null;

        private static string NodeKey(string node) =>
            node.StartsWith(Player, StringComparison.Ordinal) ? Player : node;

        private static MaterialDebit[] Recipe(PolicyEventCandidatePrediction candidate)
        {
            var cooking = candidate.Kind == "cook_recipe";
            var personal = !cooking && CandidateParameter(candidate, "crafting_source") != "native_workbench_crafting_menu";
            var use = new List<MaterialDebit>();
            void AddRows(string name)
            {
                var json = CandidateParameter(candidate, name);
                if (string.IsNullOrWhiteSpace(json)) return;
                using var doc = JsonDocument.Parse(json);
                var inputs = ExactCraftingMaterialConsumptionReader.ReadPlan(doc.RootElement, personal ? Player : null,
                    cooking ? "source_id" : "source_node_id");
                foreach (var row in inputs)
                    use.Add(new(NodeKey(row.NodeId), row.SlotIndex, row.QualifiedItemId, row.Quantity));
            }
            try
            {
                AddRows("ingredient_rows_json");
                if (cooking) AddRows("seasoning_rows_json");
            }
            catch (Exception ex) when (ex is JsonException or OverflowException)
            {
                return [new(Player, null, string.Empty, 0)];
            }
            return use.ToArray();
        }

        public void Check(PolicyEventCandidatePrediction candidate, MaterialDebit[] use, List<string> reasons)
        {
            var kind = candidate.Kind;
            if (choices?.Any == true && candidate.Parameters?.Any(p => p.Name == TeacherBundleTrade.Marker) == true &&
                use is [{ Node: Player, Slot: int source } debitToCheck] &&
                !choices.Allows(source, debitToCheck.Amount, slot => slots.GetValueOrDefault((Player, slot)).Amount,
                    candidate.OptionId is "economy.sell_items" or "economy.ship_items" &&
                    !candidate.Parameters.Any(p => p.Name == TeacherProductionTradeBudget.CollectionOnly)))
            {
                reasons.Add("teacher_bundle_material_required");
                return;
            }
            foreach (var debit in use)
            {
                if (debit.Amount <= 0 || debit.Slot < 0)
                {
                    reasons.Add("daily_plan_material_consumption_invalid");
                    return;
                }
                if (debit.Slot is int slot)
                {
                    var taken = 0;
                    if (slots.TryGetValue((debit.Node, slot), out var previous))
                    {
                        if (previous.Stack is null || debit.Stack is null || previous.Item != debit.Item ||
                            previous.Stack != debit.Stack)
                        {
                            reasons.Add("daily_plan_inventory_slot_already_reserved");
                            if (previous.Amount >= debit.Amount && kind is "ship_inventory_item_to_bin" or "transfer_inventory_item")
                                reasons.Add("daily_plan_inventory_slot_quantity_already_reserved");
                            return;
                        }
                        taken = previous.Amount;
                    }
                    if (debit.Stack is int stack && (long)taken + debit.Amount > stack)
                    {
                        reasons.Add(kind switch
                        {
                            "plant_seed_tile" => "daily_plan_seed_stack_already_reserved",
                            "apply_fertilizer_tile" => "daily_plan_fertilizer_stack_already_reserved",
                            _ => "daily_plan_machine_input_stack_already_reserved"
                        });
                        return;
                    }
                }

                // Secondary machine inputs (e.g. coal) can come from
                // any player slot. Account for exact-slot uses in both orders.
                if (debit.Node != Player || debit.Item.Length == 0) continue;
                var limit = Limit(debit);
                if (limit.InventoryTotal is not int available) continue;
                spent.TryGetValue(debit.Item, out var used);
                bool Outside(MaterialDebit row) => row.Slot is int index && limit.AfterBarrier?.Contains(index) == true;
                bool SameItem(MaterialDebit row) => row.Node == Player &&
                    string.Equals(row.Item, debit.Item, StringComparison.OrdinalIgnoreCase);
                if (limit.AfterBarrier is not null)
                    used -= slots.Values.Where(row => SameItem(row) && Outside(row)).Sum(row => (long)row.Amount);
                var requested = use.Where(row => SameItem(row) && !Outside(row)).Sum(row => (long)row.Amount);
                if (used + requested > available)
                {
                    reasons.Add(available <= 0 ? "daily_plan_machine_additional_consumed_inventory_unavailable" :
                        "daily_plan_machine_additional_consumed_stack_already_reserved");
                    return;
                }
            }
        }

        public void Accept(MaterialDebit[] use)
        {
            foreach (var debit in use)
            {
                if (debit.Slot is int slot)
                {
                    var key = (debit.Node, slot);
                    slots[key] = debit.Stack.HasValue && slots.TryGetValue(key, out var previous)
                        ? debit with { Amount = previous.Amount + debit.Amount } : debit;
                }
                if (debit.Node != Player || debit.Item.Length == 0) continue;
                spent.TryGetValue(debit.Item, out var amount);
                spent[debit.Item] = amount + debit.Amount;
                if (debit.InventoryTotal.HasValue) limits[debit.Item] = Limit(debit);
            }
        }
    }
}
