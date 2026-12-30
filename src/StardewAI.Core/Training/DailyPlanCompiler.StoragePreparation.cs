using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
    private static bool FullBagSlotRelease(PolicyEventCandidatePrediction row) =>
        row.Rank == 1 && IsBagRelease(row);

    private static bool IsBagRelease(PolicyEventCandidatePrediction row) =>
        CandidateParameter(row, CandidateOptionAvailabilityEvaluator.TeacherStorage) == "release_inventory_slot" &&
        WholeStackTransfer(row);

    private static bool YieldSpaceRelease(PolicyEventCandidatePrediction row) =>
        CandidateParameter(row, CandidateOptionAvailabilityEvaluator.TeacherStorage) == CandidateOptionAvailabilityEvaluator.YieldWorkSlot &&
        WholeStackDeposit(row);

    private static bool WholeStackDeposit(PolicyEventCandidatePrediction row) =>
        row.Rank == 1 && WholeStackTransfer(row);

    private static bool WholeStackTransfer(PolicyEventCandidatePrediction row) =>
        row is { Rank: > 0, OptionId: "inventory.transfer_item", Kind: "transfer_inventory_item",
            Quantity: > 0, EnergyCost: 0, SlotIndex: >= 0, TileX: not null, TileY: not null } &&
        Untimed(row) &&
        CandidateInt(row, "quantity") == row.Quantity && CandidateInt(row, "expected_source_stack") == row.Quantity &&
        CandidateInt(row, "source_slot_index") == row.SlotIndex &&
        CandidateParameter(row, "qualified_item_id") == row.QualifiedItemId &&
        CandidateParameter(row, "source_node_id")?.StartsWith("player:", System.StringComparison.Ordinal) == true &&
        CandidateParameter(row, "destination_node_id")?.StartsWith("chest:", System.StringComparison.Ordinal) == true;

    private static bool IsWorkDeposit(SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan,
        PolicyEventCandidatePrediction row)
    {
        if (DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int empty ||
            empty != 0 && (empty != 1 || !YieldSpaceRelease(row)) ||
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
        return (empty == 0 || distance == 0) && distance <= int.MaxValue &&
            ProjectWholeStackDeposit(snapshot, row, (int)distance, empty) is { } player &&
            player.Slots.Any(slot => slot.SlotIndex == row.SlotIndex &&
                CandidateOptionAvailabilityEvaluator.CanDepositResource(snapshot, slot, inventory, snapshot.GameVersion));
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
    internal static bool FeasibleVisitQuote(PolicyEventCandidatePrediction visit, PolicyEventCandidatePrediction other,
        PolicyEventCandidatePrediction prep, SmallModelPlanEnvelope direct, SmallModelPlanEnvelope pair,
        bool firstStorageTrip = false)
    {
        if (ResolvedDeparture(visit) is not { } hop || ResolvedDeparture(other) != hop ||
            !Untimed(visit) || !Untimed(other) || visit.OptionId != "social.talk_npc" || other.OptionId != visit.OptionId ||
            other.EnergyCost != visit.EnergyCost || other.EstimatedTicks != visit.EstimatedTicks ||
            CandidateInt(visit, "expected_friendship_delta") is not > 0) return false;

        foreach (var row in new[] { visit, other })
            if (DailyGreeting.Target(row.OptionId, row.Kind, row.CandidateId,
                    row.Parameters.Select(p => (p.Name, p.Value))) is null ||
                CandidateParameter(row, "grandpa_binding_rule_id") != "grandpa.direct.raise_friendships") return false;
        bool Matches(string field) => CandidateParameter(visit, field) is { Length: > 0 } value &&
            value == CandidateParameter(other, field);
        if (!Matches("friendship_row_exists_before") || !Matches("friendship_points_before") ||
            !Matches("expected_friendship_delta") || !Matches("grandpa_friendship_deficit_before") ||
            !Matches("grandpa_friendship_deficit_after")) return false;
        if (Matches("target_location") && Matches("social_route.projected_followup_minutes") &&
            Matches("route.projected_end_map") && Matches("route.projected_end_x") && Matches("route.projected_end_y"))
            return true;
        static bool PricedEndpoint(PolicyEventCandidatePrediction row) =>
            CandidateParameter(row, "target_location") is { Length: > 0 } map &&
            CandidateParameter(row, "route.projected_end_map") == map &&
            CandidateInt(row, "route.projected_end_x") >= 0 && CandidateInt(row, "route.projected_end_y") >= 0 &&
            CandidateInt(row, "social_route.projected_followup_minutes") >= 0;
        return PricedEndpoint(visit) && PricedEndpoint(other) && EntryRoomAlternative(prep, visit, direct, pair, firstStorageTrip);
    }

    // Only a matching tool trip can price a different, equally rewarding
    // optional visit. Bound the premium including both return quotes by the
    // cost of repeating the shared exit once. No return or catch is assumed.
    private static bool EntryRoomAlternative(PolicyEventCandidatePrediction prep,
        PolicyEventCandidatePrediction visit, SmallModelPlanEnvelope direct, SmallModelPlanEnvelope pair,
        bool firstStorageTrip)
    {
        if (!pair.CandidateAudit.Any(a => a.CandidateId == visit.CandidateId && a.Decision == "skipped" &&
                a.Reasons.Contains("projected_social_schedule_conflict")) ||
            direct.Steps is not [{ Kind: "traverse_connector", EstimatedMinutes: > 0 } exit] ||
            pair.Steps is not [_, .., { Kind: "traverse_connector", EstimatedMinutes: > 0 } next]) return false;

        if (CloseReserve(exit) is not int original || CloseReserve(next) is not int alternative) return false;
        if (prep.OptionId == "inventory.transfer_item")
            return prep.Kind == "transfer_inventory_item" && CandidateParameter(prep,
                    CandidateOptionAvailabilityEvaluator.TeacherStorage) == CandidateOptionAvailabilityEvaluator.EntryWorkSlot &&
                pair.Steps is [{ Kind: "move_to_tile", EstimatedMinutes: 0 },
                    { Kind: "transfer_material", EstimatedMinutes: > 0 } deposit, _] &&
                next.EstimatedMinutes == exit.EstimatedMinutes &&
                (long)alternative + deposit.EstimatedMinutes.Value - original < exit.EstimatedMinutes.Value;

        // FirstStorageBeforeVisit has already checked the recipe gap, capacity
        // or carried chest. Schedule charges the job including its approach.
        // Bound just the change to the exit and return, not the shared work.
        if (!firstStorageTrip || prep.Rank != 1 || prep.LocationId != "Farm" ||
            pair.Steps is not ([{ EstimatedMinutes: > 0 }, _] or
                [{ Kind: "move_to_tile", EstimatedMinutes: >= 0 }, { EstimatedMinutes: > 0 }, _])) return false;
        var job = pair.Steps[^2].Kind;
        var matches = Discretionary(prep)
            ? job == (prep.Kind == "clear_obstacle_tile" ? "clear_obstacle" : prep.Kind)
            : prep.OptionId == "farm.process_machines" && prep.Kind is "craft_storage_item" or "place_storage_item" &&
                job == prep.Kind;
        return matches && (long)alternative - original + next.EstimatedMinutes.Value - exit.EstimatedMinutes.Value
            < exit.EstimatedMinutes.Value;
    }

    private static bool MatchingToolTrip(SnapshotEnvelope snapshot, PolicyEventCandidatePrediction[] rows,
        PolicyEventCandidatePrediction departure) =>
        EntryGiftCapacity.Preparation(snapshot) is { } gift && ResolvedDeparture(departure) is { } hop &&
        rows.Any(r => r.OptionId == "quest.advance" && ReadyNow(r) && ResolvedDeparture(r) == hop &&
            CandidateParameter(r, "quest_event_id") == gift.EventId &&
            CandidateParameter(r, "quest_event_script_sha256") == gift.ScriptSha256);

    // Compare only the first currently ranked job. A possible tree drop is not
    // stock: after each job, re-read the bag, reservations, recipe and route.
    private static PolicyEventCandidatePrediction? FirstStorageBeforeVisit(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, PolicyEventCandidatePrediction departure, int? empty,
        StrategyCommitmentLedger? ledger, StrategyCommitmentRead? read)
    {
        if (empty is null || departure.LocationId != "Farm" || !Untimed(departure) ||
            ReadStateFieldString(snapshot, "player", "location_id") != departure.LocationId ||
            rows.Where(r => r.Rank == 1).Take(2).ToArray() is not [{ LocationId: "Farm" } first] ||
            rows.Count(r => r.CandidateId == first.CandidateId) != 1) return null;

        if (CandidateParameter(first, CandidateOptionAvailabilityEvaluator.TeacherStorage) ==
            CandidateOptionAvailabilityEvaluator.EntryWorkSlot)
        {
            if (!WholeStackDeposit(first) || !MatchingToolTrip(snapshot, rows, departure) ||
                CandidateInt(first, "stand_tile_x") is not int sx || CandidateInt(first, "stand_tile_y") is not int sy ||
                sx != ReadStateFieldIntOptional(snapshot, "player", "tile_x") ||
                sy != ReadStateFieldIntOptional(snapshot, "player", "tile_y") ||
                System.Math.Abs((long)first.TileX!.Value - sx) + System.Math.Abs((long)first.TileY!.Value - sy) != 1 ||
                ProjectWholeStackDeposit(snapshot, first, 0, empty.Value) is not { } player ||
                !TryReadStrictStateFieldValue(snapshot, "player", "inventory", out var inventory) ||
                inventory.ValueKind != System.Text.Json.JsonValueKind.Array ||
                !player.Slots.Any(s => s.SlotIndex == first.SlotIndex && CandidateOptionAvailabilityEvaluator.CanDepositResource(snapshot, s, inventory)))
                return null;
            return first;
        }
        if (empty == 0 && first is { Available: true, TimelineStatus: "ready_now" } && FullBagSlotRelease(first))
            return CanStoreBeforeVisit(snapshot, first, departure, ledger) ? first : null;
        if (empty is not (0 or 1)) return null;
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

    // One physical slot, not a forecast of loot on another map. Preserve carried
    // deliveries and donations even when the note is not readable yet.
    private static bool CanStoreBeforeVisit(SnapshotEnvelope snapshot, PolicyEventCandidatePrediction deposit,
        PolicyEventCandidatePrediction visit, StrategyCommitmentLedger? ledger)
    {
        if (ledger is null || ledger.PreparedMaterialTransfer is not null ||
            MaterialTransferIntentBinder.NodesRequiringPreparation(ledger).Any(node =>
                node == CandidateParameter(deposit, "source_node_id") ||
                node == CandidateParameter(deposit, "destination_node_id")) ||
            DailyGreeting.Target(visit.OptionId, visit.Kind, visit.CandidateId,
                visit.Parameters.Select(p => (p.Name, p.Value))) is null) return false;
        return FreeOfCarriedDemand(snapshot, deposit.QualifiedItemId, deposit.SlotIndex,
            CandidateInt(deposit, "quality"), deposit.Quantity);
    }

    internal static bool FreeOfCarriedDemand(SnapshotEnvelope snapshot, string itemId, int? slot, int? quality, int quantity)
    {
        if (!TryReadStrictStateFieldValue(snapshot, "quests", "active_quests", out var active) ||
            active.ValueKind != JsonValueKind.Array ||
            !TryReadStrictStateFieldValue(snapshot, "quests", "special_orders", out var orders) ||
            orders.ValueKind != JsonValueKind.Array ||
            !TryReadStrictStateFieldValue(snapshot, "world_progress", "community_center", out var center) ||
            center.ValueKind != JsonValueKind.Object ||
            !center.TryGetProperty("bundle_rows", out var bundles) || bundles.ValueKind != JsonValueKind.Array)
            return false;

        foreach (var quest in active.EnumerateArray())
        {
            if (quest.ValueKind != JsonValueKind.Object) return false;
            if (ReadNullableBool(quest, "completed") == true || ReadNullableBool(quest, "accepted") == false) continue;
            if (!quest.TryGetProperty("per_type_fields", out var fields) || fields.ValueKind != JsonValueKind.Object ||
                !ReadBool(fields, "available")) return false;
            var item = ReadString(fields, "item_id");
            if (item == itemId || "(O)" + item == itemId) return false;
        }

        if (TeacherBundleDemand.Read(snapshot, new TeacherBundleChoices()).Any(need =>
                need.Item == itemId && need.MinimumQuality <= quality &&
                need.Quantity <= quantity)) return false;
        // Optional bundle columns have no unconditional demand. Keep a stack
        // offered by the bridge for any such column until the next observation.
        return !bundles.EnumerateArray().Any(row => row.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty("donation_candidates", out var offers) && offers.ValueKind == JsonValueKind.Array &&
            offers.EnumerateArray().Any(offer => offer.ValueKind == JsonValueKind.Object &&
                ReadNullableInt(offer, "inventory_slot_index") == slot &&
                ReadString(offer, "qualified_item_id") == itemId));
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
        return ProjectWholeStackDeposit(snapshot, prep, 0) is { } player &&
            shipments.All(s => s.Quantity > 0 && player.Slots.Any(slot =>
                slot.SlotIndex != prep.SlotIndex && slot.SlotIndex == s.SlotIndex &&
                slot.QualifiedItemId == s.QualifiedItemId && slot.Stack > s.Quantity));
    }

    private static MaterialInventoryNode? ProjectWholeStackDeposit(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction prep, int distance, int empty = 0)
    {
        if (!MaterialTransferIntentBinder.TryBuildIntent(prep.Parameters, out var intent) || intent == null ||
            !intent.SourceNodeId.StartsWith("player:", System.StringComparison.Ordinal) ||
            intent.Quantity <= 0 || prep.EstimatedTicks != MaterialTransferBudgetPolicy.EstimatedTicks(distance, intent.Quantity) ||
            intent.SourceSlotIndex != prep.SlotIndex || intent.Quantity != prep.Quantity ||
            intent.QualifiedItemId != prep.QualifiedItemId ||
            !MaterialTransferIntentBinder.TryReadGraph(snapshot, out var graph) || graph == null ||
            graph.InventoryNodes.Where(n => n.InventoryKind == "player_inventory").ToArray() is not [var player] ||
            player.NodeId != intent.SourceNodeId || player.LocationId != prep.LocationId ||
            player.Capacity <= 0 || player.Capacity - player.Slots.Length != empty ||
            !graph.InventoryNodes.Any(n => n.NodeId == intent.DestinationNodeId &&
                n.TileX == prep.TileX && n.TileY == prep.TileY) ||
            new MaterialTransferProjector().Project(graph, intent) is not { Status: "projected", SourceStackAfter: 0 })
            return null;

        return player;
    }
}
