using System.Globalization;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;

namespace StardewAI.GoalConditionedBootstrap;

public static partial class MoneyRevenueCropProductionTeacherDecisionBuilder
{
    public const string SelectionPolicy =
        "authoritative_transparent_crop_net_revenue_after_executable_bounded_refill_corridor_and_persisted_approach_then_earliest_terminal_v6";

    public static MoneyRevenueCropProductionDecisionRequest Build(
        string requestPath)
    {
        var fullRequestPath = RequiredFile(
            requestPath,
            "Money Revenue crop-production Teacher request");
        var request = CurrentTeacherFrontierSupport.Read<
            MoneyRevenueCropProductionTeacherRequest>(
                fullRequestPath,
                "Money Revenue crop-production Teacher request");
        var decision = Select(request, limitInitialPlantingDay: false);
        decision.TeacherRequestPath = fullRequestPath;
        decision.TeacherRequestSha256 = CurrentTeacherFrontierSupport.HashFile(fullRequestPath);
        return decision;
    }

    internal static MoneyRevenueCropProductionDecisionRequest Select(
        MoneyRevenueCropProductionTeacherRequest request, bool limitInitialPlantingDay)
    {
        ValidateRequest(request);

        var snapshotPath = RequiredFile(
            request.SnapshotPath,
            "Money Revenue crop-production Teacher snapshot");
        var snapshot = CurrentTeacherFrontierSupport.Read<SnapshotEnvelope>(
            snapshotPath,
            "Money Revenue crop-production Teacher snapshot");
        ValidateSnapshot(snapshot);
        var baseLedgerPath = ValidateBaseLedger(request, snapshot, out var baseLedger);

        var layouts = ReadLayoutSnapshots(
            request.FarmLayoutSnapshotPaths,
            snapshot);
        Require(layouts.Select(value => (
                    value.Binding.MapWidth,
                    value.Binding.MapHeight))
                .Distinct().Count() == 1,
            "Money Revenue crop-production Teacher layout map dimensions drifted.");
        var layoutTiles = layouts
            .SelectMany(value => value.Tiles)
            .GroupBy(value => new { value.TileX, value.TileY })
            .Select(group =>
            {
                Require(group.Count() == 1,
                    "Money Revenue crop-production Teacher layout snapshots overlap at " +
                    $"Farm({group.Key.TileX},{group.Key.TileY}).");
                return group.Single();
            })
            .ToArray();
        var mapWidth = layouts[0].Binding.MapWidth;
        var mapHeight = layouts[0].Binding.MapHeight;
        Require(layoutTiles.Length == checked(mapWidth * mapHeight),
            "Money Revenue crop-production Teacher layout snapshots do not cover the complete Farm map.");
        var viableTiles = layoutTiles
            .Where(value => value.Status is
                    "already_prepared" or "ready_to_till" ||
                value.Status == "requires_single_clearance_then_till" &&
                value.ClearanceCurrentlyExecutable)
            .ToArray();
        Require(viableTiles.Length > 0,
            "Money Revenue crop-production Teacher found no supported Farm tiles.");
        var anchor = ReadFarmAnchor(snapshot, viableTiles);
        var wateringRefillRoute = BuildWateringRefillRouteProof(
            layoutTiles,
            viableTiles,
            mapWidth,
            mapHeight,
            anchor.TileX,
            anchor.TileY);

        var refillReservedTiles = wateringRefillRoute.PreparationTiles
            .Append(wateringRefillRoute.ApproachTile)
            .Where(value => value is not null)
            .Cast<MoneyRevenueCropPlantingTile>()
            .ToHashSet();
        var cropViableTiles = viableTiles
            .Where(value => !refillReservedTiles.Contains(
                new MoneyRevenueCropPlantingTile(
                    value.TileX,
                    value.TileY)))
            .ToArray();
        MoneyRevenueCropTeacherCandidateEvaluation[] evaluations;
        MoneyRevenueCropTeacherCandidateEvaluation? selected;
        MoneyRevenueCropPlantingTile[] tiles;
        var initialLimit = request.MaximumTileCount;
        while (true)
        {
            evaluations = EvaluateCandidates(
                snapshot,
                request.MaximumTileCount,
                cropViableTiles.Length,
                wateringRefillRoute.Verified,
                baseLedger);
            selected = evaluations
                .Where(value => value.Admitted)
                .OrderByDescending(value => value.MinimumNetRevenue)
                .ThenBy(value => value.LastHarvestTotalDay)
                .ThenBy(value => value.RequiredWateringActionCount)
                .ThenBy(value => value.SeedId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (selected is null)
            {
                var rejectionSummary = evaluations
                    .SelectMany(value => value.BlockReasons)
                    .GroupBy(value => value, StringComparer.Ordinal)
                    .OrderByDescending(group => group.Count())
                    .ThenBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => $"{group.Key}={group.Count()}");
                throw new InvalidDataException(
                    "Money Revenue crop-production Teacher found no admitted " +
                    $"crop candidate among {evaluations.Length} evaluations. " +
                    "Rejections: " + string.Join(",", rejectionSummary));
            }
            tiles = SelectBoundedCompactTiles(
                cropViableTiles,
                selected.TileCount,
                anchor.TileX,
                anchor.TileY,
                layouts,
                wateringRefillRoute.PreparationTiles);

            if (!limitInitialPlantingDay || ReadStateString(snapshot, "player", "location_id") != "Farm")
                break;
            // Keep acquisition routes under their existing admission. Reducing
            // an on-hand order must not introduce a purchase on the next pass.
            if (selected.ExistingSeedQuantity < selected.TileCount)
            {
                if (request.MaximumTileCount == initialLimit) break;
            }
            else if (FitsPlantingDay(snapshot, selected, tiles, cropViableTiles))
                break;
            Require(selected.TileCount > 1,
                "Money crop Teacher has no affordable initial planting-day layout.");
            request.MaximumTileCount = selected.TileCount - 1;
        }

        var selectedEvaluations = evaluations.Select(value => value with
        {
            Selected = value.SeedId == selected.SeedId &&
                value.ShopId == selected.ShopId
        }).ToArray();
        var boundedPreparationTiles = tiles
            .Concat(wateringRefillRoute.PreparationTiles)
            .Distinct()
            .ToArray();
        Require(boundedPreparationTiles.Length ==
                    tiles.Length +
                    wateringRefillRoute.PreparationTiles.Length &&
                FitsFarmLayoutProjection(boundedPreparationTiles),
            "Money Revenue crop-production Teacher refill corridor does not fit one bounded Farm preparation projection.");
        var year = ReadStateInt(snapshot, "time", "year");
        var season = ReadStateString(snapshot, "time", "season");
        var day = ReadStateInt(snapshot, "time", "day");
        var commitmentId = string.Join(
            ":",
            "teacher-crop",
            selected.SeedId,
            ReadStateInt(snapshot, "time", "total_days"),
            request.DecisionId);

        return new MoneyRevenueCropProductionDecisionRequest
        {
            SchemaVersion =
                "money_revenue_crop_production_decision_request.v2",
            SnapshotPath = snapshotPath,
            BaseStrategyLedgerPath = baseLedgerPath,
            DecisionId = request.DecisionId,
            DecisionRecordedAt = request.DecisionRecordedAt,
            GoalId = "earn_money",
            DeadlineTotalDayExclusive = 224,
            TargetTotalMoneyEarned = 1_000_000,
            Commitments = new[]
            {
                new MoneyRevenueCropProductionDecisionCommitment
                {
                    CommitmentId = commitmentId,
                    SeedId = selected.SeedId,
                    TileCount = selected.TileCount,
                    PlantingYear = year,
                    PlantingSeason = season,
                    PlantingDayOfMonth = day,
                    LocationContext = "outdoor_seasonal",
                    LocationId = "Farm",
                    Tiles = tiles,
                    WateringRefillPreparationTiles =
                        wateringRefillRoute.PreparationTiles,
                    WateringRefillApproachTile =
                        wateringRefillRoute.ApproachTile
                }
            },
            MaxQueueItemCount = request.MaxQueueItemCount,
            FormalProductTrainingAuthorized = false,
            TeacherLayoutSnapshots = layouts.Select(value => value.Binding)
                .OrderBy(value => value.MinY)
                .ThenBy(value => value.MinX)
                .ToArray(),
            TeacherCandidateEvaluations = selectedEvaluations,
            TeacherSelectionPolicy = SelectionPolicy
        };
    }

