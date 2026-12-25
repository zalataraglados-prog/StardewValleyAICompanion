using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Strategy;

public sealed class MachineSupportIntentLedgerService
{
    private const string EarnMoneyGoal =
        "goal.economy.earn_money";
    private const string CapacityDemand =
        "production_capacity_requirement";
    private const string SupportKind =
        "machine_capacity_current_backlog";
    private const string TaskCapacityDemand =
        "priority_task_requirement";
    private const string TaskSupportKind =
        "machine_capacity_active_collection_task";
    private const string AcquisitionCapacityDemand =
        "acquisition_route_requirement";
    private const string AcquisitionSupportKind =
        "machine_capacity_acquisition_route";

    public StrategyCommitmentMutationResult Upsert(
        StrategyCommitmentLedger? current,
        SnapshotEnvelope snapshot,
        MachineSupportIntentUpsertRequest request,
        string updatedAt)
    {
        var errors = StrategyCommitmentLedgerSupport.ValidateCommon(
            current,
            snapshot,
            request.StateHash,
            request.ExpectedLedgerRevision);
        if (string.IsNullOrWhiteSpace(request.IntentId))
        {
            errors.Add("machine_support_intent_id_required");
        }
        if (string.IsNullOrWhiteSpace(request.SourceDecisionId))
        {
            errors.Add("machine_support_source_decision_id_required");
        }
        if (string.IsNullOrWhiteSpace(request.QualifiedItemId))
        {
            errors.Add("machine_support_machine_identity_required");
        }

        var existing = current?.MachineSupportIntents
            .FirstOrDefault(row => string.Equals(
                row.IntentId,
                request.IntentId,
                StringComparison.Ordinal));
        if (string.Equals(
                request.Stage,
                MachineSupportIntentStages.CraftSelected,
                StringComparison.Ordinal))
        {
            ValidateCraftSelection(request, existing, errors);
        }
        else if (string.Equals(
                     request.Stage,
                     MachineSupportIntentStages.PlacementBound,
                     StringComparison.Ordinal))
        {
            ValidatePlacementBinding(
                snapshot,
                request,
                existing,
                errors);
        }
        else
        {
            errors.Add("machine_support_stage_unsupported");
        }

        if (errors.Count > 0)
        {
            return Rejected(current, errors);
        }

        var ledger = StrategyCommitmentLedgerSupport.CloneOrCreate(
            current,
            snapshot,
            updatedAt);
        existing = ledger.MachineSupportIntents.FirstOrDefault(row =>
            string.Equals(
                row.IntentId,
                request.IntentId,
                StringComparison.Ordinal));
        var next = string.Equals(
                request.Stage,
                MachineSupportIntentStages.CraftSelected,
                StringComparison.Ordinal)
            ? FromCraftRequest(request, snapshot, existing)
            : FromPlacementRequest(
                request,
                snapshot,
                existing);
        if (next.Stage == MachineSupportIntentStages.CraftSelected && next.SupportKind == SupportKind &&
            !MachineInvestmentWindow.TryBind(next, existing, snapshot, ledger))
            return Rejected(current, ["machine_support_investment_window_unavailable"]);
        ledger.MachineSupportIntents = ledger.MachineSupportIntents
            .Where(row => !string.Equals(
                row.IntentId,
                request.IntentId,
                StringComparison.Ordinal))
            .Append(next)
            .OrderBy(row => row.IntentId, StringComparer.Ordinal)
            .ToArray();
        StrategyCommitmentLedgerSupport.Advance(
            ledger,
            snapshot,
            updatedAt);
        StrategyCommitmentLedgerSupport.AppendHistory(
            ledger,
            next.IntentId,
            next.Revision,
            next.SourceDecisionId,
            request.Stage == MachineSupportIntentStages.CraftSelected
                ? "machine_support_select"
                : "machine_support_bind_placement",
            updatedAt,
            request.Stage);
        return Accepted(ledger);
    }

