using System;
using System.Globalization;
using StardewAI.Contracts.Execution;
using StardewAI.Core.Strategy;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal sealed record MachineInputClaim(MaterialReservation Reservation, int Quantity)
{
    // Validate the committed supporting transition against the original queue's
    // owner. Neither a goal name nor the command's quoted availability grants rights.
    internal static MachineInputClaim? MatchSupportingInput(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        SmallModelActionParameter[] parameters, string goal, bool seed)
    {
        string? Read(string key) => ReadParameter(parameters, key);
        if (Read("acquisition_support_transition_kind") != (seed ? "crop_planting" : "machine_input_load") ||
            string.IsNullOrWhiteSpace(goal) || parameters.Where(p =>
                p.Name.StartsWith("acquisition_", StringComparison.Ordinal) ||
                p.Name is "seed_id" or "qualified_item_id" or "slot_index" or "inventory_slot_index" or
                    "machine_input_required_count" or "input_slot_index")
                .GroupBy(p => p.Name).Any(g => g.Count() > 1) ||
            Read("acquisition_route_option_role") != "supporting_transition" ||
            ReadIntParameter(parameters, "acquisition_support_input_required_quantity") is not int units || units <= 0 ||
            (seed ? Read("acquisition_support_input_required_quantity") != "1" :
                ReadIntParameter(parameters, "machine_input_required_count") != units) ||
            Read("acquisition_support_request_sha256") is not { Length: 64 } ||
            Read("acquisition_support_commit_receipt_sha256") is not { Length: 64 } ||
            ReadIntParameter(parameters, "acquisition_reservation_ledger_revision") != ledger.Revision ||
            Read("acquisition_route_occurrence_id") is not { Length: > 0 } route ||
            Read("acquisition_support_material_consumptions_json") is not { } json ||
            ledger.PlayerId != StrategyCommitmentLedgerSupport.PlayerId(snapshot) ||
            ledger.SaveId != StrategyCommitmentLedgerSupport.SaveId(snapshot))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array ||
                doc.RootElement.EnumerateArray().ToArray() is not [var input] ||
                input.ValueKind != JsonValueKind.Object || ReadString(input, "input_role") != "primary_input" ||
                ReadNullableInt(input, "consumed_quantity") != units ||
                ledger.MaterialReservations.Where(r => r.ReservationId == ReadString(input, "reservation_id"))
                    .ToArray() is not [var row] ||
                row.Status != StrategyCommitmentStatuses.Active || row.SourceStateHash != snapshot.StateHash ||
                row.SourceDecisionId != "target-date-acquisition-route:" + route || row.GoalId != goal ||
                row.NodeId != "player:" + ledger.PlayerId || row.Quantity < units ||
                row.OwnerPlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId ||
                ReadString(input, "node_id") != row.NodeId || ReadNullableInt(input, "slot_index") != row.SlotIndex ||
                ReadString(input, "qualified_item_id") != row.QualifiedItemId ||
                ReadIntParameter(parameters, "acquisition_support_input_slot_index") != row.SlotIndex ||
                Read("acquisition_support_input_qualified_item_id") != row.QualifiedItemId ||
                Read("qualified_item_id") != row.QualifiedItemId)
                return null;
            if (seed ? ReadIntParameter(parameters, "inventory_slot_index") != row.SlotIndex ||
                ReadIntParameter(parameters, "slot_index") != row.SlotIndex || "(O)" + Read("seed_id") != row.QualifiedItemId :
                ReadIntParameter(parameters, "input_slot_index") != row.SlotIndex)
                return null;
            return new MachineInputClaim(row, units);
        }
        catch (JsonException) { return null; }
    }
}

internal sealed class MachineInputMaterialReservationGuard
{
    private readonly MaterialSupplyProjection projection = new();

