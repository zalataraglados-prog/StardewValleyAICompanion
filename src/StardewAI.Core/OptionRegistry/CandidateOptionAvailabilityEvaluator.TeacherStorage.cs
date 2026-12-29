using System;
using System.Linq;
using System.Text.Json;
using StardewAI.SharedNative;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    internal const string TeacherStorage = "grandpa_storage_support";

    // Native placement can succeed without creating a usable inventory. Predict only
    // the unowned chest case shared by the bridge and material transfer. Never grant access.
    private static bool CanUsePlacedStorage(SnapshotEnvelope snapshot, JsonElement row, string currentLocation)
    {
        if (StorageRole(row) != "ordinary_material" ||
            CurrentStoragePlacementLocation(row, currentLocation) is not { } location ||
            ReadBool(location, "location_is_current") != true ||
            ReadString(location, "location_runtime_type") != "StardewValley.Farm" ||
            ReadString(row, "native_storage_branch") != "native_object_placement_normal_chest" ||
            ReadString(row, "placed_runtime_type") != "StardewValley.Objects.Chest" ||
            ReadString(row, "special_chest_type") != "None" ||
            !row.TryGetProperty("global_inventory_id", out var global) ||
            global.ValueKind != JsonValueKind.String || global.GetString() != "" ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "multiplayer_runtime")) ||
            ReadStateFieldValue(snapshot, "player", "multiplayer_runtime") is not { ValueKind: JsonValueKind.Object } runtime ||
            !long.TryParse(ReadString(runtime, "local_player_id"), out var actor) ||
            !runtime.TryGetProperty("farmers", out var farmers) || farmers.ValueKind != JsonValueKind.Array ||
            farmers.GetArrayLength() != 1 || farmers[0].ValueKind != JsonValueKind.Object ||
            !long.TryParse(ReadString(farmers[0], "player_id"), out var farmer))
            return false;

        var standalone = ReadNullableBool(runtime, "context_is_main_player") == true &&
            ReadNullableBool(runtime, "context_is_multiplayer") == false &&
            ReadNullableBool(runtime, "game_is_server") == false &&
            ReadNullableBool(runtime, "original_server_active") == false;
        return OrdinaryChestAccess.CanUseUnownedWoodenFarmChest(0, actor, ReadString(row, "qualified_item_id"),
            standalone, true, new[] { farmer });
    }

    private void AddTeacherStorageSupport(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        OptionAvailabilityEnvelope availability, StorageExpansionDemandResult demand)
    {
        // The calibration parent also owns relocation and machine work. Do not
        // enroll that whole option in autonomous planning or policy training.
        if (string.IsNullOrWhiteSpace(ledger.LedgerId) || ActiveMenuOpenForCandidate(snapshot)) return;
        if (TryOfferStorageDeposit(snapshot, ledger, availability)) return;
        if (demand.Status != "available") return;
        if (demand.PlacementRequired)
        {
            // Carrying a spare chest by itself isn't evidence of a shortage.
            if (!StorageExpansionDemandProjection.EvaluateExistingCapacity(snapshot).AcquisitionRequired) return;
        }
        else if (!demand.AcquisitionRequired) return;

        var rows = demand.PlacementRequired
            ? StoragePlacementCandidates(snapshot, ledger, localOrdinaryOnly: true)
            : StorageCraftingCandidates(snapshot, ledger, demand);
        if (rows.Length == 0) return;
        foreach (var row in rows)
            row.Parameters = row.Parameters.Append(Parameter(TeacherStorage, demand.DemandClass)).ToArray();
        var support = EvaluateOne(snapshot, new OptionAvailabilityCandidate { OptionId = "farm.process_machines" },
            ledger, rows);
        if (support.EventCandidates.Length > 0)
            availability.Options = availability.Options.Append(support).ToArray();
    }
}
