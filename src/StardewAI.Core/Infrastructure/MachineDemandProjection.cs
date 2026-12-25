using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.MachineProcessingWindow;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal sealed record MachineDemandProjection(
    string DemandClass,
    string MachineScale,
    string HorizonStatus,
    string TimingStatus,
    int Priority,
    bool PriorityTaskRequired,
    string[] PriorityTaskSources,
    bool ProductionCapacityRequired,
    int PotentialInputCount,
    int BacklogInputUnits,
    string EconomicValueStatus,
    int BacklogProcessingNetValue,
    int CapacityDeficitProcessingNetValue,
    MachineDemandEconomicValue StoreValue,
    int PlacedSameMachineCount,
    int InventorySameMachineCount,
    int IdleSameMachineCount,
    int ProcessCycleMinutes,
    int NextArrivalDays,
    int NextArrivalUnits,
    int NextArrivalServiceIntervalDays,
    int CapacityBeforeNextArrival,
    int CapacityDeficitUnits,
    int CapacityBetweenArrivalWaves,
    int ArrivalWaveCapacityDeficitUnits,
    int RequiredAdditionalMachineCount,
    int LatestBuildLeadMinutes,
    int MinutesUntilNextArrival,
    bool BuildWindowOpen,
    string NextArrivalSource,
    string CommitmentLedgerId,
    int CommitmentLedgerRevision,
    string[] CommitmentIds,
    bool CollectionPathRequired,
    string CollectionPathSource)
{
    public bool HasDemand =>
        Priority > 0 &&
        (!PriorityTaskRequired || RequiredAdditionalMachineCount > 0);
}

internal static class MachineDemandProjectionEvaluator
{
    private const int MinimumCraftAndPlacementLeadMinutes = 60;