    private static bool FitsPlantingDay(SnapshotEnvelope snapshot, MoneyRevenueCropTeacherCandidateEvaluation crop,
        MoneyRevenueCropPlantingTile[] tiles, LayoutTile[] viable)
    {
        var targets = tiles.Select(t => new CropMaintenanceTileTarget(
            t.TileX, t.TileY, true, crop.RequiredWateringActionCount > 0, false, false)).ToArray();
        var budget = CropMaintenanceCapacityEvaluator.Evaluate(snapshot, "Farm", targets);
        // A failed route leaves movement at zero, including travel to any reachable subset.
        if (!budget.AllTargetsReachable)
            return false;
        // Daily capacity prices conservative watering and one shared route.
        // Add only the extra hoe uses on selected unprepared ground. This is
        // a necessary budget check, not proof of clearing or a free refill.
        var positions = tiles.Select(t => (t.TileX, t.TileY)).ToHashSet();
        var till = viable.Where(t => t.Status != "already_prepared" &&
            positions.Contains((t.TileX, t.TileY))).ToArray();
        var ticks = checked(budget.TotalTicks + till.Length * CropMaintenanceBudgetPolicy.TillTicksPerTile);
        return budget.AvailableEnergy >= budget.RequiredEnergy + till.Sum(t => t.HoeEnergy) +
                budget.MinimumEnergyReserve &&
            GameClockBudgetPolicy.TicksToGameMinutes(ticks) <= budget.AvailableGameMinutes;
    }

