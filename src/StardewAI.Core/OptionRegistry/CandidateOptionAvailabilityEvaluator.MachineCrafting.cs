using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private static EventCandidate[] MachineCraftingCandidates(
            SnapshotEnvelope snapshot,
            StrategyCommitmentLedger? commitmentLedger)
        {
            var context = ReadStateFieldValue(snapshot, "player", "machine_crafting");
            if (!context.HasValue || context.Value.ValueKind != JsonValueKind.Object ||
                !context.Value.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            return rows.EnumerateArray()
                .Where(row => row.ValueKind == JsonValueKind.Object)
                .SelectMany(row => BuildMachineCraftingCandidates(snapshot, row, commitmentLedger))
                .OrderBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
                .ToArray();
        }

        private static IEnumerable<EventCandidate> BuildMachineCraftingCandidates(
            SnapshotEnvelope snapshot,
            JsonElement row,
            StrategyCommitmentLedger? commitmentLedger)
        {
            yield return BuildMachineCraftingCandidate(snapshot, row, null, commitmentLedger);
            if (!row.TryGetProperty("workbench_crafting_sources", out var sources) ||
                sources.ValueKind != JsonValueKind.Array)
            {
                yield break;
            }
            foreach (var source in sources.EnumerateArray())
            {
                if (source.ValueKind == JsonValueKind.Object)
                {
                    yield return BuildMachineCraftingCandidate(snapshot, row, source, commitmentLedger);
                }
            }
        }

        private static EventCandidate BuildMachineCraftingCandidate(
            SnapshotEnvelope snapshot,
            JsonElement row,
            JsonElement? workbenchSource,
            StrategyCommitmentLedger? commitmentLedger)
        {
            var usesWorkbench = workbenchSource.HasValue;
            var source = workbenchSource ?? row;
            var recipeName = ReadString(row, "recipe_name");
            var outputQualifiedId = ReadString(row, "output_qualified_item_id");
            var outputItemId = ReadString(row, "output_item_id");
            var outputCount = Math.Max(1, ReadInt(row, "output_count_per_craft", 1));
            var timesCrafted = Math.Max(0, ReadInt(row, "times_crafted"));
            var ingredientRowsJson = source.TryGetProperty("ingredient_rows", out var ingredientRows)
                ? ingredientRows.GetRawText()
                : "[]";
            var craftingSource = usesWorkbench
                ? "native_workbench_crafting_menu"
                : "native_personal_crafting_menu";
            var readyStatus = usesWorkbench
                ? "ready_for_native_workbench_crafting_menu"
                : "ready_for_native_personal_crafting_menu";
            var candidateStatus = usesWorkbench
                ? ReadString(source, "craft_candidate_status")
                : ReadString(row, "craft_candidate_status");
            var workbenchAccessPointId = usesWorkbench
                ? ReadString(source, "workbench_access_point_id")
                : string.Empty;
            var sourceLocationId = usesWorkbench
                ? ReadString(source, "location_id")
                : ReadStateFieldString(snapshot, "player", "location_id");
            var targetX = usesWorkbench ? NullableReadInt(source, "tile_x") : null;
            var targetY = usesWorkbench ? NullableReadInt(source, "tile_y") : null;
            var sameLocation = string.Equals(
                sourceLocationId,
                ReadStateFieldString(snapshot, "player", "location_id"),
                StringComparison.Ordinal);
            var stand = usesWorkbench && sameLocation && targetX.HasValue && targetY.HasValue
                ? FindBestStandTile(snapshot, targetX.Value, targetY.Value)
                : null;
            var nativeContainerNodeIdsJson = usesWorkbench &&
                source.TryGetProperty("native_container_node_ids", out var nodeIds)
                    ? nodeIds.GetRawText()
                    : "[]";
            var demand = MachineDemandProjectionEvaluator.Evaluate(snapshot, row, commitmentLedger);
            var reservationGuard = new MachineCraftingMaterialReservationGuard().Evaluate(
                snapshot,
                ingredientRows,
                usesWorkbench,
                commitmentLedger);
            var materialOpportunityCost =
                MachineCraftMaterialOpportunityCostProjection.Evaluate(
                    ingredientRows,
                    usesWorkbench);
            var blockReasons = new List<string>();
            if (!string.Equals(candidateStatus, readyStatus, StringComparison.Ordinal))
            {
                blockReasons.Add(usesWorkbench
                    ? "machine_recipe_not_ready_for_native_workbench"
                    : "machine_recipe_not_ready_for_native_personal_crafting");
            }
            if (ReadBool(source, "output_inventory_acceptance_after_material_consumption") != true)
            {
                blockReasons.Add("machine_recipe_output_cannot_fit_after_material_consumption");
            }
            if (ActiveMenuOpenForCandidate(snapshot))
            {
                blockReasons.Add("machine_crafting_menu_must_be_clear");
            }
            if (string.IsNullOrWhiteSpace(recipeName) || string.IsNullOrWhiteSpace(outputQualifiedId))
            {
                blockReasons.Add("machine_recipe_identity_unavailable");
            }
            if (usesWorkbench && string.IsNullOrWhiteSpace(workbenchAccessPointId))
            {
                blockReasons.Add("machine_workbench_access_point_unavailable");
            }
            if (usesWorkbench && stand is null)
            {
                blockReasons.Add(sameLocation
                    ? "machine_workbench_adjacent_stand_tile_unavailable"
                    : "machine_workbench_requires_current_location_rebind");
            }
            if (!demand.HasDemand)
            {
                blockReasons.Add(demand.DemandClass == "blocked_incomplete_capacity_horizon"
                    ? "machine_capacity_horizon_incomplete"
                    : demand.DemandClass == "deferred_until_latest_build_window"
                        ? "machine_build_deferred_too_early"
                        : "machine_recipe_has_no_proven_task_production_or_collection_requirement");
            }
            if (!reservationGuard.Ready)
            {
                blockReasons.AddRange(reservationGuard.BlockingReasons);
            }

            return new EventCandidate
            {
                CandidateId = "machine-craft:" + recipeName + ":" + outputQualifiedId +
                    (usesWorkbench ? ":workbench:" + workbenchAccessPointId : string.Empty),
                Kind = "craft_machine_item",
                Available = blockReasons.Count == 0,
                LocationId = sourceLocationId,
                ExpectedEffect = "player.inventory.materials_consumed_by_native_recipe=true" +
                    ";recipe_name=" + recipeName +
                    ";output_qualified_item_id=" + outputQualifiedId +
                    ";output_item_id=" + outputItemId +
                    ";output_count=" + outputCount +
                    ";times_crafted_before=" + timesCrafted +
                    ";times_crafted_after=" + (timesCrafted + outputCount) +
                    ";machine_demand_class=" + demand.DemandClass +
                    ";machine_scale=" + demand.MachineScale +
                    ";machine_horizon_status=" + demand.HorizonStatus +
                    ";machine_timing_status=" + demand.TimingStatus +
                    ";machine_demand_priority=" + demand.Priority +
                    ";next_arrival_source=" + demand.NextArrivalSource +
                    ";required_additional_machine_count=" +
                    demand.RequiredAdditionalMachineCount +
                    ";placed_same_machine_count=" +
                    demand.PlacedSameMachineCount +
                    ";inventory_same_machine_count=" +
                    demand.InventorySameMachineCount +
                    ";machine_build_window_open=" +
                    demand.BuildWindowOpen.ToString().ToLowerInvariant() +
                    ";commitment_ledger_revision=" + demand.CommitmentLedgerRevision +
                    ";material_reservation_guard_status=" + reservationGuard.Status +
                    ";material_reservation_ledger_revision=" + reservationGuard.LedgerRevision +
                    ";material_reservation_request_priority=" + demand.Priority +
                    ";material_reservation_request_class=" +
                    MaterialReservationRequestClass(demand) +
                    ";priority_task_required=" + demand.PriorityTaskRequired.ToString().ToLowerInvariant() +
                    ";priority_task_sources_json=" +
                    JsonSerializer.Serialize(demand.PriorityTaskSources) +
                    ";production_capacity_required=" + demand.ProductionCapacityRequired.ToString().ToLowerInvariant() +
                    ";machine_economic_value_status=" +
                    demand.EconomicValueStatus +
                    ";machine_backlog_processing_net_value=" +
                    demand.BacklogProcessingNetValue +
                    ";machine_capacity_deficit_processing_net_value=" +
                    demand.CapacityDeficitProcessingNetValue +
                    ";machine_craft_material_opportunity_cost_status=" +
                    materialOpportunityCost.Status +
                    ";machine_craft_material_opportunity_cost=" +
                    materialOpportunityCost.TotalSaleValue +
                    MachineCraftMaterialOpportunityCostProjection.StoreEvidence(demand, ingredientRows, usesWorkbench) +
                    ";collection_path_required=" + demand.CollectionPathRequired.ToString().ToLowerInvariant() +
                    ";crafting_source=" + craftingSource +
                    ";native_contract=" + (usesWorkbench
                        ? "Workbench.checkForAction->MultipleMutexRequest->CraftingPage.receiveLeftClick"
                        : "CraftingPage.receiveLeftClick"),
                ItemId = outputItemId,
                QualifiedItemId = outputQualifiedId,
                Quantity = outputCount,
                EstimatedTicks = 30,
                EnergyCost = 0,
                AvailabilityClass = usesWorkbench
                    ? "transparent_machine_recipe_native_workbench_crafting"
                    : "transparent_machine_recipe_native_personal_crafting",
                BlockReasons = blockReasons.Distinct(StringComparer.Ordinal).ToArray(),
                Parameters = new[]
                {
                    Parameter("recipe_name", recipeName),
                    Parameter("output_qualified_item_id", outputQualifiedId),
                    Parameter("output_item_id", outputItemId),
                    Parameter("output_count", outputCount.ToString()),
                    Parameter("times_crafted_before", timesCrafted.ToString()),
                    Parameter("ingredient_rows_json", ingredientRowsJson),
                    Parameter("crafting_source", craftingSource),
                    Parameter("workbench_access_point_id", workbenchAccessPointId),
                    Parameter("workbench_container_node_ids_json", nativeContainerNodeIdsJson),
                    Parameter("location_id", sourceLocationId),
                    Parameter("target_tile_x", targetX?.ToString() ?? string.Empty),
                    Parameter("target_tile_y", targetY?.ToString() ?? string.Empty),
                    Parameter("stand_tile_x", stand?.X.ToString() ?? string.Empty),
                    Parameter("stand_tile_y", stand?.Y.ToString() ?? string.Empty),
                    Parameter("machine_demand_class", demand.DemandClass),
                    Parameter("machine_scale", demand.MachineScale),
                    Parameter("machine_horizon_status", demand.HorizonStatus),
                    Parameter("machine_timing_status", demand.TimingStatus),
                    Parameter("machine_demand_priority", demand.Priority.ToString()),
                    Parameter("priority_task_required", demand.PriorityTaskRequired.ToString().ToLowerInvariant()),
                    Parameter("priority_task_sources_json", JsonSerializer.Serialize(demand.PriorityTaskSources)),
                    Parameter("production_capacity_required", demand.ProductionCapacityRequired.ToString().ToLowerInvariant()),
                    Parameter(
                        "machine_economic_value_status",
                        demand.EconomicValueStatus),
                    Parameter(
                        "machine_backlog_processing_net_value",
                        demand.BacklogProcessingNetValue.ToString()),
                    Parameter(
                        "machine_capacity_deficit_processing_net_value",
                        demand.CapacityDeficitProcessingNetValue.ToString()),
                    Parameter(
                        "machine_craft_material_opportunity_cost_status",
                        materialOpportunityCost.Status),
                    Parameter(
                        "machine_craft_material_opportunity_cost",
                        materialOpportunityCost.TotalSaleValue.ToString()),
                    Parameter("potential_input_count", demand.PotentialInputCount.ToString()),
                    Parameter("backlog_input_units", demand.BacklogInputUnits.ToString()),
                    Parameter("placed_same_machine_count", demand.PlacedSameMachineCount.ToString()),
                    Parameter(
                        "inventory_same_machine_count",
                        demand.InventorySameMachineCount.ToString()),
                    Parameter("idle_same_machine_count", demand.IdleSameMachineCount.ToString()),
                    Parameter("process_cycle_minutes", demand.ProcessCycleMinutes.ToString()),
                    Parameter("next_arrival_days", demand.NextArrivalDays.ToString()),
                    Parameter("next_arrival_units", demand.NextArrivalUnits.ToString()),
                    Parameter("next_arrival_service_interval_days", demand.NextArrivalServiceIntervalDays.ToString()),
                    Parameter("capacity_before_next_arrival", demand.CapacityBeforeNextArrival.ToString()),
                    Parameter("capacity_deficit_units", demand.CapacityDeficitUnits.ToString()),
                    Parameter("capacity_between_arrival_waves", demand.CapacityBetweenArrivalWaves.ToString()),
                    Parameter("arrival_wave_capacity_deficit_units", demand.ArrivalWaveCapacityDeficitUnits.ToString()),
                    Parameter("required_additional_machine_count", demand.RequiredAdditionalMachineCount.ToString()),
                    Parameter("latest_build_lead_minutes", demand.LatestBuildLeadMinutes.ToString()),
                    Parameter("minutes_until_next_arrival", demand.MinutesUntilNextArrival.ToString()),
                    Parameter("machine_build_window_open", demand.BuildWindowOpen.ToString().ToLowerInvariant()),
                    Parameter("next_arrival_source", demand.NextArrivalSource),
                    Parameter("commitment_ledger_id", demand.CommitmentLedgerId),
                    Parameter("commitment_ledger_revision", demand.CommitmentLedgerRevision.ToString()),
                    Parameter("commitment_ids_json", JsonSerializer.Serialize(demand.CommitmentIds)),
                    Parameter("material_reservation_guard_status", reservationGuard.Status),
                    Parameter("material_reservation_ledger_id", reservationGuard.LedgerId),
                    Parameter("material_reservation_ledger_revision", reservationGuard.LedgerRevision.ToString()),
                    Parameter("material_reservation_ids_json", JsonSerializer.Serialize(reservationGuard.ReservationIds)),
                    Parameter(
                        "material_reservation_request_priority",
                        demand.Priority.ToString()),
                    Parameter(
                        "material_reservation_request_class",
                        MaterialReservationRequestClass(demand)),
                    Parameter("collection_path_required", demand.CollectionPathRequired.ToString().ToLowerInvariant()),
                    Parameter("collection_path_source", demand.CollectionPathSource)
                }
            };
        }

        private static string MaterialReservationRequestClass(
            MachineDemandProjection demand) =>
            demand.PriorityTaskRequired
                ? "active_collection_task"
                : demand.ProductionCapacityRequired
                    ? "production_capacity"
                    : demand.CollectionPathRequired
                        ? "collection_completion"
                        : "none";
    }
}
