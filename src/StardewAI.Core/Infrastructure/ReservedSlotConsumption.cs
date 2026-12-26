using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

// Only terminals with an exact one-unit input. Routes and collecting a pot don't consume it.
internal static class ReservedSlotConsumption
{
    internal const string Conflict = "inventory_input_reserved_or_drifted";

    private static bool IsMiningInput(string? option) => option is
        "executor.consume_food" or "executor.place_bomb" or "executor.place_staircase";

    internal static bool IsPlacement(string option) => option is
        "executor.place_cookout_kit" or "executor.place_tent" or "executor.place_fence" or
        "executor.place_flooring" or "executor.place_furniture" or "executor.place_sign" or "executor.plant_grass";

    private static bool IsTotem(string? option) => option is
        "executor.use_rain_totem" or "executor.use_treasure_totem" or "executor.use_warp_totem";

    internal static bool Applies(string option, string? execution = null) =>
        IsPlacement(option) || IsTotem(option) || IsTotem(execution) ||
        IsMiningInput(option) || IsMiningInput(execution) || option is "executor.place_crab_pot" or
        "executor.load_crab_pot_bait" or "executor.crack_geode" or "processing.crack_geode";

    internal static bool AllowsUnit(SnapshotEnvelope? snapshot, StrategyCommitmentLedger? ledger,
        int? slot, string? item, int? quotedStack = null)
    {
        if (ledger is null || !ledger.MaterialReservations.Any(r => r.Status == StrategyCommitmentStatuses.Active))
            return true;

        // The staircase count is inventory-wide. Only the selected physical stack can fund a click.
        var inventory = snapshot is null ? null : ReadStateFieldValue(snapshot, "player", "inventory");
        int? stack = null, quality = null;
        if (inventory is { ValueKind: JsonValueKind.Array })
        {
            foreach (var row in inventory.Value.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || ReadNullableInt(row, "slot_index") != slot) continue;
                var count = ReadNullableInt(row, "stack");
                if (ReadString(row, "qualified_item_id") == item && (quotedStack is null || quotedStack == count))
                {
                    stack = count;
                    quality = ReadNullableInt(row, "quality");
                }
                break;
            }
        }
        return DonationMaterialSupply.Allows(snapshot, ledger, slot, item, stack, 1, quality);
    }

    internal static bool AllowsPotInput(SnapshotEnvelope s, StrategyCommitmentLedger? ledger, JsonElement row) =>
        DonationMaterialSupply.Allows(s, ledger, ReadNullableInt(row, "inventory_slot_index"),
            ReadString(row, "qualified_item_id"), ReadNullableInt(row, "stack"), 1, ReadNullableInt(row, "quality"));

    internal static bool Allows(SnapshotEnvelope? s, StrategyCommitmentLedger? ledger,
        string option, SmallModelActionParameter[] parameters)
    {
        var execution = ReadParameter(parameters, "execution_option_id");
        if (!Applies(option, execution)) return true;
        if (IsPlacement(option) || IsTotem(option) || IsTotem(execution))
            return AllowsUnit(s, ledger, ReadIntParameter(parameters, "inventory_slot_index"),
                ReadParameter(parameters, "qualified_item_id"), ReadIntParameter(parameters, "inventory_stack_before"));
        if (IsMiningInput(option) || IsMiningInput(execution))
        {
            var bomb = (IsMiningInput(execution) ? execution : option) == "executor.place_bomb";
            return AllowsUnit(s, ledger, ReadIntParameter(parameters, bomb ? "bomb_slot_index" : "slot_index"),
                ReadParameter(parameters, bomb ? "bomb_qualified_item_id" : "qualified_item_id"));
        }
        if (option is "executor.crack_geode" or "processing.crack_geode")
            return DonationMaterialSupply.Allows(s, ledger, ReadIntParameter(parameters, "geode_slot_index"),
                ReadParameter(parameters, "geode_qualified_item_id"), ReadIntParameter(parameters, "geode_stack_before"),
                1, ReadIntParameter(parameters, "geode_input_quality"));

        var bait = option == "executor.load_crab_pot_bait";
        return DonationMaterialSupply.Allows(s, ledger, ReadIntParameter(parameters, "inventory_slot_index"),
            ReadParameter(parameters, "qualified_item_id"),
            ReadIntParameter(parameters, bait ? "expected_stack_before" : "inventory_stack_before"),
            1, bait ? ReadIntParameter(parameters, "bait_quality") : null);
    }
}
