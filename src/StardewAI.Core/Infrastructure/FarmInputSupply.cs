using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// One view per snapshot and ledger. Keep the observed stack separate from the amount
// an ordinary maintenance plan can spend. Owned planting is settled by its own binding.
internal sealed class FarmInputSupply
{
    internal const string Limit = "farm_input_free_units";
    private readonly SnapshotEnvelope snapshot;
    private readonly StrategyCommitmentLedger ledger;
    private readonly Dictionary<(int? Slot, string Item), (int Slot, int? Free)> sources = new();
    private readonly Dictionary<int, int> spent = new();

    private FarmInputSupply(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger) =>
        (this.snapshot, this.ledger) = (snapshot, ledger);

    internal static bool Applies(string option) => option is "executor.plant_seed" or "executor.apply_fertilizer";

    internal static FarmInputSupply? Create(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger) =>
        ledger is not null && ledger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == "player:" + ledger.PlayerId) ? new(snapshot, ledger) : null;

    internal EventCandidate Check(EventCandidate candidate)
    {
        if (!candidate.Available) return candidate;
        var (slot, free) = Source(candidate.SlotIndex, candidate.QualifiedItemId);
        if (!free.HasValue) return candidate;
        if (free <= 0)
        {
            candidate.Available = false;
            candidate.BlockReasons = [ReservedSlotConsumption.Conflict];
            return candidate;
        }
        candidate.SlotIndex ??= slot;
        candidate.Parameters = candidate.Parameters.Append(new SmallModelActionParameter
            { Name = Limit, Value = free.Value.ToString(CultureInfo.InvariantCulture) }).ToArray();
        return candidate;
    }

    internal static bool IsAcquisitionSeed(SmallModelActionParameter[] parameters) =>
        ReadParameter(parameters, "acquisition_support_transition_kind") == "crop_planting";

    // The supporting transition spends one unit of its own committed claim.
    // Revalidate the same consumption at dispatch, not a reservation with a similar goal.
    internal bool MatchesAcquisitionSeed(SmallModelActionParameter[] parameters, string goal,
        MaterialReservation? verified = null)
    {
        string? Read(string key) => ReadParameter(parameters, key);
        if (!IsAcquisitionSeed(parameters) || parameters.Where(p =>
                p.Name.StartsWith("acquisition_", StringComparison.Ordinal) ||
                p.Name is "seed_id" or "qualified_item_id" or "slot_index" or "inventory_slot_index")
                .GroupBy(p => p.Name).Any(g => g.Count() > 1) ||
            Read("acquisition_route_option_role") != "supporting_transition" ||
            Read("acquisition_support_input_required_quantity") != "1" ||
            Read("acquisition_support_request_sha256") is not { Length: 64 } ||
            Read("acquisition_support_commit_receipt_sha256") is not { Length: 64 } ||
            ReadIntParameter(parameters, "acquisition_reservation_ledger_revision") != ledger.Revision ||
            Read("acquisition_route_occurrence_id") is not { Length: > 0 } route ||
            Read("acquisition_support_material_consumptions_json") is not { } json ||
            ledger.PlayerId != StrategyCommitmentLedgerSupport.PlayerId(snapshot) ||
            ledger.SaveId != StrategyCommitmentLedgerSupport.SaveId(snapshot))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array ||
                doc.RootElement.EnumerateArray().ToArray() is not [var input] ||
                input.ValueKind != JsonValueKind.Object || ReadString(input, "input_role") != "primary_input" ||
                ReadNullableInt(input, "consumed_quantity") != 1 ||
                ledger.MaterialReservations.Where(r => r.ReservationId == ReadString(input, "reservation_id"))
                    .ToArray() is not [var row] ||
                verified is not null && row != verified ||
                row.Status != StrategyCommitmentStatuses.Active || row.SourceStateHash != snapshot.StateHash ||
                row.SourceDecisionId != "target-date-acquisition-route:" + route || row.GoalId != goal ||
                row.NodeId != "player:" + ledger.PlayerId || row.Quantity < 1 ||
                row.OwnerPlayerId.ToString(CultureInfo.InvariantCulture) != ledger.PlayerId ||
                ReadString(input, "node_id") != row.NodeId || ReadNullableInt(input, "slot_index") != row.SlotIndex ||
                ReadString(input, "qualified_item_id") != row.QualifiedItemId ||
                ReadIntParameter(parameters, "acquisition_support_input_slot_index") != row.SlotIndex ||
                ReadIntParameter(parameters, "inventory_slot_index") != row.SlotIndex ||
                ReadIntParameter(parameters, "slot_index") != row.SlotIndex ||
                Read("acquisition_support_input_qualified_item_id") != row.QualifiedItemId ||
                Read("qualified_item_id") != row.QualifiedItemId || "(O)" + Read("seed_id") != row.QualifiedItemId)
                return false;

            return new MachineInputMaterialReservationGuard().Evaluate(snapshot, ledger,
                row.SlotIndex, row.QualifiedItemId, 1, new MachineInputClaim(row, 1)).Ready;
        }
        catch (JsonException) { return false; }
    }

    internal bool TrySpend(string option, SmallModelActionParameter[] parameters)
    {
        if (!Applies(option)) return true;
        var seed = option == "executor.plant_seed";
        var slot = seed ? ReadIntParameter(parameters, "inventory_slot_index") : null;
        slot ??= ReadIntParameter(parameters, "slot_index");
        var item = ReadParameter(parameters, "qualified_item_id") ?? "";
        if (seed)
        {
            var id = ReadParameter(parameters, "seed_id");
            if (string.IsNullOrWhiteSpace(id)) id = ReadParameter(parameters, "shop_item_id");
            if (string.IsNullOrWhiteSpace(id)) return false;
            item = id.StartsWith("(O)", StringComparison.OrdinalIgnoreCase) ? "(O)" + id[3..] : "(O)" + id;
        }
        else if (slot is null) return false;

        var (index, free) = Source(slot, item);
        if (!free.HasValue) return true;
        spent.TryGetValue(index, out var used);
        if (used >= free.Value) return false;
        spent[index] = used + 1;
        return true;
    }

    private (int Slot, int? Free) Source(int? slot, string item)
    {
        if (!sources.TryGetValue((slot, item), out var source))
            sources[(slot, item)] = source = ReadSource(slot, item);
        return source;
    }

    private (int Slot, int? Free) ReadSource(int? slot, string item)
    {
        // Legacy unslotted planting consumes the first matching packet in native
        // inventory order. It cannot skip a held stack or spend an aggregate count.
        var legacy = !slot.HasValue;
        if (legacy && !ledger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == "player:" + ledger.PlayerId && r.QualifiedItemId == item))
            return (-1, null);
        var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
        if (inventory is not { ValueKind: JsonValueKind.Array }) return (-1, 0);
        var rows = inventory.Value.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object);
        if (legacy)
            slot = rows.Where(row => ReadString(row, "qualified_item_id") == item &&
                    ReadString(row, "item_id") == item[3..] && ReadNullableInt(row, "stack") > 0)
                .Select(row => ReadNullableInt(row, "slot_index")).Min();
        if (slot is not >= 0 || rows.Where(row => ReadNullableInt(row, "slot_index") == slot).ToArray() is not [var selected] ||
            ReadString(selected, "qualified_item_id") != item || ReadNullableInt(selected, "stack") is not > 0)
            return (-1, 0);

        var count = ReadNullableInt(selected, "stack");
        var free = DonationMaterialSupply.Available(snapshot, ledger, slot, item, count, ReadNullableInt(selected, "quality"));
        return (slot.Value, legacy ? free ?? count : free);
    }
}
