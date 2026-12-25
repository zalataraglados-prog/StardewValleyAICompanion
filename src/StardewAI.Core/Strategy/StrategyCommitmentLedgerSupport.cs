using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Strategy;

internal static class StrategyCommitmentLedgerSupport
{
    internal static List<string> ValidateCommon(
        StrategyCommitmentLedger? current,
        SnapshotEnvelope snapshot,
        string stateHash,
        int expectedRevision)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(stateHash) ||
            !string.Equals(stateHash, snapshot.StateHash, StringComparison.Ordinal))
        {
            errors.Add("state_hash_mismatch");
        }
        if (expectedRevision != (current?.Revision ?? 0))
        {
            errors.Add("ledger_revision_conflict");
        }
        if (string.IsNullOrWhiteSpace(SaveId(snapshot)) ||
            string.IsNullOrWhiteSpace(PlayerId(snapshot)))
        {
            errors.Add("snapshot_identity_unavailable");
        }
        if (current is not null &&
            (!string.Equals(current.SaveId, SaveId(snapshot), StringComparison.Ordinal) ||
             !string.Equals(current.PlayerId, PlayerId(snapshot), StringComparison.Ordinal)))
        {
            errors.Add("ledger_identity_mismatch");
        }
        return errors;
    }

    internal static StrategyCommitmentLedger CloneOrCreate(
        StrategyCommitmentLedger? current,
        SnapshotEnvelope snapshot,
        string updatedAt) => new()
        {
            LedgerId = current?.LedgerId ??
                "strategy-ledger:" + SaveId(snapshot) + ":" + PlayerId(snapshot),
            SaveId = SaveId(snapshot),
            PlayerId = PlayerId(snapshot),
            Revision = current?.Revision ?? 0,
            UpdatedAt = updatedAt,
            SourceStateHash = snapshot.StateHash,
            PreparedInventoryConsumption = current?.PreparedInventoryConsumption is null ? null :
                JsonSerializer.Deserialize<PreparedInventoryConsumption>(JsonSerializer.Serialize(current.PreparedInventoryConsumption)),
            PreparedMaterialTransfer = current?.PreparedMaterialTransfer is null ? null :
                JsonSerializer.Deserialize<PreparedMaterialTransfer>(
                    JsonSerializer.Serialize(current.PreparedMaterialTransfer)),
            CropPlantingCommitments = current?.CropPlantingCommitments
                .Select(CloneCrop)
                .ToArray() ?? Array.Empty<CropPlantingCommitment>(),
            MaterialReservations = current?.MaterialReservations
                .Select(CloneMaterial)
                .ToArray() ?? Array.Empty<MaterialReservation>(),
            CurrencyReservations = current?.CurrencyReservations
                .Select(CloneCurrency)
                .ToArray() ?? Array.Empty<CurrencyReservation>(),
            MachineRelocationIntents = current?.MachineRelocationIntents
                .Select(CloneMachineRelocation)
                .ToArray() ?? Array.Empty<MachineRelocationIntent>(),
            MachineSupportIntents = current?.MachineSupportIntents
                .Select(CloneMachineSupport)
                .ToArray() ?? Array.Empty<MachineSupportIntent>(),
            History = current?.History
                .Select(CloneHistory)
                .ToArray() ?? Array.Empty<StrategyCommitmentHistoryEntry>()
        };

    internal static MachineSupportIntent CloneMachineSupport(
        MachineSupportIntent row) => new()
        {
            IntentId = row.IntentId,
            Revision = row.Revision,
            Status = row.Status,
            Stage = row.Stage,
            SourceDecisionId = row.SourceDecisionId,
            SourceStateHash = row.SourceStateHash,
            GoalId = row.GoalId,
            QualifiedItemId = row.QualifiedItemId,
            ItemId = row.ItemId,
            DemandClass = row.DemandClass,
            SupportKind = row.SupportKind,
            EvidenceStatus = row.EvidenceStatus,
            TaskSourcesJson = row.TaskSourcesJson,
            SupportSourcesJson = row.SupportSourcesJson,
            InvestmentStartMinute = row.InvestmentStartMinute,
            InvestmentEndMinute = row.InvestmentEndMinute,
            InvestmentBatches = row.InvestmentBatches?.ToArray(),
            InvestmentReadyMinute = row.InvestmentReadyMinute,
            ProcessedInputValue = row.ProcessedInputValue,
            GrossBenefit = row.GrossBenefit,
            OpportunityCost = row.OpportunityCost,
            NetBenefit = row.NetBenefit,
            SupportScore = row.SupportScore,
            RequiredAdditionalMachineCount =
                row.RequiredAdditionalMachineCount,
            TargetLocationId = row.TargetLocationId,
            TargetTileX = row.TargetTileX,
            TargetTileY = row.TargetTileY,
            CompletionReason = row.CompletionReason
        };

    internal static CropPlantingCommitment CloneCrop(CropPlantingCommitment row) =>
        CloneCrop(row, row.Status, row.Revision, row.CancelReason);

    internal static CropPlantingCommitment CloneCrop(
        CropPlantingCommitment row,
        string status,
        int revision,
        string cancelReason) => new()
        {
            ProductionObligationSchemaVersion =
                row.ProductionObligationSchemaVersion,
            CommitmentId = row.CommitmentId,
            Revision = revision,
            Status = status,
            SourceDecisionId = row.SourceDecisionId,
            SourceStateHash = row.SourceStateHash,
            LocationContext = row.LocationContext,
            SeedId = row.SeedId,
            SeedQualifiedItemId = row.SeedQualifiedItemId,
            HarvestItemId = row.HarvestItemId,
            HarvestItemQualifiedId = row.HarvestItemQualifiedId,
            HarvestContextTags = (row.HarvestContextTags ?? Array.Empty<string>()).ToArray(),
            TileCount = row.TileCount,
            PlantingYear = row.PlantingYear,
            PlantingSeason = row.PlantingSeason,
            PlantingDayOfMonth = row.PlantingDayOfMonth,
            PlantingTotalDay = row.PlantingTotalDay,
            BaseGrowDays = row.BaseGrowDays,
            FirstHarvestTotalDay = row.FirstHarvestTotalDay,
            RegrowDays = row.RegrowDays,
            LastInSeasonHarvestTotalDay = row.LastInSeasonHarvestTotalDay,
            MinimumUnitsPerWave = row.MinimumUnitsPerWave,
            NeedsWatering = row.NeedsWatering,
            RequiredWateringTotalDays =
                (row.RequiredWateringTotalDays ?? Array.Empty<int>())
                .ToArray(),
            HarvestTotalDays =
                (row.HarvestTotalDays ?? Array.Empty<int>()).ToArray(),
            MinimumHarvestWaveCount = row.MinimumHarvestWaveCount,
            MinimumTotalUnits = row.MinimumTotalUnits,
            HarvestUnitSalePrice = row.HarvestUnitSalePrice,
            MinimumGrossRevenue = row.MinimumGrossRevenue,
            ProjectionStatus = row.ProjectionStatus,
            ProjectionCondition = row.ProjectionCondition,
            CancelReason = cancelReason
        };

    internal static MaterialReservation CloneMaterial(MaterialReservation row) => new()
    {
        ReservationId = row.ReservationId,
        Revision = row.Revision,
        Status = row.Status,
        SourceDecisionId = row.SourceDecisionId,
        SourceStateHash = row.SourceStateHash,
        GoalId = row.GoalId,
        OwnerPlayerId = row.OwnerPlayerId,
        NodeId = row.NodeId,
        SlotIndex = row.SlotIndex,
        QualifiedItemId = row.QualifiedItemId,
        Quantity = row.Quantity,
        Purpose = row.Purpose,
        CancelReason = row.CancelReason,
        CompletionReason = row.CompletionReason,
        CompletionEvidenceSha256 = row.CompletionEvidenceSha256,
        OutputCustody = row.OutputCustody is null ? null : new MaterialOutputCustody
        {
            AcquisitionPortfolioId = row.OutputCustody.AcquisitionPortfolioId,
            AcquisitionRouteSourceDecisionId = row.OutputCustody.AcquisitionRouteSourceDecisionId,
            ConsumerOptionId = row.OutputCustody.ConsumerOptionId,
            FreshTerminalReceiptSha256 = row.OutputCustody.FreshTerminalReceiptSha256,
            CreatedLedgerRevision = row.OutputCustody.CreatedLedgerRevision,
            InitialPosition = row.OutputCustody.InitialPosition is not { } initial ? null : new MaterialOutputCustodyInitialPosition
            {
                SchemaVersion = initial.SchemaVersion, NodeId = initial.NodeId, SlotIndex = initial.SlotIndex,
                SourceStateHash = initial.SourceStateHash, ReservationRevision = initial.ReservationRevision, BindingSha256 = initial.BindingSha256
            }
        }
    };

    internal static CurrencyReservation CloneCurrency(
        CurrencyReservation row) => new()
        {
            ReservationId = row.ReservationId,
            Revision = row.Revision,
            Status = row.Status,
            SourceDecisionId = row.SourceDecisionId,
            SourceStateHash = row.SourceStateHash,
            GoalId = row.GoalId,
            OwnerPlayerId = row.OwnerPlayerId,
            CurrencyId = row.CurrencyId,
            CurrencyKey = row.CurrencyKey,
            Amount = row.Amount,
            Purpose = row.Purpose,
            CancelReason = row.CancelReason,
            CompletionReason = row.CompletionReason,
            CompletionEvidenceSha256 = row.CompletionEvidenceSha256
        };

    internal static MachineRelocationIntent CloneMachineRelocation(
        MachineRelocationIntent row) => new()
        {
            IntentId = row.IntentId,
            Revision = row.Revision,
            Status = row.Status,
            SourceDecisionId = row.SourceDecisionId,
            SourceStateHash = row.SourceStateHash,
            QualifiedItemId = row.QualifiedItemId,
            ItemId = row.ItemId,
            SourceLocationId = row.SourceLocationId,
            SourceTileX = row.SourceTileX,
            SourceTileY = row.SourceTileY,
            TargetLocationId = row.TargetLocationId,
            TargetTileX = row.TargetTileX,
            TargetTileY = row.TargetTileY,
            MachinePlacementProjectionFingerprint =
                row.MachinePlacementProjectionFingerprint,
            LayoutNetBenefitTicks = row.LayoutNetBenefitTicks,
            RouteConnectorCount = row.RouteConnectorCount,
            RouteConnectorKind = row.RouteConnectorKind,
            RouteEstimatedTicks = row.RouteEstimatedTicks,
            RouteSegments = (row.RouteSegments ?? [])
                .Select(segment => new MachineRelocationRouteSegment
                {
                    Index = segment.Index,
                    Kind = segment.Kind,
                    FromLocationId = segment.FromLocationId,
                    FromTileX = segment.FromTileX,
                    FromTileY = segment.FromTileY,
                    TargetLocationId = segment.TargetLocationId,
                    ArrivalTileX = segment.ArrivalTileX,
                    ArrivalTileY = segment.ArrivalTileY,
                    ApproachDistanceTiles =
                        segment.ApproachDistanceTiles,
                    EstimatedTicks = segment.EstimatedTicks
                })
                .ToArray(),
            TargetArrivalTileX = row.TargetArrivalTileX,
            TargetArrivalTileY = row.TargetArrivalTileY,
            TargetStandTileX = row.TargetStandTileX,
            TargetStandTileY = row.TargetStandTileY,
            TargetRouteDistanceTiles =
                row.TargetRouteDistanceTiles,
            LayoutRelocationCostTicks =
                row.LayoutRelocationCostTicks,
            LayoutBenefitPolicy = row.LayoutBenefitPolicy,
            TargetSelectionPolicy = row.TargetSelectionPolicy,
            TimeEstimatePolicy = row.TimeEstimatePolicy,
            CompletionReason = row.CompletionReason
        };

    internal static void Advance(
        StrategyCommitmentLedger ledger,
        SnapshotEnvelope snapshot,
        string updatedAt)
    {
        ledger.Revision++;
        ledger.SourceStateHash = snapshot.StateHash;
        ledger.UpdatedAt = updatedAt;
    }

    internal static void AppendHistory(
        StrategyCommitmentLedger ledger,
        string commitmentId,
        int commitmentRevision,
        string sourceDecisionId,
        string operation,
        string recordedAt,
        string reason)
    {
        ledger.History = ledger.History.Append(new StrategyCommitmentHistoryEntry
        {
            LedgerRevision = ledger.Revision,
            CommitmentId = commitmentId,
            CommitmentRevision = commitmentRevision,
            Operation = operation,
            SourceDecisionId = sourceDecisionId,
            SourceStateHash = ledger.SourceStateHash,
            RecordedAt = recordedAt,
            Reason = reason
        }).ToArray();
    }

    internal static string SaveId(SnapshotEnvelope snapshot) =>
        snapshot.SaveId.Value ?? ReadStateFieldString(snapshot, "identity", "save_id");

    internal static string PlayerId(SnapshotEnvelope snapshot) =>
        snapshot.PlayerId.Value ?? ReadStateFieldString(snapshot, "identity", "player_id");

    private static StrategyCommitmentHistoryEntry CloneHistory(StrategyCommitmentHistoryEntry row) => new()
    {
        SeedPurchase = row.SeedPurchase,
        LedgerRevision = row.LedgerRevision,
        CommitmentId = row.CommitmentId,
        CommitmentRevision = row.CommitmentRevision,
        Operation = row.Operation,
        SourceDecisionId = row.SourceDecisionId,
        SourceStateHash = row.SourceStateHash,
        RecordedAt = row.RecordedAt,
        Reason = row.Reason,
        OutputCustodyInitialPositionSha256 = row.OutputCustodyInitialPositionSha256,
        OutputCustodyPositionTransition = row.OutputCustodyPositionTransition is null ? null :
            JsonSerializer.Deserialize<MaterialOutputCustodyPositionTransition>(JsonSerializer.Serialize(row.OutputCustodyPositionTransition))
    };
}