    public static MachineDemandProjection Evaluate(
        SnapshotEnvelope snapshot,
        JsonElement recipe,
        StrategyCommitmentLedger? commitmentLedger = null)
    {
        var qualifiedId = ReadString(recipe, "output_qualified_item_id");
        var itemId = ReadString(recipe, "output_item_id");
        var inputs = ReadPotentialInputs(snapshot, recipe, commitmentLedger, out var fullyReserved);
        var predictedOutputs = inputs.SelectMany(input => input.Outputs).Distinct().ToArray();
        var outputs = predictedOutputs
            .Concat(ReadCapabilityOutputs(recipe))
            .Distinct()
            .ToArray();
        var taskSources = ReadPriorityTaskSources(
            snapshot,
            qualifiedId,
            itemId,
            outputs);
        var potentialInputCount = Math.Max(0, ReadInt(recipe, "potential_loadable_input_count"));
        var backlogUnits = inputs.Sum(input => Math.Max(0, input.Stack));
        var batches = inputs.Sum(input => input.Cycles);
        var fleet = ReadFleetCapacity(snapshot, qualifiedId);
        var cropWave = MachineCropWaveProjectionEvaluator.Evaluate(
            snapshot,
            recipe,
            inputs,
            commitmentLedger);
        var clock = SnapshotGameClockBudgetReader.CurrentTime(snapshot);
        var window = MachineProcessingWindow.Create(clock, cropWave.Days, backlogUnits > 0);
        var windowMinutes = window.Minutes;
        var fleetMinutes = fleet.Rows.Select(row => Math.Max(0, windowMinutes - row.BusyMinutes)).ToArray();
        var inventorySameMachineCount = ReadInventorySameMachineCount(snapshot, qualifiedId, commitmentLedger);
        var current = MachineWindowCapacity.Measure(
            inputs.Select(i => new MachineCycle(i.Cycles, i.ProcessMinutes)), window, fleetMinutes,
            inventorySameMachineCount, workshop: cropWave.Days < 0);

        // Keep harvest recipes separate from the current backlog. A busy machine
        // contributes only after its residual processing time in the service window.
        var service = MachineProcessingWindow.Create(cropWave.Days == 0 ? clock : 600,
            cropWave.ServiceIntervalDays, hasBacklog: false);
        var serviceFleet = fleet.Rows.Select(row =>
            Math.Max(0, service.Minutes - Math.Max(0, row.BusyMinutes - windowMinutes))).ToArray();
        var arrival = MachineWindowCapacity.Measure(cropWave.Loads, service, serviceFleet,
            inventorySameMachineCount, calculateLead: false);
        var requiredAdditional = taskSources.Length > 0
            ? fleet.Rows.Length + inventorySameMachineCount == 0 ? 1 : 0
            : Math.Max(current.Additional, arrival.Additional);
        var cycleMinutes = batches > 0 ? current.CycleMinutes : cropWave.ProcessMinutes;
        var latestBuildLead = current.Lead;
        var buildWindowOpen = requiredAdditional > 0 &&
            (taskSources.Length > 0 ||
             cropWave.Days < 0 ||
             window.PreparationDue(latestBuildLead, MinimumCraftAndPlacementLeadMinutes));
        var horizonComplete = (batches > 0 && !current.Unresolved) ||
            (service.Minutes > 0 && !arrival.Unresolved && cropWave.Loads.Any(row => row.Cycles > 0));
        var productionRequired = horizonComplete && requiredAdditional > 0 && buildWindowOpen;
        var collectionRequired = ReadInt(recipe, "times_crafted") == 0;
        var machineData =
            recipe.TryGetProperty(
                "output_machine_data",
                out var outputMachineData) &&
            outputMachineData.ValueKind == JsonValueKind.Object
                ? outputMachineData
                : default;
        var noExtras = ReadInt(machineData, "additional_consumed_item_count", -1) == 0;
        // Preserve the historical salePrice diagnostic. Never use it as a missing store quote.
        var economicValue = MachineDemandEconomicValueProjection.Evaluate(
            inputs, window, fleetMinutes, inventorySameMachineCount, noExtras);
        var storeValue = MachineDemandEconomicValueProjection.Evaluate(
            inputs, window, fleetMinutes, inventorySameMachineCount, noExtras, useStorePrices: true);

        var machineScale = taskSources.Length > 0
            ? "collection_scale_one_off"
            : cropWave.Days >= 0
                ? "factory_scale_batch"
                : backlogUnits > 0
                    ? "workshop_scale_recurring_or_bounded"
                    : collectionRequired
                        ? "collection_scale_one_off"
                        : "no_current_scale";
        var noFreeInputs = fullyReserved && inputs.Length == potentialInputCount && cropWave.Days < 0;
        var demandClass = taskSources.Length > 0
            ? "priority_task_requirement"
            : productionRequired
                ? "production_capacity_requirement"
                : collectionRequired
                    ? "collection_path_requirement"
                    : requiredAdditional > 0 && horizonComplete && !buildWindowOpen
                        ? "deferred_until_latest_build_window"
                        : !horizonComplete && potentialInputCount > 0 && !noFreeInputs
                            ? "blocked_incomplete_capacity_horizon"
                            : "no_proven_current_requirement";
        var priority = taskSources.Length > 0 ? 300 : productionRequired ? 200 : collectionRequired ? 100 : 0;
        var horizonStatus = current.Unresolved || arrival.Unresolved
            ? "incomplete_mixed_cycle_schedule"
            : batches > 0 && current.CycleMinutes == 0
                ? "bounded_mixed_cycle_schedule"
            : cropWave.Days >= 0 && cropWave.ProcessMinutes > 0
            ? cropWave.Source == "committed_strategy_ledger"
                ? "committed_crop_wave_static_native_machine_trigger_and_conservative_base_growth"
                : cropWave.Source == "live_and_committed_crop_wave"
                    ? "live_and_committed_crop_wave_static_native_machine_trigger_earliest_boundary"
                    : "live_crop_wave_static_native_machine_trigger_or_current_probe"
            : noFreeInputs ? "complete_current_inputs_reserved"
            : inputs.Length == 0
            ? potentialInputCount > 0
                ? "incomplete_legacy_input_count_without_lossless_rows"
                : "complete_no_current_probed_input_backlog"
            : inputs.Any(input => input.BatchSize == 0)
                ? "incomplete_or_ambiguous_input_batch_size"
            : cycleMinutes <= 0
                ? "incomplete_native_output_duration_unavailable"
                : "bounded_one_day_workshop_service_horizon_no_live_crop_wave";
        var timingStatus = taskSources.Length > 0
            ? "open_priority_task"
            : collectionRequired && !productionRequired
                ? "open_first_craft_collection_path"
                : requiredAdditional <= 0 && (current.Unresolved || arrival.Unresolved)
                    ? "blocked_projection_incomplete"
                : requiredAdditional <= 0 && current.OutsideHorizon
                    ? "deferred_unfinishable_cycles_before_arrival"
                : requiredAdditional <= 0 && arrival.OutsideHorizon && service.Minutes > 0
                    ? "deferred_no_complete_cycle_between_arrivals"
                : requiredAdditional <= 0
                    ? "deferred_existing_fleet_clears_backlog_within_horizon"
                    : !horizonComplete
                        ? "blocked_projection_incomplete"
                        : buildWindowOpen
                            ? "open_latest_build_window_reached"
                            : "deferred_too_early_machine_would_idle";

        return new MachineDemandProjection(
            demandClass,
            machineScale,
            horizonStatus,
            timingStatus,
            priority,
            taskSources.Length > 0,
            taskSources,
            productionRequired,
            potentialInputCount,
            backlogUnits,
            economicValue.Status,
            economicValue.BacklogNetValue,
            economicValue.CapacityDeficitNetValue,
            storeValue,
            fleet.Rows.Length,
            inventorySameMachineCount,
            fleet.Rows.Count(row => row.BusyMinutes == 0),
            cycleMinutes,
            cropWave.Days,
            cropWave.Units,
            cropWave.ServiceIntervalDays,
            current.Capacity,
            current.Deficit,
            arrival.Capacity,
            arrival.Deficit,
            requiredAdditional,
            latestBuildLead,
            windowMinutes,
            buildWindowOpen,
            cropWave.Source,
            commitmentLedger?.LedgerId ?? string.Empty,
            commitmentLedger?.Revision ?? 0,
            cropWave.CommitmentIds,
            collectionRequired,
            collectionRequired ? "craft_master_uncompleted_learned_recipe" : "already_crafted_at_least_once");
    }

