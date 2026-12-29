using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueDispatchReadinessService
{
    // The runtime must request the same ledger checks the backend enforces.
    public static bool RequiresMaterialGuard(string optionId, string? machineSupportId, string? materialGuard = null,
        Func<string, string?>? read = null) =>
        optionId == PreparedInventoryConsumptionContract.Consumer || WorkshopMaterialSupply.Applies(optionId) ||
        ReservedSlotConsumption.Applies(optionId, read?.Invoke("execution_option_id")) || CropSaleStockConsumptionPreflight.IsTrade(optionId) ||
        FarmInputSupply.Applies(optionId) || optionId == "executor.purchase_farmhouse_upgrade" ||
        CropSaleStockConsumptionPreflight.SocialItemKind(optionId, read ?? (_ => null)) != null ||
        DonationMaterialSupply.IsDonation(optionId, read ?? (_ => null)) ||
        optionId is "executor.read_book" or "executor.complete_fish_pond_request" or "executor.donate_museum_item" or "executor.craft_machine_item" or
            "executor.craft_storage_item" or "executor.craft_quest_item" or "executor.craft_crab_pot" or
            "executor.craft_rain_totem" or "executor.place_machine" or "executor.place_storage" ||
        optionId == "executor.load_machine_input" &&
            (!string.IsNullOrWhiteSpace(machineSupportId) || !string.IsNullOrWhiteSpace(materialGuard));

    public static bool RequiresPaymentCheck(string optionId, Func<string, string?> read) => optionId switch
    {
        "executor.buy_shop_item" or "executor.purchase_animal" or "executor.construct_building" or
            "executor.purchase_farmhouse_upgrade" or "executor.submit_tool_upgrade" => true,
        "executor.choose_animal_purchase_response" => !string.IsNullOrEmpty(read("expected_price")) ||
            !string.IsNullOrEmpty(read("continuation.expected_price")),
        "executor.traverse_connector" or "executor.interact" =>
            read(ToolUpgradeSupply.RouteStage) == "route_to_blacksmith_tool_upgrade" ||
            !string.IsNullOrEmpty(read("continuation.animal_type_id")) ||
            !string.IsNullOrEmpty(read("continuation.building_type")) ||
            read("quest_next_action") == "construct_building" && !string.IsNullOrEmpty(read("quest_id")) ||
            !string.IsNullOrEmpty(read("continuation.max_unit_price")) &&
            !string.IsNullOrEmpty(read("continuation.shop_id")) && !string.IsNullOrEmpty(read("continuation.qualified_item_id")),
        _ => false
    };

    public static bool RequiresEntryGiftCheck(string optionId, string? next) =>
        EntryGiftCapacity.Applies(optionId, next);

    public static bool RequiresObjectInteractionCheck(string optionId) => ObjectInteractionTrap.Applies(optionId);

    public static bool RequiresMineElevatorCheck(string optionId, Func<string, string?> read) => optionId switch
    {
        "executor.interact" => read("expected_action_type") == "MineElevator",
        "executor.move_to_tile" => !string.IsNullOrEmpty(read("elevator_action_tile_x")),
        "executor.close_menu" => read("target_runtime_type") == "MineElevatorMenu",
        _ => false
    };

    public static bool RequiresFishingCheck(string optionId, Func<string, string?> read) =>
        optionId == "executor.catch_fish" &&
        (!string.IsNullOrWhiteSpace(read("rod_qualified_item_id")) || !string.IsNullOrWhiteSpace(read("rod_is_efficient")));

    public static bool RequiresHarvestCheck(string optionId, Func<string, string?> read) =>
        optionId == "executor.harvest_crop" &&
        !string.Equals(read("harvest_method"), "Scythe", StringComparison.OrdinalIgnoreCase) &&
        (read("harvest_item_projection_status") == SpringOnionHarvestPolicy.Projection ||
            read("forage_crop") == "true" && read("forage_crop_id") == "1");

    public ActionQueueDispatchReadiness Evaluate(
        ActionQueueEnvelope queue,
        ActionQueueItem item,
        StrategyCommitmentLedger currentLedger,
        string currentStateHash,
        SnapshotEnvelope? snapshot = null,
        StrategyCommitmentRead? read = null)
    {
        var result = new ActionQueueDispatchReadiness
        {
            QueueId = queue.QueueId,
            QueueItemId = item.QueueItemId,
            OptionId = item.OptionId,
            StateHash = currentStateHash,
            CurrentLedgerId = currentLedger.LedgerId,
            CurrentLedgerRevision = currentLedger.Revision
        };
        var payment = RequiresPaymentCheck(item.OptionId, name => Parameter(item, name));
        if (payment)
        {
            var command = item.NormalizedCommand;
            if (item.Status != "pending" || command.OptionId != item.OptionId ||
                snapshot is null || snapshot.StateHash != currentStateHash)
                result.BlockingReasons = ["dispatch_payment_state_drifted"];
            else
                result.BlockingReasons = ActionQueueCompiler.RecheckPayment(
                    new SmallModelAction { OptionId = item.OptionId, Parameters = command.Parameters }, snapshot, currentLedger);
            if (result.BlockingReasons.Length != 0)
            {
                result.Status = "blocked";
                result.Ready = false;
                return result;
            }
            // Payment approval does not replace material or other action-specific guards.
        }
        if (snapshot is not null && ActionQueueCompiler.PlacementExitBlockReason(
            item.OptionId, item.NormalizedCommand.Parameters, snapshot, atDispatch: true) is { } exitReason)
        {
            result.Ready = false;
            result.Status = "blocked";
            result.BlockingReasons = [exitReason];
            return result;
        }
        if (snapshot is not null &&
            EntryGiftCapacity.Block(snapshot, item.OptionId, item.NormalizedCommand.Parameters) is { } entryBlock)
        {
            result.Ready = false;
            result.Status = "blocked";
            result.BlockingReasons = [entryBlock];
            return result;
        }
        if (snapshot is not null && ObjectInteractionTrap.Blocks(snapshot, item.OptionId, item.NormalizedCommand.Parameters))
        {
            result.Ready = false;
            result.Status = "blocked";
            result.BlockingReasons = [ObjectInteractionTrap.Reason];
            return result;
        }
        if (item.OptionId is "executor.complete_fish_pond_request" or "executor.read_book")
        {
            var command = item.NormalizedCommand;
            var action = new SmallModelAction { OptionId = command.OptionId, Parameters = command.Parameters };
            if (item.Status != "pending" || item.OptionId != command.OptionId || command.StateHash != currentStateHash ||
                snapshot is not null && snapshot.StateHash != currentStateHash)
                result.BlockingReasons = [item.OptionId == "executor.read_book"
                    ? "dispatch_read_book_drifted" : "dispatch_fish_pond_request_drifted"];
            else if (item.OptionId == "executor.read_book")
                result.BlockingReasons = ActionQueueCompiler.ValidateReadBookPlan(action, snapshot, currentLedger);
            else if (snapshot is not null)
                result.BlockingReasons = ActionQueueCompiler.ValidateFishPondPlan(action, snapshot, currentLedger);
            else if (!FishPondRequestSupply.Allows(null, currentLedger, action))
                result.BlockingReasons = ["fish_pond_request_toolbar_supply_unavailable"];
            result.Ready = result.BlockingReasons.Length == 0;
            result.Status = result.Ready ? "ready" : "blocked";
            return result;
        }
        if (item.OptionId == "executor.water_crop")
        {
            // Later tiles may carry the original queue hash. Check the current
            // frame for the tool and outstanding work at this exact target.
            var command = item.NormalizedCommand;
            result.BlockingReasons = item.Status != "pending" || command.OptionId != item.OptionId ||
                snapshot is null || snapshot.StateHash != currentStateHash
                ? ["dispatch_water_crop_state_drifted"]
                : ActionQueueCompiler.ValidateWaterCropPlan(
                    new SmallModelAction { OptionId = item.OptionId, Parameters = command.Parameters }, snapshot);
            if (result.BlockingReasons.Length == 0 && !WateringRefill.FitsCurrentFrame(snapshot!, item))
                result.BlockingReasons = ["watering_route_changed"];
            result.Ready = result.BlockingReasons.Length == 0;
            result.Status = result.Ready ? "ready" : "blocked";
            return result;
        }
        var fishing = RequiresFishingCheck(item.OptionId, name => Parameter(item, name));
        var elevator = RequiresMineElevatorCheck(item.OptionId, name => Parameter(item, name));
        var gift = item.OptionId == "rewards.claim_starter_gift";
        if (gift || elevator || fishing || RequiresHarvestCheck(item.OptionId, name => Parameter(item, name)))
        {
            var command = item.NormalizedCommand;
            if (item.Status != "pending" || command.OptionId != item.OptionId ||
                snapshot is null || snapshot.StateHash != currentStateHash || command.StateHash != currentStateHash)
                result.BlockingReasons = [gift ? "dispatch_starter_gift_state_drifted" : elevator ? "dispatch_elevator_state_drifted" :
                    fishing ? "dispatch_fishing_state_drifted" : "dispatch_harvest_state_drifted"];
            else
            {
                var action = new SmallModelAction { OptionId = command.OptionId, Parameters = command.Parameters };
                result.BlockingReasons = gift ? ActionQueueCompiler.ValidateStarterGiftPlan(action, snapshot)
                    : elevator ? ActionQueueCompiler.ValidateMineElevatorBinding(action, snapshot)
                    : fishing ? ActionQueueCompiler.ValidateCatchFishPlan(action, snapshot)
                    : ActionQueueCompiler.ValidateHarvestCropPlan(action, snapshot);
            }
            result.Ready = result.BlockingReasons.Length == 0;
            result.Status = result.Ready ? "ready" : "blocked";
            return result;
        }
        if (WorkshopMaterialSupply.Applies(item.OptionId))
        {
            var command = item.NormalizedCommand;
            var action = new SmallModelAction { OptionId = command.OptionId, Parameters = command.Parameters };
            result.BlockingReasons = item.Status != "pending" || item.OptionId != command.OptionId ||
                command.StateHash != currentStateHash || snapshot is null || snapshot.StateHash != currentStateHash
                ? ["dispatch_workshop_source_drifted"]
                : item.OptionId == "executor.tailor_item"
                    ? ActionQueueCompiler.ValidateTailorItemPlan(action, snapshot, currentLedger)
                    : ActionQueueCompiler.ValidateForgeItemPlan(action, snapshot, currentLedger);
            result.Ready = result.BlockingReasons.Length == 0;
            result.Status = result.Ready ? "ready" : "blocked";
            return result;
        }
        var bundleTrade = item.NormalizedCommand.Parameters.Any(p => p.Name == TeacherBundleTrade.Marker);
        if (ReservedSlotConsumption.Applies(item.OptionId, Parameter(item, "execution_option_id")))
        {
            var command = item.NormalizedCommand;
            result.Ready = item.Status == "pending" && item.OptionId == command.OptionId &&
                command.StateHash == currentStateHash && (snapshot is null || snapshot.StateHash == currentStateHash) &&
                ReservedSlotConsumption.Allows(snapshot, currentLedger, item.OptionId, command.Parameters);
            result.Status = result.Ready ? "ready" : "blocked";
            result.BlockingReasons = result.Ready ? [] : [ReservedSlotConsumption.Conflict];
            return result;
        }
        // A gift's bundle proof is additional to any explicit claim on its slot.
        var trade = !bundleTrade && CropSaleStockConsumptionPreflight.IsTrade(item.OptionId);
        var house = item.OptionId == "executor.purchase_farmhouse_upgrade";
        if (house || trade || CropSaleStockConsumptionPreflight.SocialItemKind(item.OptionId, name => Parameter(item, name)) != null)
        {
            var command = item.NormalizedCommand;
            if (item.Status != "pending" || item.OptionId != command.OptionId ||
                snapshot is null || snapshot.StateHash != currentStateHash || house && command.StateHash != currentStateHash)
                result.BlockingReasons = ["dispatch_material_source_drifted"];
            else if (house)
                result.BlockingReasons = ActionQueueCompiler.ValidateFarmhouseUpgradePlan(
                    new SmallModelAction { OptionId = item.OptionId, Parameters = command.Parameters }, snapshot, currentLedger);
            else if (trade)
                result.BlockingReasons = CropSaleStockConsumptionPreflight.RecheckTrade(
                    item.OptionId, command.Parameters, snapshot, currentLedger);
            else if (command.StateHash == currentStateHash)
                result.BlockingReasons = CropSaleStockConsumptionPreflight.Evaluate(item.OptionId, command.Parameters, snapshot, currentLedger);
            else if (!SocialItemStillAvailable(item, snapshot, currentLedger))
                result.BlockingReasons = ["dispatch_social_item_reserved_or_drifted"];
            result.Ready = result.BlockingReasons.Length == 0;
            result.Status = result.Ready ? "ready" : "blocked";
            if (!result.Ready || !bundleTrade)
                return result;
        }
        if (DonationMaterialSupply.IsDonation(item.OptionId, name => Parameter(item, name)))
        {
            result.Ready = item.Status == "pending" && item.OptionId == item.NormalizedCommand.OptionId &&
                item.NormalizedCommand.StateHash == currentStateHash && (snapshot is null || snapshot.StateHash == currentStateHash) &&
                DonationMaterialSupply.AllowsCommand(snapshot, currentLedger, item.OptionId, item.NormalizedCommand.Parameters);
            result.Status = result.Ready ? "ready" : "blocked";
            result.BlockingReasons = result.Ready ? [] : ["dispatch_donation_material_reserved_or_drifted"];
            if (!result.Ready || !bundleTrade)
                return result;
        }
        if (bundleTrade)
        {
            result.Ready = item.Status == "pending" && snapshot?.StateHash == currentStateHash &&
                item.OptionId == item.NormalizedCommand.OptionId &&
                TeacherBundleTrade.Matches(item.OptionId, item.NormalizedCommand.Parameters,
                    item.NormalizedCommand.StateHash, currentLedger, snapshot, read);
            result.Status = result.Ready ? "ready" : "blocked";
            result.BlockingReasons = result.Ready ? [] : ["dispatch_bundle_trade_changed"];
            return result;
        }
        // Only prepared cooking stamps the command goal. A stripped binding must not
        // fall through to ordinary cooking, even after the preparation is gone.
        var cooking = item.OptionId == PreparedInventoryConsumptionContract.Consumer;
        if (cooking && (currentLedger.PreparedInventoryConsumption is not null ||
                !string.IsNullOrWhiteSpace(item.NormalizedCommand.GoalId)) ||
            PreparedCookingConsumptionBinding.IsPresent(item.NormalizedCommand.Parameters))
        {
            result.Ready = item.Status == "pending" && item.NormalizedCommand.StateHash == currentStateHash &&
                PreparedCookingConsumptionBinding.IsBound(item, currentLedger);
            result.Status = result.Ready ? "ready" : "blocked";
            result.BlockingReasons = result.Ready ? Array.Empty<string>() : new[] { "dispatch_inventory_consumption_binding_drifted" };
            return result;
        }
        if (cooking)
        {
            var command = item.NormalizedCommand;
            result.BlockingReasons = item.Status != "pending" || command.OptionId != item.OptionId ||
                command.StateHash != currentStateHash || snapshot is null || snapshot.StateHash != currentStateHash
                ? ["dispatch_cooking_source_drifted"]
                : ActionQueueCompiler.ValidateCookRecipeWithSaleStock(
                    new SmallModelAction { OptionId = command.OptionId, Parameters = command.Parameters }, snapshot, currentLedger);
            result.Ready = result.BlockingReasons.Length == 0;
            result.Status = result.Ready ? "ready" : "blocked";
            return result;
        }
        if (item.OptionId is "executor.transfer_material" or "inventory.transfer_item")
            return EvaluateMaterialTransfer(item, currentLedger, currentStateHash, result);
        if (item.OptionId == "executor.plant_seed" &&
            item.NormalizedCommand.Parameters.Any(p => p.Name == LocalPlantingSupply.Marker))
        {
            result.Ready = item.Status == "pending" && item.NormalizedCommand.StateHash == currentStateHash &&
                !CropSeedPlantingBinding.IsPresent(item.NormalizedCommand.Parameters) &&
                item.NormalizedCommand.Parameters.Where(p => p.Name == LocalPlantingSupply.Marker).ToArray() is [var stamp] &&
                stamp.Value == LocalPlantingSupply.Stamp(currentLedger);
            result.Status = result.Ready ? "ready" : "blocked";
            result.BlockingReasons = result.Ready ? [] : ["dispatch_local_planting_source_drifted"];
            return result;
        }
        if (CropSeedPlantingBinding.IsPresent(item.NormalizedCommand.Parameters))
        {
            result.Ready = item.Status == "pending" && CropSeedPlantingBinding.IsBound(item, currentLedger, currentStateHash);
            result.Status = result.Ready ? "ready" : "blocked";
            result.BlockingReasons = result.Ready ? Array.Empty<string>() : new[] { "dispatch_crop_seed_planting_binding_drifted" };
            return result;
        }
        if (FarmInputSupply.Applies(item.OptionId))
        {
            var command = item.NormalizedCommand;
            var supply = snapshot is null ? null : FarmInputSupply.Create(snapshot, currentLedger);
            if (item.OptionId == "executor.plant_seed" && FarmInputSupply.IsAcquisitionSeed(command.Parameters))
                result.Ready = item.Status == "pending" && command.OptionId == item.OptionId &&
                    command.StateHash == currentStateHash && snapshot?.StateHash == currentStateHash &&
                    queue.Items is [var only] && only.QueueItemId == item.QueueItemId &&
                    supply?.MatchesAcquisitionSeed(command.Parameters, queue.GoalId) == true;
            else
                result.Ready = item.Status == "pending" && item.OptionId == command.OptionId &&
                    (snapshot is null
                        ? !currentLedger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active)
                        : snapshot.StateHash == currentStateHash && supply?.TrySpend(item.OptionId, command.Parameters) != false);
            result.Status = result.Ready ? "ready" : "blocked";
            result.BlockingReasons = result.Ready ? [] : [ReservedSlotConsumption.Conflict];
            return result;
        }
        var reservedLoad = item.OptionId == "executor.load_machine_input" &&
            currentLedger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active);
        if (!reservedLoad && !RequiresMaterialGuard(item.OptionId, Parameter(item, "machine_support_intent_id"),
                Parameter(item, "material_reservation_guard_status")) &&
            !IsStrategicMachineRemoval(item))
        {
            result.Ready = true;
            result.Status = payment || snapshot is not null && (RequiresObjectInteractionCheck(item.OptionId) ||
                item.OptionId == "executor.traverse_connector" &&
                RequiresEntryGiftCheck(item.OptionId, Parameter(item, "expected_target_location"))) ? "ready" : "not_applicable";
            return result;
        }

        var reasons = new List<string>();
        if (item.OptionId == "executor.place_machine" && snapshot is not null)
        {
            var command = item.NormalizedCommand;
            if (snapshot.StateHash != currentStateHash || command.OptionId != item.OptionId)
                reasons.Add("dispatch_machine_placement_drifted");
            else
                reasons.AddRange(ActionQueueCompiler.ValidatePlaceMachinePlan(
                    new SmallModelAction { OptionId = item.OptionId, Parameters = command.Parameters },
                    snapshot, currentLedger, atDispatch: true));
        }
        if (item.OptionId == "executor.donate_museum_item")
        {
            if (item.NormalizedCommand.Parameters.Where(row =>
                    row.Name.StartsWith("material_reservation_", StringComparison.Ordinal) ||
                    row.Name.StartsWith("commitment_ledger_", StringComparison.Ordinal) ||
                    row.Name.StartsWith("museum_output_custody_", StringComparison.Ordinal) ||
                    row.Name is "museum_donation_save_id" or "museum_donation_player_id" or
                        "inventory_slot_index" or "qualified_item_id" or "expected_stack_before")
                .GroupBy(row => row.Name, StringComparer.Ordinal).Any(group => group.Count() != 1))
                reasons.Add("dispatch_museum_parameters_not_unique");
            if (currentStateHash != item.NormalizedCommand.StateHash)
                reasons.Add("dispatch_museum_donation_state_hash_drifted");
            if (Parameter(item, "museum_donation_save_id") != currentLedger.SaveId ||
                Parameter(item, "museum_donation_player_id") != currentLedger.PlayerId)
                reasons.Add("dispatch_museum_donation_actor_identity_drifted");
            var custodyId = Parameter(item, "museum_output_custody_reservation_id");
            var authorizedQuantity = 0;
            if (!string.IsNullOrWhiteSpace(custodyId))
            {
                var custody = currentLedger.MaterialReservations.SingleOrDefault(row => row.ReservationId == custodyId);
                if (custody is null || string.IsNullOrWhiteSpace(item.NormalizedCommand.GoalId) ||
                    !MaterialOutputCustodyContract.IsAuthorized(custody, currentLedger,
                        MaterialOutputCustodyContract.MuseumConsumer, item.NormalizedCommand.GoalId) ||
                    IntParameter(item, "museum_output_custody_reservation_revision") != custody.Revision ||
                    IntParameter(item, "inventory_slot_index") != custody.SlotIndex ||
                    Parameter(item, "qualified_item_id") != custody.QualifiedItemId ||
                    custody.NodeId != "player:" + currentLedger.PlayerId)
                    reasons.Add("dispatch_museum_output_custody_binding_drifted");
                else authorizedQuantity = custody.Quantity;
            }
            var slot = IntParameter(item, "inventory_slot_index");
            var stack = IntParameter(item, "expected_stack_before");
            var qualified = Parameter(item, "qualified_item_id");
            var reserved = currentLedger.MaterialReservations.Where(row => row.Status == StrategyCommitmentStatuses.Active &&
                row.NodeId == "player:" + currentLedger.PlayerId && row.SlotIndex == slot && row.QualifiedItemId == qualified)
                .Sum(row => (long)row.Quantity);
            if (!slot.HasValue || slot < 0 || !stack.HasValue || string.IsNullOrWhiteSpace(qualified) ||
                (long)stack.GetValueOrDefault() - reserved + authorizedQuantity < 1 ||
                string.IsNullOrWhiteSpace(custodyId) && !string.IsNullOrWhiteSpace(item.NormalizedCommand.GoalId))
                reasons.Add("dispatch_museum_reserved_quantity_or_custody_binding_invalid");
        }
        if (!string.Equals(item.Status, "pending", StringComparison.Ordinal))
        {
            reasons.Add("dispatch_queue_item_not_pending");
        }

        if (IsStrategicMachineRemoval(item))
        {
            var intentId = Parameter(item, "relocation_intent_id");
            var intent = currentLedger.MachineRelocationIntents
                .FirstOrDefault(row =>
                    string.Equals(
                        row.Status,
                        StrategyCommitmentStatuses.Active,
                        StringComparison.Ordinal) &&
                    string.Equals(
                        row.IntentId,
                        intentId,
                        StringComparison.Ordinal));
            if (intent is null)
            {
                reasons.Add(
                    "dispatch_machine_relocation_intent_not_active");
            }
            result.BlockingReasons =
                reasons.Distinct(StringComparer.Ordinal).ToArray();
            result.Ready = result.BlockingReasons.Length == 0;
            result.Status = result.Ready ? "ready" : "blocked";
            return result;
        }

        var supportIntentId = Parameter(
            item,
            "machine_support_intent_id");
        if (!string.IsNullOrWhiteSpace(supportIntentId))
        {
            var supportIntent =
                currentLedger.MachineSupportIntents.FirstOrDefault(row =>
                    string.Equals(
                        row.IntentId,
                        supportIntentId,
                        StringComparison.Ordinal) &&
                    string.Equals(
                        row.Status,
                        StrategyCommitmentStatuses.Active,
                        StringComparison.Ordinal));
            if (supportIntent is null ||
                IntParameter(
                    item,
                    "machine_support_intent_revision") !=
                    supportIntent.Revision ||
                !string.Equals(
                    Parameter(
                        item,
                        "machine_support_intent_stage"),
                    supportIntent.Stage,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    Parameter(
                        item,
                        "machine_support_intent_source_state_hash"),
                    supportIntent.SourceStateHash,
                    StringComparison.Ordinal))
            {
                reasons.Add(
                    "dispatch_machine_support_intent_drifted");
            }
        }

        var guardStatus = Parameter(item, "material_reservation_guard_status");
        if (!string.Equals(guardStatus, "ready", StringComparison.Ordinal) &&
            !string.Equals(
                guardStatus,
                "ready_no_active_material_reservations",
                StringComparison.Ordinal))
        {
            reasons.Add("dispatch_material_reservation_guard_not_ready");
        }

        var requiredMaterialLedgerId = Parameter(item, "material_reservation_ledger_id");
        var requiredCommitmentLedgerId = Parameter(item, "commitment_ledger_id");
        var requiredMaterialRevision = IntParameter(
            item,
            "material_reservation_ledger_revision");
        var requiredCommitmentRevision = IntParameter(item, "commitment_ledger_revision");
        result.RequiredLedgerId = requiredMaterialLedgerId;
        result.RequiredLedgerRevision = requiredMaterialRevision;
        if (string.IsNullOrWhiteSpace(requiredMaterialLedgerId) ||
            string.IsNullOrWhiteSpace(requiredCommitmentLedgerId) ||
            !requiredMaterialRevision.HasValue ||
            !requiredCommitmentRevision.HasValue)
        {
            reasons.Add("dispatch_strategy_ledger_binding_incomplete");
        }
        if (!string.Equals(
                requiredMaterialLedgerId,
                requiredCommitmentLedgerId,
                StringComparison.Ordinal) ||
            requiredMaterialRevision != requiredCommitmentRevision)
        {
            reasons.Add("dispatch_strategy_ledger_bindings_disagree");
        }
        if (!string.Equals(
                requiredMaterialLedgerId,
                currentLedger.LedgerId,
                StringComparison.Ordinal))
        {
            reasons.Add("dispatch_strategy_ledger_id_drifted");
        }
        if (requiredMaterialRevision != currentLedger.Revision)
        {
            reasons.Add("dispatch_strategy_ledger_revision_drifted");
        }

        var reservationIds = StringArrayParameter(
            item,
            "material_reservation_ids_json",
            reasons);
        if (reservationIds is not null)
        {
            var activeIds = currentLedger.MaterialReservations
                .Where(row => string.Equals(
                    row.Status,
                    StrategyCommitmentStatuses.Active,
                    StringComparison.Ordinal))
                .Select(row => row.ReservationId)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var reservationId in reservationIds)
            {
                if (!activeIds.Contains(reservationId))
                {
                    reasons.Add(
                        "dispatch_material_reservation_not_active:" + reservationId);
                }
            }
        }

        if (reservedLoad && reasons.Count == 0)
        {
            var command = item.NormalizedCommand;
            if (snapshot is null || snapshot.StateHash != currentStateHash ||
                item.Status != "pending" || command.OptionId != item.OptionId)
                reasons.Add("dispatch_machine_input_state_unavailable");
            else
            {
                MachineInputClaim? claim = null;
                if (Parameter(item, "acquisition_support_transition_kind") == "machine_input_load")
                {
                    if (command.StateHash == currentStateHash &&
                        queue.Items.Where(i => i.OptionId == item.OptionId).ToArray() is [var only] &&
                        only.QueueItemId == item.QueueItemId)
                        claim = MachineInputClaim.MatchSupportingInput(snapshot, currentLedger, command.Parameters, queue.GoalId, seed: false);
                    if (claim is null) reasons.Add("dispatch_machine_input_claim_invalid");
                }
                var compiler = new ActionQueueCompiler { AcquisitionMachineInput = claim };
                reasons.AddRange(compiler.ValidateLoadMachineInputPlan(
                    new SmallModelAction { OptionId = command.OptionId, Parameters = command.Parameters },
                    snapshot, currentLedger, new ActionQueueCompiler.MachineLoadBudget()));
            }
        }

        result.BlockingReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
        result.Ready = result.BlockingReasons.Length == 0;
        result.Status = result.Ready ? "ready" : "blocked";
        return result;
    }

    // A preceding approach can advance the clock. Re-read this physical slot, not
    // the queue's original hash or a reservation's creation frame.
    private static bool SocialItemStillAvailable(ActionQueueItem item, SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger)
    {
        var prefix = item.OptionId == "executor.traverse_connector" ? "continuation." : "";
        if (IntParameter(item, prefix + "slot_index") is not int slot || slot < 0 ||
            SnapshotValueReader.ReadStateFieldValue(snapshot, "player", "inventory") is not { ValueKind: JsonValueKind.Array } bag ||
            bag.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object &&
                SnapshotValueReader.ReadNullableInt(row, "slot_index") == slot).ToArray() is not [var source])
            return false;
        var id = Parameter(item, prefix + "qualified_item_id");
        return !string.IsNullOrEmpty(id) && SnapshotValueReader.ReadString(source, "qualified_item_id") == id &&
            SnapshotValueReader.ReadNullableInt(source, "stack") is int count && count > 0 &&
            DonationMaterialSupply.Allows(snapshot, ledger, slot, id, count, 1, SnapshotValueReader.ReadNullableInt(source, "quality"));
    }

    private static string Parameter(ActionQueueItem item, string name) =>
        item.NormalizedCommand.Parameters.FirstOrDefault(row =>
            string.Equals(row.Name, name, StringComparison.Ordinal))?.Value ?? string.Empty;

    private static int? IntParameter(ActionQueueItem item, string name) =>
        int.TryParse(Parameter(item, name), out var value) ? value : null;

    private static bool IsStrategicMachineRemoval(
        ActionQueueItem item) =>
        string.Equals(
            item.OptionId,
            "executor.remove_machine",
            StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(
            Parameter(item, "relocation_target_location_id"));

    private static string[]? StringArrayParameter(
        ActionQueueItem item,
        string name,
        ICollection<string> reasons)
    {
        var value = Parameter(item, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            reasons.Add("dispatch_material_reservation_ids_missing");
            return null;
        }
        try
        {
            var ids = JsonSerializer.Deserialize<string[]>(value);
            if (ids is null ||
                ids.Any(string.IsNullOrWhiteSpace) ||
                ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            {
                reasons.Add("dispatch_material_reservation_ids_invalid");
                return null;
            }
            return ids;
        }
        catch (JsonException)
        {
            reasons.Add("dispatch_material_reservation_ids_invalid");
            return null;
        }
    }
}