    public StrategyCommitmentLedger ReconcileCompleted(
        StrategyCommitmentLedger current,
        SnapshotEnvelope snapshot,
        string updatedAt)
    {
        var observed = new Dictionary<string, (MachineSupportIntent Next, string Reason)>(StringComparer.Ordinal);
        foreach (var row in current.MachineSupportIntents.Where(i => i.Status == StrategyCommitmentStatuses.Active))
        {
            var target = row.Stage == MachineSupportIntentStages.PlacementBound &&
                (row.InvestmentEndMinute is null || ReadableStatus(ReadStateFieldStatus(snapshot, "farm", "machines")))
                ? FindTarget(snapshot, row) : default;
            var processing = ProcessingMinutes(target);
            if (row.InvestmentEndMinute is long end)
            {
                if (MachineInvestmentWindow.Now(snapshot, out _) is not long now || now < row.InvestmentStartMinute)
                    continue;
                // The cutoff forbids starting a batch. Only a product actually seen ready
                // by that cutoff can still settle afterwards, not a predicted timer.
                var settling = row.InvestmentBatches is [{ FirstReadyMinute: long first }] &&
                    row.InvestmentReadyMinute <= first && first <= end;
                if (!settling && (now > end || now == end && processing is null))
                {
                    CloseIntent(row, "machine_investment_window_expired");
                    continue;
                }
                if (processing > 0 && processing > end - now)
                {
                    CloseIntent(row, "machine_processing_exceeds_investment_window");
                    continue;
                }
                if (settling && target.ValueKind != JsonValueKind.Object)
                {
                    CloseIntent(row, UnconfirmedProduct);
                    continue;
                }
                if (target.ValueKind == JsonValueKind.Object)
                {
                    var transition = ObserveInvestment(row, current, snapshot, target, now, processing);
                    if (transition.HasValue) observed[row.IntentId] = transition.Value;
                    continue;
                }
            }
            if (processing.HasValue) CloseIntent(row, ProcessingObserved);
        }

        void CloseIntent(MachineSupportIntent row, string reason) =>
            observed[row.IntentId] = (Close(row, reason), reason);

        if (observed.Count == 0)
        {
            return current;
        }

        var ledger = StrategyCommitmentLedgerSupport.CloneOrCreate(
            current,
            snapshot,
            updatedAt);
        ledger.MachineSupportIntents = ledger.MachineSupportIntents
            .Select(row => observed.TryGetValue(row.IntentId, out var transition)
                ? transition.Next
                : row)
            .ToArray();
        StrategyCommitmentLedgerSupport.Advance(
            ledger,
            snapshot,
            updatedAt);
        foreach (var row in ledger.MachineSupportIntents.Where(row =>
                     observed.ContainsKey(row.IntentId)))
        {
            StrategyCommitmentLedgerSupport.AppendHistory(
                ledger,
                row.IntentId,
                row.Revision,
                row.SourceDecisionId,
                row.Status switch
                {
                    StrategyCommitmentStatuses.Completed => "machine_support_complete",
                    StrategyCommitmentStatuses.Active => "machine_support_progress",
                    _ => "machine_support_cancel"
                },
                updatedAt,
                observed[row.IntentId].Reason);
        }
        return ledger;
    }