    private static PotentialMachineDemandInput[] ReadPotentialInputs(
        SnapshotEnvelope snapshot, JsonElement recipe, StrategyCommitmentLedger? ledger, out bool fullyReserved)
    {
        fullyReserved = false;
        if (!recipe.TryGetProperty("potential_loadable_inputs", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<PotentialMachineDemandInput>();
        }

        var probes = rows.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object).ToArray();
        var free = FreeStacks(snapshot, ledger, probes, out fullyReserved);
        return probes
            .Select((row, index) => new PotentialMachineDemandInput(
                ReadString(row, "qualified_item_id"),
                ReadString(row, "item_id"),
                free[index],
                TryReadNonnegativeInt(
                    row,
                    "unit_sale_price",
                    out var inputSalePrice),
                inputSalePrice,
                ReadPredictedOutputs(row),
                TryReadNonnegativeInt(row, "sell_to_store_price", out var storePrice) ? storePrice : null))
            .ToArray();
    }

    internal static int[] FreeStacks(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        JsonElement[] probes, out bool fullyReserved)
    {
        var claims = ledger?.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active)
            .ToArray() ?? [];
        var duplicateSlots = probes.GroupBy(row => NullableReadInt(row, "slot_index"))
            .Where(g => g.Key.HasValue && g.Count() > 1).Select(g => g.Key!.Value).ToHashSet();
        var supply = ProjectPlayerInputs(snapshot, claims);
        var reservedStacks = 0;

