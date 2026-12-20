using System;
using System.Linq;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    internal const string TeacherStorage = "grandpa_storage_support";

    private void AddTeacherStorageSupport(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        OptionAvailabilityEnvelope availability)
    {
        // The calibration parent also owns relocation and machine work. Do not
        // enroll that whole option in autonomous planning or policy training.
        if (string.IsNullOrWhiteSpace(ledger.LedgerId) || ActiveMenuOpenForCandidate(snapshot)) return;
        if (TryOfferStorageDeposit(snapshot, ledger, availability)) return;
        var demand = StorageExpansionDemandProjection.Evaluate(snapshot);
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
