using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.Testing;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherRuntimeInstallationTests
{
    [Theory]
    [InlineData(5, 600, 8, true, 1)]
    [InlineData(7, 600, 8, true, 2)]
    [InlineData(270, 1850, 8, true, 2)]
    [InlineData(270, 600, 8, true, 8)]
    [InlineData(19, 600, 9, true, 5)]
    [InlineData(270, 600, 9, true, 9)]
    [InlineData(5, 600, 8, false, 8)]
    public void FreshDispatchPricesTheSelectedSitesBeforeSigning(
        int energy, int time, int maximum, bool fresh, int expected)
    {
        // One prepared tile; every additional site costs a hoe use as well as watering.
        using var fixture = new MoneyCropTeacherFixture("474", 9);
        SetPlantingDay(fixture, energy, time);
        using var files = new Files();
        var root = Directory.CreateDirectory(files.Root).FullName;
        var capture = MoneyCropTeacherCaptureFixture.Save(fixture, Path.Combine(root, "capture.json"));
        var output = Path.Combine(root, "dispatch");
        var result = MoneyRevenueCropTeacherDispatchBuilder.Build(capture, output,
            "day-budget", "2026-11-07T00:00:00Z", maximum, limitInitialPlantingDay: fresh);
        var verified = MoneyRevenueCropTeacherDispatchBuilder.ReadVerified(
            Path.Combine(output, "teacher-dispatch-manifest.json"));
        var plan = JsonSerializer.Deserialize<MoneyRevenueCropNativeProductionRunPlan>(
            File.ReadAllText(verified.NativeRunPlanPath), JsonOptions)!;
        Assert.Equal(result.SourceStateHash, plan.SourceStateHash);
        Assert.False(plan.FormalProductTrainingAuthorized);
        Assert.Empty(plan.SeedAcquisitions);
        Assert.Equal(8, plan.MaxQueueItemCount);
        var batches = plan.Days.First().ActionBatches;
        Assert.All(batches, batch => Assert.InRange(batch.Tiles.Length, 1, plan.MaxQueueItemCount));
        foreach (var action in new[] { "executor.plant_seed", "executor.water_crop" })
            Assert.Equal(expected, batches.Where(b => b.OptionId == action).Sum(b => b.Tiles.Length));
        var request = Path.Combine(output, "teacher-request.json");
        var rebuilt = MoneyRevenueCropProductionTeacherDecisionBuilder.Build(request);
        Assert.Equal(expected, Assert.Single(rebuilt.Commitments).TileCount);
    }

    [Fact]
    public void UnaffordableFirstSiteCannotCreateAnInstallationReceipt()
    {
        using var fixture = new MoneyCropTeacherFixture("474", 9);
        SetPlantingDay(fixture, 2, 600);
        using var files = new Files();
        var root = Directory.CreateDirectory(files.Root).FullName;
        var capture = MoneyCropTeacherCaptureFixture.Save(fixture, Path.Combine(root, "capture.json"));
        var output = Path.Combine(root, "dispatch");
        var error = Assert.Throws<InvalidDataException>(() => MoneyRevenueCropTeacherDispatchBuilder.Build(
            capture, output, "unaffordable", "2026-11-07T00:00:00Z", limitInitialPlantingDay: true));
        Assert.Contains("planting-day", error.Message);
        Assert.False(File.Exists(Path.Combine(output, "decision-receipt.json")));
    }

    [Fact]
    public void ExistingSeedPurchaseIsNotRepricedAsOnHandPlanting()
    {
        using var fixture = new MoneyCropTeacherFixture("474", 1);
        SetPlantingDay(fixture, 5, 600);
        var baseline = fixture.Build();
        var original = Assert.Single(baseline.Commitments);
        Assert.True(Assert.Single(baseline.TeacherCandidateEvaluations, row => row.Selected).SeedAcquisitionCost > 0);
        using var files = new Files();
        var root = Directory.CreateDirectory(files.Root).FullName;
        var capture = MoneyCropTeacherCaptureFixture.Save(fixture, Path.Combine(root, "capture.json"));
        var result = MoneyRevenueCropTeacherDispatchBuilder.Build(capture, Path.Combine(root, "dispatch"),
            "acquire", "2026-11-07T00:00:00Z", limitInitialPlantingDay: true);
        var plan = JsonSerializer.Deserialize<MoneyRevenueCropNativeProductionRunPlan>(
            File.ReadAllText(result.NativeRunPlanPath), JsonOptions)!;
        Assert.NotEmpty(plan.SeedAcquisitions);
        Assert.Equal(original.TileCount, plan.Days.First().ActionBatches
            .Where(b => b.OptionId == "executor.plant_seed").Sum(b => b.Tiles.Length));
    }

    private static void SetPlantingDay(MoneyCropTeacherFixture fixture, int energy, int time)
    {
        var source = fixture.SourceSnapshot;
        var layout = JsonSerializer.Deserialize<SnapshotEnvelope>(File.ReadAllText(fixture.LayoutPath), JsonOptions)!;
        foreach (var frame in new[] { source, layout })
        {
            var clock = JsonNode.Parse(frame.State["time"].GetRawText())!;
            clock["time"]!["value"] = time;
            frame.State["time"] = JsonSerializer.SerializeToElement(clock);
            var player = JsonNode.Parse(frame.State["player"].GetRawText())!;
            player["location_id"]!["value"] = "Farm";
            player["energy"]!["value"] = energy;
            frame.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        var locations = JsonNode.Parse(source.State["locations"].GetRawText())!;
        var grid = locations["collision_grid"]!["value"]!;
        grid["location_id"] = "Farm";
        grid["height"] = 3;
        var exits = locations["route_connectors"]!["value"]!;
        exits["location_id"] = "Farm";
        var door = exits["connectors"]![0]!;
        door["tile_x"] = 2;
        door["target_location"] = "BusStop";
        source.State["locations"] = JsonSerializer.SerializeToElement(locations);
        source.StateHash = SnapshotHash.ComputeStateHash(source.State);
        File.WriteAllText(fixture.SnapshotPath, JsonSerializer.Serialize(source, JsonOptions));
        var farm = JsonNode.Parse(layout.State["farm"].GetRawText())!;
        var context = farm["site_preparation_context"]!["value"]!;
        context["hoe_energy_cost_per_single_tile_action"] = 2;
        foreach (var t in context["tiles"]!.AsArray()) t!["hoe_energy_cost"] = 2;
        layout.State["farm"] = JsonSerializer.SerializeToElement(farm);
        layout.StateHash = SnapshotHash.ComputeStateHash(layout.State);
        File.WriteAllText(fixture.LayoutPath, JsonSerializer.Serialize(layout, JsonOptions));
    }
}
