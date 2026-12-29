using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // The teacher offers one specific stack, not permission to withdraw,
    // transfer a partial stack or choose a different inventory.
    private static bool HomeboundSlotRelease(PolicyEventCandidatePrediction row) =>
        row is { Rank: 1, OptionId: "inventory.transfer_item", Kind: "transfer_inventory_item",
            Quantity: > 0, EnergyCost: 0, SlotIndex: >= 0, TileX: not null, TileY: not null } &&
        Untimed(row) && CandidateParameter(row, CandidateOptionAvailabilityEvaluator.TeacherStorage) == "release_inventory_slot" &&
        CandidateInt(row, "quantity") == row.Quantity && CandidateInt(row, "expected_source_stack") == row.Quantity &&
        CandidateInt(row, "source_slot_index") == row.SlotIndex &&
        CandidateParameter(row, "qualified_item_id") == row.QualifiedItemId &&
        CandidateParameter(row, "source_node_id")?.StartsWith("player:", System.StringComparison.Ordinal) == true &&
        CandidateParameter(row, "destination_node_id")?.StartsWith("chest:", System.StringComparison.Ordinal) == true;

    private static bool IsHomeboundDeposit(SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan,
        PolicyEventCandidatePrediction row)
    {
        if (DailyPlanResourceBudget.KnownEmptySlots(snapshot) != 0 ||
            !TryReadStrictStateFieldValue(snapshot, "player", "inventory", out var inventory) ||
            inventory.ValueKind != System.Text.Json.JsonValueKind.Array ||
            ReadStateFieldIntOptional(snapshot, "player", "tile_x") is not int x ||
            ReadStateFieldIntOptional(snapshot, "player", "tile_y") is not int y ||
            plan.Steps is not [{ Kind: "move_to_tile", TargetTileX: int sx, TargetTileY: int sy },
                { Kind: "transfer_material", TargetTileX: int cx, TargetTileY: int cy } put] ||
            sx != CandidateInt(row, "stand_tile_x") || sy != CandidateInt(row, "stand_tile_y") ||
            cx != row.TileX || cy != row.TileY ||
            System.Math.Abs((long)cx - sx) + System.Math.Abs((long)cy - sy) != 1 ||
            !MaterialTransferIntentBinder.TryBuildIntent(put.Parameters, out _) ||
            MaterialTransferIntentBinder.RequiredParameterNames.Concat(new[] { "stand_tile_x", "stand_tile_y" })
                .Any(key => put.Parameters.Where(p => p.Name == key).Take(2).ToArray() is not [var param] ||
                    param.Value != CandidateParameter(row, key)))
            return false;

        // The same quoted interaction as an in-place deposit, plus this walk.
        // The action compiler and dispatch still recheck access and reservations.
        var distance = System.Math.Abs((long)x - sx) + System.Math.Abs((long)y - sy);
        return distance <= int.MaxValue && ProjectFullDeposit(snapshot, row, (int)distance) is { } player &&
            player.Slots.Any(slot => slot.SlotIndex == row.SlotIndex &&
                CandidateOptionAvailabilityEvaluator.CanDepositResource(slot, inventory));
    }

    // A first chest is already the top-ranked native recipe. Keep it in the
    // last-leg comparison only while its output still has the last free slot.
    // A workbench or an expansion would require a different inventory proof.
    public static bool HomeboundStorageCraftCandidate(PolicyEventCandidatePrediction row, string map) =>
        map == "Farm" && row is { Rank: 1, LocationId: "Farm", OptionId: "farm.process_machines",
            Kind: "craft_storage_item", Available: true, TimelineStatus: "ready_now",
            QualifiedItemId: "(BC)130", Quantity: 1, EnergyCost: 0 } &&
        CandidateParameter(row, CandidateOptionAvailabilityEvaluator.TeacherStorage) == "bootstrap_ordinary_storage" &&
        CandidateParameter(row, "storage_demand_class") == "bootstrap_ordinary_storage" &&
        CandidateParameter(row, "storage_role") == "ordinary_material" &&
        CandidateParameter(row, "crafting_source") == "native_personal_crafting_menu" &&
        CandidateParameter(row, "output_qualified_item_id") == row.QualifiedItemId &&
        CandidateInt(row, "output_count") == 1 &&
        CandidateParameter(row, "material_reservation_guard_status") == "ready_no_active_material_reservations";

    public static bool IsHomeboundStorageCraft(SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan,
        PolicyEventCandidatePrediction row)
    {
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        return HomeboundStorageCraftCandidate(row, map) &&
            DailyPlanResourceBudget.KnownEmptySlots(snapshot) == 1 &&
            StorageExpansionDemandProjection.Evaluate(snapshot) is
                { Status: "available", AcquisitionRequired: true, DemandClass: "bootstrap_ordinary_storage" } &&
            SingleReservedJob(snapshot, plan, row, map) && plan.Steps is [{ Kind: "craft_storage_item" }];
    }

    // A full bag and an already carried ordinary chest can be resolved in one
    // local operation. Never create an order to craft, ship or move someone else's stock.
    public static bool CarriedStorageCandidate(PolicyEventCandidatePrediction row, string map) =>
        row is { Rank: 1, LocationId: not null, OptionId: "farm.process_machines", Kind: "place_storage_item",
            Available: true, TimelineStatus: "ready_now", TileX: not null, TileY: not null,
            QualifiedItemId: "(BC)130", Quantity: 1, EnergyCost: 0, SlotIndex: >= 0 } &&
        row.LocationId == map && CandidateParameter(row, CandidateOptionAvailabilityEvaluator.TeacherStorage) == "placement_pending" &&
        CandidateParameter(row, "storage_role") == "ordinary_material" &&
        CandidateInt(row, "inventory_slot_index") == row.SlotIndex && CandidateInt(row, "inventory_stack_before") == 1;

    public static bool IsHomeboundPlacement(SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan,
        PolicyEventCandidatePrediction row, PolicyEventCandidatePrediction leg)
    {
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        return leg.CandidateId == "recovery:native_save_boundary" && leg.LocationId == map &&
            CandidateInt(leg, "stand_tile_x") is int doorX && CandidateInt(leg, "stand_tile_y") is int doorY &&
            CarriedStorageCandidate(row, map) && DailyPlanResourceBudget.KnownEmptySlots(snapshot) == 0 &&
            StorageExpansionDemandProjection.EvaluateExistingCapacity(snapshot).AcquisitionRequired &&
            SingleReservedJob(snapshot, plan, row, map) && plan.Steps is
                [{ Kind: "move_to_tile", TargetTileX: int x, TargetTileY: int y }, { Kind: "place_storage_item" } place] &&
            place.TargetTileX == row.TileX && place.TargetTileY == row.TileY &&
            CandidateInt(row, "stand_tile_x") == x && CandidateInt(row, "stand_tile_y") == y &&
            StoragePlacementLayoutProjection.PreservesWalk(snapshot, map, row.TileX!.Value, row.TileY!.Value,
                doorX, doorY, (x, y));
    }

    // This is only a feasibility quote for an uncommitted friendship plan.
    // Never substitute a person on a lease, a required introduction or a gift.
    private static bool EqualVisitQuote(PolicyEventCandidatePrediction visit, PolicyEventCandidatePrediction other)
    {
        if (ResolvedDeparture(visit) is not { } hop || ResolvedDeparture(other) != hop ||
            !Untimed(visit) || !Untimed(other) || visit.OptionId != "social.talk_npc" || other.OptionId != visit.OptionId ||
            other.EnergyCost != visit.EnergyCost || other.EstimatedTicks != visit.EstimatedTicks ||
            CandidateInt(visit, "expected_friendship_delta") is not > 0) return false;

        foreach (var row in new[] { visit, other })
            if (DailyGreeting.Target(row.OptionId, row.Kind, row.CandidateId,
                    row.Parameters.Select(p => (p.Name, p.Value))) is null ||
                CandidateParameter(row, "grandpa_binding_rule_id") != "grandpa.direct.raise_friendships") return false;
        foreach (var field in new[] { "target_location", "social_route.projected_followup_minutes",
                     "route.projected_end_map", "route.projected_end_x", "route.projected_end_y",
                     "friendship_row_exists_before", "friendship_points_before", "expected_friendship_delta",
                     "grandpa_friendship_deficit_before", "grandpa_friendship_deficit_after" })
            if (CandidateParameter(visit, field) is not { Length: > 0 } value ||
                value != CandidateParameter(other, field)) return false;
        return true;
    }

    // Compare only the first currently ranked job. A possible tree drop is not
    // stock: after each job, re-read the bag, reservations, recipe and route.
    private static PolicyEventCandidatePrediction? FirstStorageBeforeVisit(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, PolicyEventCandidatePrediction departure, int? empty,
        StrategyCommitmentLedger? ledger, StrategyCommitmentRead? read)
    {
        if (empty is not (0 or 1) || departure.LocationId != "Farm" || !Untimed(departure) ||
            ReadStateFieldString(snapshot, "player", "location_id") != departure.LocationId ||
            rows.Where(r => r.Rank == 1).Take(2).ToArray() is not [{ LocationId: "Farm" } first] ||
            rows.Count(r => r.CandidateId == first.CandidateId) != 1) return null;

        if (CarriedStorageCandidate(first, "Farm"))
            return StorageExpansionDemandProjection.EvaluateExistingCapacity(snapshot).AcquisitionRequired &&
                CandidateInt(first, "stand_tile_x") is int x && CandidateInt(first, "stand_tile_y") is int y &&
                PlacementPreservesDeparture(snapshot, first, departure, (x, y)) ? first : null;
        if (empty == 0) return null;

        if (StorageExpansionDemandProjection.Evaluate(snapshot) is not
            { Status: "available", AcquisitionRequired: true, DemandClass: "bootstrap_ordinary_storage" }) return null;
        if (HomeboundStorageCraftCandidate(first, "Farm")) return first;
        if (!Discretionary(first) || TeacherProductionTradeBudget.AcquisitionGaps(snapshot, ledger, read)
                .StorageIngredient is not { } need) return null;
        var drops = MinimumDrops(first);
        var capacity = new MinimumYieldCapacity(snapshot, empty);
        return drops.Any(p => p.Key.Item == need.Item && p.Value >= need.Missing) &&
            capacity.Fits(drops) && capacity.UsesLastSlot(drops) == false ? first : null;
    }

    // At the map edge the warp coordinate is outside the walkable grid.
    // Use the same approach tile as the connector compiler, never an arrival tile.
    private static bool PlacementPreservesDeparture(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction chest, PolicyEventCandidatePrediction departure, (int X, int Y) stand)
    {
        if (ResolvedDeparture(departure) is not { } hop ||
            PlanTileProjection.RouteGrid(snapshot) is not { } grid) return false;
        var width = ReadInt(grid, "width");
        var height = ReadInt(grid, "height");
        var (x, y) = (hop.X, hop.Y);
        if (x < 0 || y < 0 || x >= width || y >= height)
        {
            if (StoragePlacementLayoutProjection.BoundaryApproach(hop.Kind, x, y, width, height)
                is not { } approach)
                return false;
            (x, y) = (approach.X, approach.Y);
        }
        return StoragePlacementLayoutProjection.PreservesWalk(snapshot, hop.Source,
            chest.TileX!.Value, chest.TileY!.Value, x, y, stand);
    }

    private static PolicyEventCandidatePrediction? StorageBeforeShipping(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, SmallModelPlanEnvelope original, ISet<string> primary, int currentTime)
    {
        if (original.Steps is not [{ Kind: "move_to_tile", TargetTileX: int x, TargetTileY: int y } walk, _, ..] ||
            original.Steps.Skip(1).Any(s => s.Kind != "ship_inventory_item_to_bin") ||
            rows.Where(r => r.Rank == 1).Take(2).ToArray() is not [
                { Kind: "place_storage_item" or "transfer_inventory_item", EnergyCost: 0,
                  SlotIndex: >= 0, TileX: int cx, TileY: int cy } prep] ||
            primary.Contains(prep.CandidateId) || rows.Count(r => r.CandidateId == prep.CandidateId) != 1 ||
            prep.LocationId != walk.TargetLocation || prep.LocationId != ReadStateFieldString(snapshot, "player", "location_id") ||
            CandidateInt(prep, "stand_tile_x") is not int standX || CandidateInt(prep, "stand_tile_y") is not int standY ||
            standX != ReadStateFieldIntOptional(snapshot, "player", "tile_x") ||
            standY != ReadStateFieldIntOptional(snapshot, "player", "tile_y") ||
            (x, y) == (standX, standY))
            return null;

        var skipped = original.CandidateAudit.FirstOrDefault(a => a.CandidateId == prep.CandidateId);
        if (skipped == null || !skipped.Reasons.Contains("storage_recheck_after_prior_work")) return null;
        var batch = new List<(PolicyEventCandidatePrediction Row, SmallModelPlanCandidateAudit Cost)>();
        foreach (var accepted in original.CandidateAudit.Where(a => a.Decision == "accepted"))
        {
            if (!primary.Contains(accepted.CandidateId) ||
                rows.Where(r => r.CandidateId == accepted.CandidateId).Take(2).ToArray() is not
                    [{ Kind: "ship_inventory_item_to_bin", OptionId: "economy.ship_items", SlotIndex: int source } shipment] ||
                shipment.LocationId != prep.LocationId || CandidateInt(shipment, "slot_index") != source)
                return null;
            batch.Add((shipment, accepted));
        }
        if (batch.Count != original.Steps.Length - 1 ||
            !PreservesPrimaryBatch(currentTime, prep, skipped.CandidateMinutes, batch)) return null;

        var support = CandidateParameter(prep, CandidateOptionAvailabilityEvaluator.TeacherStorage);
        if (prep.Kind == "place_storage_item")
            return prep.OptionId == "farm.process_machines" && support == "placement_pending" &&
                CandidateInt(prep, "inventory_slot_index") == prep.SlotIndex &&
                CandidateParameter(prep, "storage_role") == "ordinary_material" &&
                CandidateInt(prep, "inventory_stack_before") == 1 && CandidateInt(prep, "route_distance_tiles") == 0 &&
                ParseCoordinate(prep.ExpectedEffect, "move_to_adjacent=") == (standX, standY) &&
                StoragePlacementLayoutProjection.PreservesWalk(snapshot, prep.LocationId, cx, cy, x, y) ? prep : null;

        // An existing chest changes no walkable tiles. A deposit is only useful here
        // if the original trip by itself leaves the bag full.
        return prep.OptionId == "inventory.transfer_item" && support == "release_inventory_slot" &&
            CandidateInt(prep, "target_tile_x") == cx && CandidateInt(prep, "target_tile_y") == cy &&
            System.Math.Abs((long)cx - standX) + System.Math.Abs((long)cy - standY) == 1 &&
            DepositFreesAdditionalSlot(snapshot, prep, batch.Select(b => b.Row)) ? prep : null;
    }

    private static bool DepositFreesAdditionalSlot(SnapshotEnvelope snapshot, PolicyEventCandidatePrediction prep,
        IEnumerable<PolicyEventCandidatePrediction> shipments)
    {
        return ProjectFullDeposit(snapshot, prep, 0) is { } player &&
            shipments.All(s => s.Quantity > 0 && player.Slots.Any(slot =>
                slot.SlotIndex != prep.SlotIndex && slot.SlotIndex == s.SlotIndex &&
                slot.QualifiedItemId == s.QualifiedItemId && slot.Stack > s.Quantity));
    }

    private static MaterialInventoryNode? ProjectFullDeposit(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction prep, int distance)
    {
        if (!MaterialTransferIntentBinder.TryBuildIntent(prep.Parameters, out var intent) || intent == null ||
            !intent.SourceNodeId.StartsWith("player:", System.StringComparison.Ordinal) ||
            intent.Quantity <= 0 || prep.EstimatedTicks != MaterialTransferBudgetPolicy.EstimatedTicks(distance, intent.Quantity) ||
            intent.SourceSlotIndex != prep.SlotIndex || intent.Quantity != prep.Quantity ||
            intent.QualifiedItemId != prep.QualifiedItemId ||
            !MaterialTransferIntentBinder.TryReadGraph(snapshot, out var graph) || graph == null ||
            graph.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.NodeId != intent.SourceNodeId || player.LocationId != prep.LocationId ||
            player.Capacity <= 0 || player.Slots.Length != player.Capacity ||
            !graph.InventoryNodes.Any(n => n.NodeId == intent.DestinationNodeId &&
                n.TileX == prep.TileX && n.TileY == prep.TileY) ||
            new MaterialTransferProjector().Project(graph, intent) is not { Status: "projected", SourceStackAfter: 0 })
            return null;

        return player;
    }
}
