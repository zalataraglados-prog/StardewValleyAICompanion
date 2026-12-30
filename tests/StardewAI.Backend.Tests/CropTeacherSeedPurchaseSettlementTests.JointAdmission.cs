using System.Text.Json;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Strategy;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(1, 79, false)]
    [InlineData(1, 80, true)]
    [InlineData(0, 160, true)]
    public async Task JointAdmissionChecksSecondClaimBeforeFirstPurchase(int reserved, int funded, bool covered)
    {
        // Both crops use the same type. The unrelated owner's
        // claim cannot be counted for the later two tiles.
        using var f = new Fixture(tiles: 1, ownedSeeds: 0, otherSeeds: 40 - reserved,
            configureSource: source => CropTeacherNativeSupportFixture.CompleteResources(source, 590));
        const string second = "crop:second";
        var crop = new CropCommitmentLedgerService().Upsert(f.Ledger, f.Before, new CropPlantingCommitmentUpsertRequest
        {
            StateHash = f.Before.StateHash, ExpectedLedgerRevision = f.Ledger.Revision,
            CommitmentId = second, SourceDecisionId = "teacher.crop.second", SeedId = "745",
            TileCount = 2, PlantingYear = 2, PlantingSeason = "spring", PlantingDayOfMonth = 1
        }, RecordedAt);
        Assert.True(crop.Accepted, string.Join(",", crop.Errors));
        var ledger = crop.Ledger!;
        if (reserved > 0)
        {
            var material = new MaterialReservationLedgerService().Upsert(ledger, f.Before, new MaterialReservationUpsertRequest
            {
                StateHash = f.Before.StateHash, ExpectedLedgerRevision = ledger.Revision, ReservationId = "second-seeds",
                SourceDecisionId = "teacher.crop.second", GoalId = "earn_money", NodeId = "player:123", SlotIndex = 0,
                QualifiedItemId = "(O)745", Quantity = reserved, Purpose = "crop_seed_supply:" + second
            }, RecordedAt);
            Assert.True(material.Accepted, string.Join(",", material.Errors));
            ledger = material.Ledger!;
        }
        if (funded > 0)
        {
            var cash = new CurrencyReservationLedgerService().Upsert(ledger, f.Before, new CurrencyReservationUpsertRequest
            {
                StateHash = f.Before.StateHash, ExpectedLedgerRevision = ledger.Revision,
                ReservationId = second + ":seed-purchase:money", SourceDecisionId = "teacher.crop.second",
                GoalId = "earn_money", CurrencyId = 0, Amount = funded, Purpose = "crop_seed_purchase:" + second
            }, RecordedAt);
            Assert.True(cash.Accepted, string.Join(",", cash.Errors));
            ledger = cash.Ledger!;
        }
        f.Ledger = ledger;
        Fixture.Save(f.LedgerPath, ledger);
        var request = JsonSerializer.Deserialize<MoneyRevenueCropNativeProductionRunPlanRequest>(
            File.ReadAllText(f.RequestPath), JsonOptions)!;
        request.LayoutIntents = [.. request.LayoutIntents, new(second, "Farm", [new(1, 0), new(2, 0)])];
        request.SeedAcquisitionIntents = [.. request.SeedAcquisitionIntents, new(second, "(O)745", "SeedShop", 80)];
        Fixture.Save(f.RequestPath, request);
        using var client = new HttpClient();
        var options = new LiveTrainingOptions { BackendUrl = "http://test", ManifestPath = Path.Combine(f.RuntimePath, "run.json") };
        using var inputs = new OwnerInputs(f);
        using var files = new OwnerFiles(options, client, f.SourcePath, f.LedgerPath, inputs);
        Assert.Equal(2, inputs.Plan.CoveredCommitmentIds.Length);
        var candidate = CropTeacherRunPlanner.Evaluate(inputs.Plan, inputs.Request, f.Before, resourceLedger: ledger);
        Assert.Equal(CropTeacherRunStageKinds.AcquireSeed, candidate.Stage);
        Assert.Equal(Id, candidate.CommitmentId);
        if (!covered)
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                await using var invalid = await files.Open();
            });
            Assert.Contains("crop_teacher_joint_seed_coverage_missing", error.Message);
            Assert.False(File.Exists(Path.Combine(files.OwnerRoot, "owner-intent.json")));
            return;
        }
        await using (var admitted = await files.Open())
            Assert.Equal(f.SourcePath, admitted.CurrentSnapshotPath);
        await using var resumed = await files.Open();
        Assert.Equal(f.LedgerPath, resumed.CurrentLedgerPath);
    }
}