        // A probe describes a physical player stack before reservations. Keep
        // its recipe evidence even when none of this stack is free to process.
        int FreeStack(JsonElement probe)
        {
            var stack = Math.Max(0, ReadInt(probe, "stack"));
            var slot = NullableReadInt(probe, "slot_index");
            if (slot.HasValue && duplicateSlots.Contains(slot.Value)) return 0;
            if (claims.Length == 0) return stack;
            var item = ReadString(probe, "qualified_item_id");
            if (supply is null) return 0;
            if (slot is null || !supply.TryGetValue(slot.Value, out var source))
            {
                // Legacy projections can omit unrelated stacks from the graph.
                return claims.Any(r => r.QualifiedItemId == item) ? 0 : stack;
            }
            var quality = probe.TryGetProperty("quality", out _) ? NullableReadInt(probe, "quality") : 0;
            if (source.Item != item || source.Quality != quality || source.Stack != stack)
                return 0;
            if (source.Free == 0 && stack > 0) reservedStacks++;
            return source.Free;
        }

        var free = probes.Select(FreeStack).ToArray();
        fullyReserved = reservedStacks > 0 && reservedStacks == free.Length;
        return free;
    }

    private static Dictionary<int, (string Item, int Quality, int Stack, int Free)>? ProjectPlayerInputs(
        SnapshotEnvelope snapshot, MaterialReservation[] claims)
    {
        if (claims.Length == 0 || !MaterialInventoryGraphReader.TryRead(snapshot, out var graph) || graph is null)
            return null;
        if (snapshot.PlayerId.Status == FieldStatus.Available &&
            (!long.TryParse(snapshot.PlayerId.Value, out var owner) || owner != graph.PlayerId))
            return null;
        var supply = new MaterialSupplyProjection().Project(graph, claims);
        if (supply.Status != "available") return null;
        var playerId = "player:" + graph.PlayerId;
        var player = graph.InventoryNodes.SingleOrDefault(n => n.NodeId == playerId);
        if (player is not { ActorUseAuthorized: true, SupplyState: "available" }) return null;
        return (from slot in player.Slots
                join row in supply.Slots.Where(r => r.NodeId == playerId) on slot.SlotIndex equals row.SlotIndex
                select (slot.SlotIndex, slot.QualifiedItemId, slot.Quality, slot.Stack, row.AvailableQuantity))
            .ToDictionary(row => row.SlotIndex, row => (row.QualifiedItemId, row.Quality, row.Stack, row.AvailableQuantity));
    }

    internal static int ReadInventorySameMachineCount(
        SnapshotEnvelope snapshot,
        string qualifiedItemId,
        StrategyCommitmentLedger? ledger)
    {
        var placement = ReadStateFieldValue(
            snapshot,
            "player",
            "machine_placement");
        if (!placement.HasValue ||
            placement.Value.ValueKind != JsonValueKind.Object ||
            !placement.Value.TryGetProperty("rows", out var rows) ||
            rows.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        long total = 0;
        var counted = new HashSet<int>();
        var guard = new InventoryPlacementMaterialReservationGuard();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind == JsonValueKind.Object &&
                string.Equals(
                    ReadString(row, "qualified_item_id"),
                    qualifiedItemId,
                    StringComparison.OrdinalIgnoreCase))
            {
                // Placement blocks the whole slot, even for a partial reservation.
                // Legacy projections without slot identity are not aliases of slot zero.
                var slot = ReadInt(row, "inventory_slot_index", -1);
                if (slot >= 0 && (!counted.Add(slot) ||
                    guard.Evaluate(ledger, slot, qualifiedItemId).ReservationIds.Length > 0))
                    continue;
                total += Math.Max(0, ReadInt(row, "stack"));
                if (total >= int.MaxValue)
                {
                    return int.MaxValue;
                }
            }
        }
        return (int)total;
    }

    private static PredictedMachineDemandOutput[] ReadPredictedOutputs(JsonElement input)
    {
        if (!input.TryGetProperty("accepting_contexts", out var contexts) || contexts.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<PredictedMachineDemandOutput>();
        }

        return contexts.EnumerateArray()
            .Where(context => context.ValueKind == JsonValueKind.Object &&
                context.TryGetProperty("predicted_output", out var output) &&
                output.ValueKind == JsonValueKind.Object &&
                string.Equals(ReadString(output, "status"), "available", StringComparison.Ordinal))
            .Select(context => ReadPredictedOutput(context.GetProperty("predicted_output")))
            .Where(output => output.ProcessMinutes > 0 &&
                (!string.IsNullOrWhiteSpace(output.QualifiedItemId) || !string.IsNullOrWhiteSpace(output.ItemId)))
            .Distinct()
            .ToArray();
    }

    private static PredictedMachineDemandOutput[] ReadCapabilityOutputs(JsonElement recipe)
    {
        if (!recipe.TryGetProperty("output_machine_data", out var machineData) || machineData.ValueKind != JsonValueKind.Object ||
            !machineData.TryGetProperty("output_rules", out var rules) || rules.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<PredictedMachineDemandOutput>();
        }

        var outputs = new List<PredictedMachineDemandOutput>();
        foreach (var rule in rules.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object))
        {
            var minutes = ReadRuleProcessMinutes(rule);
            if (rule.TryGetProperty("output_item", out var outputItem) && outputItem.ValueKind == JsonValueKind.Object &&
                IsStaticCapabilityOutput(outputItem))
            {
                outputs.Add(ReadCapabilityOutput(outputItem, minutes));
            }
            if (rule.TryGetProperty("output_items", out var outputItems) && outputItems.ValueKind == JsonValueKind.Array)
            {
                outputs.AddRange(outputItems.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.Object && IsStaticCapabilityOutput(item))
                    .Select(item => ReadCapabilityOutput(item, minutes)));
            }
        }
        return outputs.Where(output => !string.IsNullOrWhiteSpace(output.ItemId)).ToArray();
    }

    private static int ReadRuleProcessMinutes(JsonElement rule)
    {
        var minutes = ReadInt(rule, "minutes_until_ready", -1);
        if (minutes >= 0)
        {
            return minutes;
        }
        var days = ReadInt(rule, "days_until_ready", -1);
        return days > 0 ? checked(days * FullGameDayMinutes) : 0;
    }

    private static bool IsStaticCapabilityOutput(JsonElement output) =>
        string.IsNullOrWhiteSpace(ReadString(output, "condition")) &&
        string.IsNullOrWhiteSpace(ReadString(output, "per_item_condition")) &&
        string.IsNullOrWhiteSpace(ReadString(output, "output_method"));

    private static PredictedMachineDemandOutput ReadCapabilityOutput(JsonElement output, int processMinutes) => new(
        ReadString(output, "qualified_item_id"),
        ReadString(output, "item_id"),
        ReadString(output, "preserve_type"),
        ReadString(output, "preserve_id"),
        Array.Empty<string>(),
        processMinutes,
        -1,
        "capability_summary_not_exact_input_probe",
        false,
        0,
        0,
        0);

    private static PredictedMachineDemandOutput ReadPredictedOutput(JsonElement output)
    {
        var item = output.TryGetProperty("item", out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : default;
        var salePriceKnown = TryReadNonnegativeInt(
            output,
            "sale_price",
            out var salePrice);
        var stackKnown = TryReadPositiveInt(
            output,
            "stack",
            out var stack);
        var requiredCountKnown = TryReadPositiveInt(
            output,
            "required_count",
            out var requiredCount);
        return new PredictedMachineDemandOutput(
            item.ValueKind == JsonValueKind.Object ? ReadString(item, "qualified_item_id") : string.Empty,
            item.ValueKind == JsonValueKind.Object ? ReadString(item, "item_id") : string.Empty,
            ReadString(output, "preserve_type"),
            ReadString(output, "preserved_item_id"),
            ReadStringArray(output, "output_context_tags").Length > 0
                ? ReadStringArray(output, "output_context_tags")
                : item.ValueKind == JsonValueKind.Object
                    ? ReadStringArray(item, "context_tags")
                    : Array.Empty<string>(),
            Math.Max(0, ReadInt(output, "effective_minutes_until_ready",
                ReadInt(output, "override_minutes_until_ready", ReadInt(output, "rule_minutes_until_ready")))),
            ReadInt(output, "additional_consumed_item_count", -1),
            ReadString(output, "training_eligibility_status"),
            salePriceKnown,
            salePrice,
            stackKnown ? stack : 0,
            requiredCountKnown ? requiredCount : 0,
            TryReadNonnegativeInt(output, "sell_to_store_price", out var storePrice) ? storePrice : null);
    }

    private static bool TryReadNonnegativeInt(
        JsonElement row,
        string property,
        out int value)
    {
        value = 0;
        return row.TryGetProperty(property, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out value) &&
            value >= 0;
    }

    private static bool TryReadPositiveInt(
        JsonElement row,
        string property,
        out int value)
    {
        return TryReadNonnegativeInt(
                   row,
                   property,
                   out value) &&
               value > 0;
    }

    private static string[] ReadPriorityTaskSources(
        SnapshotEnvelope snapshot,
        string qualifiedId,
        string itemId,
        IReadOnlyCollection<PredictedMachineDemandOutput> outputs)
    {
        var sources = new List<string>();
        var quests = ReadStateFieldValue(snapshot, "quests", "active_quests");
        if (quests.HasValue && quests.Value.ValueKind == JsonValueKind.Array)
        {
            foreach (var quest in quests.Value.EnumerateArray())
            {
                if (quest.ValueKind != JsonValueKind.Object || ReadBool(quest, "completed") == true ||
                    !quest.TryGetProperty("per_type_fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var type = ReadString(quest, "runtime_type", "unknown");
                var required = MachineItemIdentity.Quest(type, ReadString(fields, "item_id"));
                if (required.Length == 0) continue;
                var sourceSuffix = type + ":" + ReadString(quest, "id", "unknown");
                if (type != "CraftingQuest" && outputs.Any(output =>
                    ExactTaskOutput(output) &&
                    MachineItemIdentity.Matches(required, output.QualifiedItemId, output.ItemId)))
                {
                    sources.Add("ordinary_quest:" + sourceSuffix);
                }
                else if (string.Equals(required, MachineItemIdentity.Machine(qualifiedId, itemId), StringComparison.Ordinal))
                {
                    sources.Add(
                        "ordinary_quest_machine_item:" + sourceSuffix);
                }
            }
        }

        sources.AddRange(SpecialCollectionSources(snapshot, outputs));

        var raccoon = ReadStateFieldValue(snapshot, "world_progress", "raccoon_request");
        if (raccoon.HasValue && raccoon.Value.ValueKind == JsonValueKind.Object &&
            string.Equals(ReadString(raccoon.Value, "projection_status"), "exact_native_Raccoon.GetBundle", StringComparison.Ordinal) &&
            ReadBool(raccoon.Value, "request_available") == true &&
            raccoon.Value.TryGetProperty("ingredients", out var ingredients) && ingredients.ValueKind == JsonValueKind.Array)
        {
            foreach (var ingredient in ingredients.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object && ReadBool(row, "completed") != true))
            {
                var requiredId = ReadString(ingredient, "item_id");
                var preservesId = ReadString(ingredient, "preserves_item_id");
                if (outputs.Any(output => MachineItemIdentity.Matches(requiredId, output.QualifiedItemId, output.ItemId) &&
                    (string.IsNullOrWhiteSpace(preservesId) ||
                     string.Equals(output.PreservedItemId, "DROP_IN", StringComparison.OrdinalIgnoreCase) ||
                     MachineItemIdentity.Matches(preservesId, output.PreservedItemId, ""))))
                {
                    sources.Add("raccoon_bundle:ingredient:" + ReadInt(ingredient, "ingredient_index"));
                }
            }
        }
        return sources.Distinct(StringComparer.Ordinal).OrderBy(source => source, StringComparer.Ordinal).ToArray();
    }

    // Donate, Deliver and several other objectives expose the same tags. Only
    // collecting the output advances an active, positive CollectObjective.
    private static IEnumerable<string> SpecialCollectionSources(
        SnapshotEnvelope snapshot, IReadOnlyCollection<PredictedMachineDemandOutput> outputs)
    {
        var orders = ReadStateFieldValue(snapshot, "quests", "special_orders");
        if (orders is not { ValueKind: JsonValueKind.Array } ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "quests", "special_orders")))
            yield break;

        foreach (var order in orders.Value.EnumerateArray())
        {
            var key = ReadString(order, "quest_key");
            if (string.IsNullOrWhiteSpace(key) || ReadString(order, "quest_state") is not ("InProgress" or "0") ||
                !order.TryGetProperty("objectives", out var objectives) || objectives.ValueKind != JsonValueKind.Array)
                continue;

            for (var index = 0; index < objectives.GetArrayLength(); index++)
            {
                var objective = objectives[index];
                if (ReadString(objective, "runtime_type") != "CollectObjective" ||
                    ReadBool(objective, "fail_on_completion") || ReadBool(objective, "complete", true) ||
                    !TryReadNonnegativeInt(objective, "current_count", out var current) ||
                    !TryReadPositiveInt(objective, "max_count", out var required) || current >= required ||
                    !objective.TryGetProperty("per_type_fields", out var fields) || !ReadBool(fields, "available") ||
                    !fields.TryGetProperty("acceptable_context_tag_sets", out var sets) || sets.ValueKind != JsonValueKind.Array)
                    continue;

                if (outputs.Any(output => ExactTaskOutput(output) && sets.EnumerateArray().Any(set =>
                        set.ValueKind == JsonValueKind.String && TagSetMatches(set.GetString(), output.ContextTags))))
                    yield return "special_order:" + key + ":objective:" + index;
            }
        }
    }

    internal static bool MatchesSpecialCollectionInput(SnapshotEnvelope snapshot, string[] sources, JsonElement input) =>
        input.TryGetProperty("predicted_output", out var output) && ReadString(output, "status") == "available" &&
        SpecialCollectionSources(snapshot, [ReadPredictedOutput(output)]).Any(source =>
            sources.Contains(source, StringComparer.Ordinal));

    private static FleetProjection ReadFleetCapacity(SnapshotEnvelope snapshot, string qualifiedId)
    {
        var machines = ReadStateFieldValue(snapshot, "farm", "machines");
        if (!machines.HasValue || machines.Value.ValueKind != JsonValueKind.Array)
        {
            return new FleetProjection(Array.Empty<FleetRow>());
        }
        return new FleetProjection(machines.Value.EnumerateArray()
            .Where(row => row.ValueKind == JsonValueKind.Object &&
                string.Equals(ReadString(row, "qualified_item_id"), qualifiedId, StringComparison.Ordinal))
            .Select(row => new FleetRow(ReadBool(row, "ready_for_harvest") == true ? 0 : Math.Max(0, ReadInt(row, "minutes_until_ready"))))
            .ToArray());
    }

    private static bool TagSetMatches(string? query, IReadOnlyCollection<string> contextTags)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }
        return query.Split(',').All(requiredGroup =>
            requiredGroup.Split('/').Any(requiredTag =>
                contextTags.Contains(requiredTag.Trim(), StringComparer.OrdinalIgnoreCase)));
    }

    private static bool ExactTaskOutput(
        PredictedMachineDemandOutput output) =>
        output.AdditionalConsumedItemCount == 0 &&
        string.Equals(
            output.TrainingEligibilityStatus,
            "exact_current_snapshot_probe_supported",
            StringComparison.Ordinal) &&
        (!string.IsNullOrWhiteSpace(output.QualifiedItemId) ||
         !string.IsNullOrWhiteSpace(output.ItemId));

    private static string[] ReadStringArray(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? string.Empty).ToArray()
            : Array.Empty<string>();

    private sealed record FleetRow(int BusyMinutes);
    private sealed record FleetProjection(FleetRow[] Rows);
}