    internal MachineInputMaterialReservationGuardResult Evaluate(
        SnapshotEnvelope snapshot,
        StrategyCommitmentLedger ledger,
        int slotIndex,
        string qualifiedItemId,
        int requiredQuantity,
        MachineInputClaim? claim = null)
    {
        var activeReservations = ledger.MaterialReservations
            .Where(row => string.Equals(
                row.Status,
                StrategyCommitmentStatuses.Active,
                StringComparison.Ordinal))
            .ToArray();
        if (claim is not null &&
            (!activeReservations.Contains(claim.Reservation) || claim.Quantity != requiredQuantity ||
             claim.Reservation.Quantity < requiredQuantity || claim.Reservation.NodeId != "player:" + ledger.PlayerId ||
             claim.Reservation.SlotIndex != slotIndex || claim.Reservation.QualifiedItemId != qualifiedItemId))
            return Blocked(ledger, "machine_input_authorized_claim_drifted");
        if (activeReservations.Length == 0)
        {
            return Ready(
                ledger,
                "ready_no_active_material_reservations",
                Array.Empty<string>());
        }

        if (!TryReadGraph(snapshot, out var graph))
        {
            return Blocked(
                ledger,
                "machine_input_material_inventory_graph_unavailable");
        }

        var playerNodeId = "player:" + graph!.PlayerId;
        var supply = projection.Project(graph, activeReservations);
        if (!string.Equals(supply.Status, "available", StringComparison.Ordinal))
        {
            return Blocked(ledger, supply.BlockingReasons);
        }

        var slot = supply.Slots.SingleOrDefault(row =>
            string.Equals(row.NodeId, playerNodeId, StringComparison.Ordinal) &&
            row.SlotIndex == slotIndex &&
            string.Equals(
                row.QualifiedItemId,
                qualifiedItemId,
                StringComparison.Ordinal));
        var reservationIds = activeReservations
            .Where(row =>
                string.Equals(row.NodeId, playerNodeId, StringComparison.Ordinal) &&
                row.SlotIndex == slotIndex &&
                string.Equals(
                    row.QualifiedItemId,
                    qualifiedItemId,
                    StringComparison.Ordinal))
            .Select(row => row.ReservationId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        if (requiredQuantity <= 0 ||
            slot is null ||
            (long)slot.AvailableQuantity + (claim?.Quantity ?? 0) < requiredQuantity)
        {
            return Blocked(
                ledger,
                new[] { "machine_input_reserved_for_other_goal" },
                reservationIds);
        }

        return Ready(ledger, "ready", reservationIds, slot.AvailableQuantity + (claim?.Quantity ?? 0));
    }

    private static bool TryReadGraph(
        SnapshotEnvelope snapshot,
        out MaterialInventoryGraph? graph)
    {
        graph = null;
        if (!ReadableStatus(ReadStateFieldStatus(
                snapshot,
                "farm",
                "material_inventory_graph")))
        {
            return false;
        }

        var value = ReadStateFieldValue(
            snapshot,
            "farm",
            "material_inventory_graph");
        if (!value.HasValue || value.Value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        try
        {
            graph = JsonSerializer.Deserialize<MaterialInventoryGraph>(
                value.Value.GetRawText());
            return graph is not null &&
                string.Equals(
                    graph.SchemaVersion,
                    "material_inventory_graph.v1",
                    StringComparison.Ordinal) &&
                string.Equals(graph.Status, "available", StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static MachineInputMaterialReservationGuardResult Ready(
        StrategyCommitmentLedger ledger,
        string status,
        string[] reservationIds, int? available = null) => new()
        {
            AvailableQuantity = available,
            Ready = true,
            Status = status,
            LedgerId = ledger.LedgerId,
            LedgerRevision = ledger.Revision,
            ReservationIds = reservationIds
        };

    private static MachineInputMaterialReservationGuardResult Blocked(
        StrategyCommitmentLedger ledger,
        params string[] reasons) =>
        Blocked(ledger, reasons, Array.Empty<string>());

    private static MachineInputMaterialReservationGuardResult Blocked(
        StrategyCommitmentLedger ledger,
        string[] reasons,
        string[] reservationIds) => new()
        {
            Status = "blocked",
            LedgerId = ledger.LedgerId,
            LedgerRevision = ledger.Revision,
            ReservationIds = reservationIds,
            BlockingReasons = reasons
                .Distinct(StringComparer.Ordinal)
                .ToArray()
        };
}

internal sealed class MachineInputMaterialReservationGuardResult
{
    internal bool Ready { get; init; }
    internal int? AvailableQuantity { get; init; }

    internal string Status { get; init; } = string.Empty;

    internal string LedgerId { get; init; } = string.Empty;

    internal int LedgerRevision { get; init; }

    internal string[] ReservationIds { get; init; } = Array.Empty<string>();

    internal string[] BlockingReasons { get; init; } = Array.Empty<string>();
}
