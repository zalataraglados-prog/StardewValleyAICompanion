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

    internal static bool Applies(string option) => option is "executor.place_crab_pot" or
        "executor.load_crab_pot_bait" or "executor.crack_geode" or "processing.crack_geode";

    internal static bool AllowsPotInput(SnapshotEnvelope s, StrategyCommitmentLedger? ledger, JsonElement row) =>
        DonationMaterialSupply.Allows(s, ledger, ReadNullableInt(row, "inventory_slot_index"),
            ReadString(row, "qualified_item_id"), ReadNullableInt(row, "stack"), 1, ReadNullableInt(row, "quality"));

    internal static bool Allows(SnapshotEnvelope? s, StrategyCommitmentLedger? ledger,
        string option, SmallModelActionParameter[] parameters)
    {
        if (!Applies(option)) return true;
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