    private static string ValidateBaseLedger(
        MoneyRevenueCropProductionTeacherRequest request,
        SnapshotEnvelope snapshot,
        out AcquisitionStrategyLedgerState? ledgerState)
    {
        ledgerState = null;
        if (string.IsNullOrWhiteSpace(request.BaseStrategyLedgerPath))
            return string.Empty;
        var path = RequiredFile(request.BaseStrategyLedgerPath,
            "Money Revenue crop-production Teacher base ledger");
        ledgerState = AcquisitionStrategyLedgerReader.Read(path, snapshot);
        var ledger = ledgerState.Ledger;
        Require(ledger.SourceStateHash == snapshot.StateHash,
            "Money Revenue crop-production Teacher base ledger is not anchored to the source snapshot.");
        Require(!ledger.CropPlantingCommitments.Any(value =>
                value.Status == StrategyCommitmentStatuses.Active),
            "Money Revenue crop-production Teacher cannot continue active crop commitments without their validated layouts; use the existing complete decision path.");
        return path;
    }

    private static void ValidateRequest(
        MoneyRevenueCropProductionTeacherRequest request)
    {
        Require(request.SchemaVersion ==
                    "money_revenue_crop_production_teacher_request.v1" &&
                !string.IsNullOrWhiteSpace(request.DecisionId) &&
                request.FarmLayoutSnapshotPaths is { Length: > 0 } &&
                request.FarmLayoutSnapshotPaths.All(value =>
                    !string.IsNullOrWhiteSpace(value)) &&
                request.FarmLayoutSnapshotPaths
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count() ==
                    request.FarmLayoutSnapshotPaths.Length &&
                request.MaximumTileCount is >= 1 and <= 64 &&
                request.MaxQueueItemCount is >= 1 and <= 8 &&
                !request.FormalProductTrainingAuthorized,
            "Money Revenue crop-production Teacher request is invalid.");
        Require(DateTimeOffset.TryParse(
                    request.DecisionRecordedAt,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var recordedAt) &&
                recordedAt.Offset == TimeSpan.Zero,
            "Money Revenue crop-production Teacher timestamp must be explicit UTC.");
    }

    private static void ValidateSnapshot(SnapshotEnvelope snapshot)
    {
        Require(snapshot.SchemaVersion == "snapshot.v1" &&
                snapshot.GameVersion == "1.6.15" &&
                !string.IsNullOrWhiteSpace(snapshot.BridgeVersion) &&
                !string.IsNullOrWhiteSpace(snapshot.SaveId.Value) &&
                !string.IsNullOrWhiteSpace(snapshot.PlayerId.Value) &&
                snapshot.StateHash == SnapshotHash.ComputeStateHash(
                    snapshot.State),
            "Money Revenue crop-production Teacher snapshot identity is invalid.");
    }

    private static bool FitsFarmLayoutProjection(
        MoneyRevenueCropPlantingTile[] tiles)
    {
        if (tiles.Length == 0)
            return false;
        return (long)tiles.Max(value => value.TileX) -
                tiles.Min(value => value.TileX) + 1 <= 32 &&
            (long)tiles.Max(value => value.TileY) -
                tiles.Min(value => value.TileY) + 1 <= 32;
    }

    private static string RequiredFile(string path, string label)
    {
        Require(!string.IsNullOrWhiteSpace(path), label + " path is required.");
        var fullPath = Path.GetFullPath(path);
        Require(File.Exists(fullPath), label + " is missing: " + fullPath);
        return fullPath;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }
}