    private static void ValidateCraftSelection(
        MachineSupportIntentUpsertRequest request,
        MachineSupportIntent? existing,
        ICollection<string> errors)
    {
        var taskSupport = IsTaskSupport(request);
        var acquisitionSupport = IsAcquisitionSupport(request);
        var economicSupport = string.Equals(
                request.GoalId,
                EarnMoneyGoal,
                StringComparison.Ordinal) &&
            string.Equals(
                request.DemandClass,
                CapacityDemand,
                StringComparison.Ordinal) &&
            string.Equals(
                request.SupportKind,
                SupportKind,
                StringComparison.Ordinal);
        if (!economicSupport && !taskSupport && !acquisitionSupport)
        {
            errors.Add("machine_support_rule_not_vetted");
        }
        if (economicSupport &&
            (request.GrossBenefit <= 0 ||
             request.OpportunityCost < 0 ||
             request.NetBenefit <= 0 ||
             (long)request.GrossBenefit -
             request.OpportunityCost != request.NetBenefit ||
             request.SupportScore is < 0.01 or > 0.12 ||
             request.RequiredAdditionalMachineCount <= 0 ||
             string.IsNullOrWhiteSpace(request.EvidenceStatus)))
        {
            errors.Add("machine_support_value_contract_invalid");
        }
        if (taskSupport &&
            (request.GrossBenefit != 0 ||
             request.OpportunityCost != 0 ||
             request.NetBenefit != 0 ||
             request.SupportScore != 0.12 ||
             request.RequiredAdditionalMachineCount != 1 ||
             string.IsNullOrWhiteSpace(request.GoalId) ||
             !string.Equals(
                 request.EvidenceStatus,
                 request.TaskSourcesJson,
                 StringComparison.Ordinal) ||
             !ExactCollectionTaskSources(request.TaskSourcesJson)))
        {
            errors.Add("machine_support_task_contract_invalid");
        }
        if (acquisitionSupport &&
            (request.GrossBenefit != 0 ||
             request.OpportunityCost != 0 ||
             request.NetBenefit != 0 ||
             request.SupportScore != 0.12 ||
             request.RequiredAdditionalMachineCount != 1 ||
             !MachineSupportIntentProjection.TryReadAcquisitionRouteSupport(
                 request.SupportSourcesJson,
                 request.GoalId,
                 request.QualifiedItemId,
                 out _)))
        {
            errors.Add("machine_support_acquisition_route_contract_invalid");
        }
        if (!string.IsNullOrWhiteSpace(request.TargetLocationId) ||
            request.TargetTileX.HasValue ||
            request.TargetTileY.HasValue)
        {
            errors.Add("machine_support_craft_must_not_precommit_tile");
        }
        if (existing is not null &&
            (!string.Equals(
                 existing.Status,
                 StrategyCommitmentStatuses.Active,
                 StringComparison.Ordinal) ||
             !string.Equals(
                 existing.Stage,
                 MachineSupportIntentStages.CraftSelected,
                 StringComparison.Ordinal) ||
             !string.Equals(
                 existing.GoalId,
                 request.GoalId,
                 StringComparison.Ordinal) ||
             !string.Equals(
                 existing.QualifiedItemId,
                 request.QualifiedItemId,
                 StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add("machine_support_existing_intent_conflict");
        }
    }

    private static void ValidatePlacementBinding(
        SnapshotEnvelope snapshot,
        MachineSupportIntentUpsertRequest request,
        MachineSupportIntent? existing,
        ICollection<string> errors)
    {
        var initialSupportedPlacement = existing is null &&
            (IsTaskSupport(request) || IsAcquisitionSupport(request)) &&
            request.GrossBenefit == 0 &&
            request.OpportunityCost == 0 &&
            request.NetBenefit == 0 &&
            request.SupportScore == 0.12 &&
            request.RequiredAdditionalMachineCount == 1 &&
            !string.IsNullOrWhiteSpace(request.GoalId) &&
            ((IsTaskSupport(request) &&
              string.Equals(
                  request.EvidenceStatus,
                  request.TaskSourcesJson,
                  StringComparison.Ordinal) &&
              ExactCollectionTaskSources(request.TaskSourcesJson)) ||
             (IsAcquisitionSupport(request) &&
              string.Equals(
                  request.EvidenceStatus,
                  request.SupportSourcesJson,
                  StringComparison.Ordinal) &&
              MachineSupportIntentProjection.TryReadAcquisitionRouteSupport(
                  request.SupportSourcesJson,
                  request.GoalId,
                  request.QualifiedItemId,
                  out _)));
        if (existing is { InvestmentReadyMinute: not null } or { ProcessedInputValue: > 0 })
            errors.Add("machine_support_processing_target_already_bound");
        if (!initialSupportedPlacement &&
            (existing is null ||
             !string.Equals(
                 existing.Status,
                 StrategyCommitmentStatuses.Active,
                 StringComparison.Ordinal)))
        {
            errors.Add("machine_support_active_intent_required");
            return;
        }
        if (existing is not null &&
            (!string.Equals(
                existing.QualifiedItemId,
                request.QualifiedItemId,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                existing.ItemId,
                request.ItemId,
                StringComparison.Ordinal)))
        {
            errors.Add("machine_support_machine_identity_drifted");
        }
        if (string.IsNullOrWhiteSpace(request.TargetLocationId) ||
            !request.TargetTileX.HasValue ||
            !request.TargetTileY.HasValue ||
            request.TargetTileX < 0 ||
            request.TargetTileY < 0 ||
            !string.Equals(
                request.TargetLocationId,
                ReadStateFieldString(
                    snapshot,
                    "player",
                    "location_id"),
                StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("machine_support_loaded_target_required");
        }
    }

    private static MachineSupportIntent FromCraftRequest(
        MachineSupportIntentUpsertRequest request,
        SnapshotEnvelope snapshot,
        MachineSupportIntent? existing) => new()
        {
            IntentId = request.IntentId,
            Revision = (existing?.Revision ?? 0) + 1,
            Status = StrategyCommitmentStatuses.Active,
            Stage = MachineSupportIntentStages.CraftSelected,
            SourceDecisionId = request.SourceDecisionId,
            SourceStateHash = snapshot.StateHash,
            GoalId = request.GoalId,
            QualifiedItemId = request.QualifiedItemId,
            ItemId = request.ItemId,
            DemandClass = request.DemandClass,
            SupportKind = request.SupportKind,
            EvidenceStatus = request.EvidenceStatus,
            TaskSourcesJson = request.TaskSourcesJson,
            SupportSourcesJson = request.SupportSourcesJson,
            GrossBenefit = request.GrossBenefit,
            OpportunityCost = request.OpportunityCost,
            NetBenefit = request.NetBenefit,
            SupportScore = request.SupportScore,
            RequiredAdditionalMachineCount =
                request.RequiredAdditionalMachineCount
        };

    private static MachineSupportIntent FromPlacementRequest(
        MachineSupportIntentUpsertRequest request,
        SnapshotEnvelope snapshot,
        MachineSupportIntent? existing)
    {
        var next = existing is null
            ? FromCraftRequest(request, snapshot, null)
            : StrategyCommitmentLedgerSupport.CloneMachineSupport(existing);
        if (existing is not null)
        {
            next.Revision++;
        }
        next.Stage = MachineSupportIntentStages.PlacementBound;
        next.SourceDecisionId = request.SourceDecisionId;
        next.SourceStateHash = snapshot.StateHash;
        next.TargetLocationId = request.TargetLocationId;
        next.TargetTileX = request.TargetTileX;
        next.TargetTileY = request.TargetTileY;
        return next;
    }

    private static bool IsTaskSupport(
        MachineSupportIntentUpsertRequest request) =>
        string.Equals(
            request.DemandClass,
            TaskCapacityDemand,
            StringComparison.Ordinal) &&
        string.Equals(
            request.SupportKind,
            TaskSupportKind,
            StringComparison.Ordinal);

    private static bool IsAcquisitionSupport(
        MachineSupportIntentUpsertRequest request) =>
        string.Equals(
            request.DemandClass,
            AcquisitionCapacityDemand,
            StringComparison.Ordinal) &&
        string.Equals(
            request.SupportKind,
            AcquisitionSupportKind,
            StringComparison.Ordinal);

    private static bool ExactCollectionTaskSources(string json)
    {
        try
        {
            var sources = JsonSerializer.Deserialize<string[]>(json) ??
                Array.Empty<string>();
            var canonical = sources
                .Where(source => !string.IsNullOrWhiteSpace(source))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(source => source, StringComparer.Ordinal)
                .ToArray();
            return sources.Length > 0 &&
                sources.Length == canonical.Length &&
                sources.SequenceEqual(canonical, StringComparer.Ordinal) &&
                sources.All(source =>
                    source.StartsWith(
                        "ordinary_quest:ResourceCollectionQuest:",
                        StringComparison.Ordinal) ||
                    source.StartsWith(
                        "special_order:",
                        StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private const string ProcessingObserved = "exact_target_machine_processing_observed";
    private const string UnconfirmedProduct = "machine_investment_product_unconfirmed";

    private static MachineSupportIntent Close(MachineSupportIntent row, string reason)
    {
        var next = StrategyCommitmentLedgerSupport.CloneMachineSupport(
            row);
        next.Revision++;
        next.Status = reason == ProcessingObserved ? StrategyCommitmentStatuses.Completed : StrategyCommitmentStatuses.Cancelled;
        next.InvestmentBatches = null;
        next.InvestmentReadyMinute = null;
        next.CompletionReason = reason;
        return next;
    }

    // Retain only actual load opportunities for this bound machine. A processing observation
    // is not a payout; a new cycle requires the product to have left the machine for inventory.
    private static (MachineSupportIntent Next, string Reason)? ObserveInvestment(
        MachineSupportIntent row, StrategyCommitmentLedger ledger, SnapshotEnvelope snapshot,
        JsonElement machine, long now, int? processing)
    {
        var batches = row.InvestmentBatches ?? [];
        var held = machine.TryGetProperty("held_item", out var item) && item.ValueKind == JsonValueKind.Object;
        if (processing.HasValue)
            return ObserveHeldBatch(row, snapshot, machine, item, batches, now, processing.Value);

        if (held || item.ValueKind != JsonValueKind.Null ||
            ReadBool(machine, "ready_for_harvest") != false || ReadInt(machine, "minutes_until_ready", 1) > 0)
            return row.InvestmentReadyMinute.HasValue ? (Close(row, UnconfirmedProduct), UnconfirmedProduct) : null;

        var next = StrategyCommitmentLedgerSupport.CloneMachineSupport(row);
        if (row.InvestmentReadyMinute is long ready)
        {
            if (batches is not [var completed] || completed.FirstReadyMinute is not long first ||
                completed.LastReadyMinute is not long last || completed.OutputBefore is not long before ||
                first < ready || first > row.InvestmentEndMinute || last < first || now < last ||
                CollectionCount(snapshot, row, completed) != before + completed.Produced)
                return (Close(row, UnconfirmedProduct), UnconfirmedProduct);
            next.ProcessedInputValue = (int)Math.Min(row.GrossBenefit,
                (long)row.ProcessedInputValue + completed.ProcessingValue);
            next.InvestmentReadyMinute = null;
            next.InvestmentBatches = null;
            if (next.ProcessedInputValue == row.GrossBenefit)
                return (Close(next, ProcessingObserved), "machine_investment_processing_covered");
            if (now >= row.InvestmentEndMinute)
                return (Close(next, "machine_investment_window_expired"), "machine_investment_window_expired");
        }

        var offers = new List<MachineInvestmentBatch>();
        MachineInvestmentWindow.ViableSlots(next, snapshot, ledger, machine, offers);
        var choices = offers.Distinct().OrderBy(b => b.InputId, StringComparer.Ordinal)
            .ThenBy(b => b.InputQuality).ToArray();
        if (next.ProcessedInputValue > 0 && choices.Length == 0 &&
            machine.TryGetProperty("loadable_inputs", out var inputs) && inputs.ValueKind == JsonValueKind.Array &&
            ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")))
        {
            const string reason = "machine_investment_remaining_return_unproven";
            return (Close(next, reason), reason);
        }
        if (row.InvestmentReadyMinute is null && batches.SequenceEqual(choices)) return null;
        next.Revision++;
        next.InvestmentBatches = choices.Length == 0 ? null : choices;
        return (next, row.InvestmentReadyMinute.HasValue
            ? "machine_investment_product_collected" : "machine_investment_inputs_observed");
    }

    private static (MachineSupportIntent Next, string Reason)? ObserveHeldBatch(
        MachineSupportIntent row, SnapshotEnvelope snapshot, JsonElement target, JsonElement item,
        MachineInvestmentBatch[] batches, long now, int remaining)
    {
        bool Matches(MachineInvestmentBatch batch) =>
            item.ValueKind == JsonValueKind.Object && ReadString(item, "qualified_item_id") == batch.OutputId &&
            ReadInt(item, "quality", -1) == batch.OutputQuality && ReadInt(item, "stack") == batch.Produced &&
            (!target.TryGetProperty("last_input_item", out var input) || input.ValueKind == JsonValueKind.Null ||
             input.ValueKind == JsonValueKind.Object && ReadString(input, "qualified_item_id") == batch.InputId &&
             ReadInt(input, "quality", -1) == batch.InputQuality);

        var bound = row.InvestmentReadyMinute.HasValue;
        if (!bound)
        {
            batches = batches.Where(b => Matches(b) && b.Minutes >= remaining &&
                MachineInvestmentWindow.Count(snapshot, b.InputId, b.InputQuality) == b.InputBefore - b.Required)
                .Distinct().ToArray();
            // The original single-activation proof does not authorize a later load.
            if (batches.Length != 1) return (Close(row, ProcessingObserved), ProcessingObserved);
        }
        if (batches is not [var batch] || !Matches(batch) || remaining > 0 && batch.FirstReadyMinute.HasValue)
            return (Close(row, UnconfirmedProduct), UnconfirmedProduct);
        if (remaining == 0)
        {
            if (now < row.InvestmentReadyMinute || now < batch.LastReadyMinute ||
                ReadInt(target, "minutes_until_ready", 1) > 0)
                return (Close(row, UnconfirmedProduct), UnconfirmedProduct);
            // A player may store, spend or acquire identical output while this machine runs.
            batch = batch with
            {
                FirstReadyMinute = batch.FirstReadyMinute ?? now,
                LastReadyMinute = now,
                OutputBefore = CollectionCount(snapshot, row, batch)
            };
        }
        if (bound && batches[0] == batch) return null;
        var next = StrategyCommitmentLedgerSupport.CloneMachineSupport(row);
        next.Revision++;
        next.InvestmentBatches = [batch];
        next.InvestmentReadyMinute ??= now + remaining;
        return (next, remaining == 0 ? "machine_investment_output_ready" : ProcessingObserved);
    }

    private static long? CollectionCount(SnapshotEnvelope snapshot, MachineSupportIntent row, MachineInvestmentBatch batch)
    {
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_x")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "tile_y")) ||
            !string.Equals(ReadStateFieldString(snapshot, "player", "location_id"), row.TargetLocationId,
                StringComparison.OrdinalIgnoreCase) ||
            ReadStateFieldIntOptional(snapshot, "player", "tile_x") is not int x ||
            ReadStateFieldIntOptional(snapshot, "player", "tile_y") is not int y ||
            Math.Abs((long)x - row.TargetTileX!.Value) + Math.Abs((long)y - row.TargetTileY!.Value) != 1)
            return null;
        return MachineInvestmentWindow.Count(snapshot, batch.OutputId, batch.OutputQuality);
    }

    private static JsonElement FindTarget(
        SnapshotEnvelope snapshot,
        MachineSupportIntent intent)
    {
        if (string.IsNullOrWhiteSpace(intent.TargetLocationId) ||
            !intent.TargetTileX.HasValue ||
            !intent.TargetTileY.HasValue)
        {
            return default;
        }

        var machines = ReadStateFieldValue(
            snapshot,
            "farm",
            "machines");
        if (!machines.HasValue ||
            machines.Value.ValueKind != JsonValueKind.Array)
        {
            return default;
        }

        var matches = machines.Value.EnumerateArray().Where(machine =>
            machine.ValueKind == JsonValueKind.Object &&
            string.Equals(
                ReadString(machine, "location_id", "Farm"),
                intent.TargetLocationId,
                StringComparison.OrdinalIgnoreCase) &&
            ReadInt(machine, "tile_x", int.MinValue) ==
                intent.TargetTileX &&
            ReadInt(machine, "tile_y", int.MinValue) ==
                intent.TargetTileY &&
            string.Equals(
                ReadString(machine, "qualified_item_id"),
                intent.QualifiedItemId,
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches is [var match] ? match : default;
    }

    private static int? ProcessingMinutes(JsonElement target)
    {
        if (target.ValueKind != JsonValueKind.Object) return null;
        if (ReadBool(target, "ready_for_harvest") == true) return 0;
        var minutes = ReadInt(target, "minutes_until_ready");
        return minutes > 0 ? minutes : null;
    }

    private static StrategyCommitmentMutationResult Accepted(
        StrategyCommitmentLedger ledger) => new()
        {
            Accepted = true,
            Ledger = ledger
        };

    private static StrategyCommitmentMutationResult Rejected(
        StrategyCommitmentLedger? ledger,
        IEnumerable<string> errors) => new()
        {
            Errors = errors.Distinct(StringComparer.Ordinal).ToArray(),
            Ledger = ledger
        };
}
