using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.GoalConditionedBootstrap;
using System.Text.Json;

namespace StardewAI.LiveTrainingLoop;

public static class CropTeacherRequiredToolSupply
{
    public static string? MissingSiteTool(MoneyRevenueCropSitePreparationPlan plan)
    {
        // Do not interrupt an executable frontier or hide an unrelated site failure.
        if (plan.Steps.Length == 0 || plan.Steps.Any(row => row.PlanStatus is
                "direct_till_ready" or "clear_then_fresh_snapshot_rebind" or "clear_access_then_fresh_snapshot_rebind"))
            return null;
        var unfinished = plan.Steps.Where(row => row.PlanStatus != "already_prepared").ToArray();
        return unfinished.Length > 0 && unfinished.All(row => row.PlanStatus == "blocked" &&
            row.BlockReasons is ["till_soil_required_hoe_missing"]) ? "hoe" : null;
    }

    public static CropTeacherToolSupplyPlan SelectTransfer(SnapshotEnvelope snapshot,
        StrategyCommitmentLedger ledger, string toolKind)
    {
        if (toolKind != "hoe") throw new InvalidDataException("crop_teacher_tool_supply_unsupported_requirement");
        if (snapshot.SaveId.Status != FieldStatus.Available || snapshot.PlayerId.Status != FieldStatus.Available ||
            snapshot.SaveId.Value != ledger.SaveId || snapshot.PlayerId.Value != ledger.PlayerId ||
            ledger.SourceStateHash != snapshot.StateHash ||
            !MaterialInventoryGraphReader.TryRead(snapshot, out var graph))
            throw new InvalidDataException("crop_teacher_tool_supply_source_unavailable");
        var players = graph!.InventoryNodes.Where(row => row.InventoryKind == "player_inventory" &&
            row.NodeId == "player:" + graph.PlayerId.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (players.Length != 1 || !players[0].ActorUseAuthorized || players[0].SupplyState != "available")
            throw new InvalidDataException("crop_teacher_tool_supply_player_inventory_unavailable");
        static bool IsHoe(MaterialInventorySlot slot) => slot.Stack == 1 && slot.MaximumStackSize == 1 &&
            slot.QualifiedItemId == "(T)Hoe" && slot.RuntimeType == "StardewValley.Tools.Hoe";
        if (players[0].Slots.Any(IsHoe))
            throw new InvalidDataException("crop_teacher_tool_supply_tool_already_held");
        var supply = new MaterialSupplyProjection().Project(graph, ledger.MaterialReservations);
        if (supply.Status != "available")
            throw new InvalidDataException("crop_teacher_tool_supply_reservations_unavailable");
        var candidates = new List<(CropSaleStockTransferPreparation Preparation, PolicyEventCandidatePrediction Candidate)>();
        foreach (var chest in graph.InventoryNodes.Where(row => row.InventoryKind == "chest" &&
                     row.ActorUseAuthorized && row.SupplyState == "available" && row.LocationId == players[0].LocationId))
        foreach (var slot in chest.Slots.Where(IsHoe))
        {
            var free = supply.Slots.Where(row => row.NodeId == chest.NodeId && row.SlotIndex == slot.SlotIndex &&
                row.QualifiedItemId == slot.QualifiedItemId).ToArray();
            if (free.Length != 1 || free[0].AvailableQuantity < 1) continue;
            var intent = new MaterialTransferIntent
            {
                SourceNodeId = chest.NodeId, DestinationNodeId = players[0].NodeId,
                SourceSlotIndex = slot.SlotIndex, QualifiedItemId = slot.QualifiedItemId,
                Quality = slot.Quality, Quantity = 1, ExpectedSourceStack = slot.Stack
            };
            var preparation = CropSaleStockTransferPreparation.CreateInventoryLease(snapshot, ledger, intent, out _);
            if (preparation is null) continue;
            var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[]
            {
                new OptionAvailabilityCandidate { OptionId = "inventory.transfer_item",
                    Parameters = CropSaleStockMaterialTransferBinding.ToParameters(preparation.PreviewLedger) }
            }, includeExecutorCalibrationOptions: true, commitmentLedger: preparation.PreviewLedger);
            candidates.AddRange(new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability, "earn_money")
                .Where(row => row.Available && row.Kind == "transfer_inventory_item")
                .Select(row => (preparation, row)));
        }
        var minutes = SnapshotGameClockBudgetReader.AvailableMinutes(snapshot, GameClockBudgetPolicy.AutonomousRecoveryStartTime);
        if (!minutes.HasValue) throw new InvalidDataException("crop_teacher_tool_supply_clock_unavailable");
        foreach (var selected in candidates.OrderBy(row => row.Candidate.EstimatedTicks)
                     .ThenBy(row => row.Candidate.CandidateId, StringComparer.Ordinal))
        {
            var plan = new DailyPlanCompiler().Compile(new[] { selected.Candidate }, snapshot.StateHash,
                "earn_money", ExecutionTargetProfiles.TrainingSingleplayer, 1, minutes.Value, 0);
            if (plan.Steps.Length > 0 && plan.CandidateAudit.All(row => row.Decision == "accepted"))
                return new(selected.Preparation.Request, BindNativeTransfer(plan), selected.Candidate);
        }
        throw new InvalidDataException("crop_teacher_tool_supply_no_available_owned_transfer");
    }

    public static SmallModelPlanEnvelope BindNativeTransfer(SmallModelPlanEnvelope plan)
    {
        var copy = JsonSerializer.Deserialize<SmallModelPlanEnvelope>(JsonSerializer.Serialize(plan))!;
        if (copy.Steps is not [var move, var transfer] || move.Kind != "move_to_tile" || transfer.Kind != "transfer_material" ||
            move.TargetLocation != transfer.TargetLocation ||
            transfer.Parameters.SingleOrDefault(row => row.Name == "stand_tile_x")?.Value != move.TargetTileX?.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            transfer.Parameters.SingleOrDefault(row => row.Name == "stand_tile_y")?.Value != move.TargetTileY?.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            copy.CandidateAudit is not [{ Decision: "accepted" }])
            throw new InvalidDataException("crop_teacher_tool_supply_native_transfer_recipe_changed");
        // The original transfer primitive owns BFS movement, chest interaction and pickup in one source-bound invocation.
        transfer.EstimatedMinutes = checked(move.EstimatedMinutes + transfer.EstimatedMinutes);
        copy.Steps = new[] { transfer };
        return copy;
    }
}

public sealed record CropTeacherToolSupplyPlan(ReservationPortfolioCommitRequest Request,
    SmallModelPlanEnvelope Plan, PolicyEventCandidatePrediction Candidate);
