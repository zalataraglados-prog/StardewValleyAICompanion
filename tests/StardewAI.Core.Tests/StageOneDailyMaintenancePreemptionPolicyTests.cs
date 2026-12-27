using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class StageOneDailyMaintenancePreemptionPolicyTests
{
    [Theory]
    [InlineData("available", "watering_can_missing", false)]
    [InlineData("derived", "watering_can_missing", false)]
    [InlineData("unavailable", "watering_can_missing", true)]
    [InlineData("available", "custom_watering_can_runtime", true)]
    [InlineData("available", null, true)]
    public void OnlyConfirmedToolAbsenceDefersTheOutstandingWatering(
        string status, string? projection, bool preempt)
    {
        var snapshot = Snapshot("""[{"tile_x":1,"tile_y":2,"needs_watering":true}]""", "[]");
        var can = new JsonObject { ["projection_status"] = projection };
        snapshot["state"]!["player"] = new JsonObject
        {
            ["watering_can_state"] = new JsonObject { ["status"] = status, ["value"] = can }
        };
        var decision = StageOneDailyMaintenancePreemptionPolicy.Evaluate(snapshot);
        Assert.Equal(preempt, decision.ShouldPreempt);
        Assert.Equal(1, decision.WateringCandidateCount);
        if (!preempt) Assert.Equal("watering_can_missing", decision.Reason);

        can["projection_status"] = "exact_vanilla_power_zero";
        can["water_left"] = 0;
        Assert.True(StageOneDailyMaintenancePreemptionPolicy.Evaluate(snapshot).ShouldPreempt);
    }

    [Fact]
    public void CurrentLocationWateringObligationPreemptsCollectionTeacher()
    {
        var snapshot = Snapshot(
            currentLocationCrops:
            """[{"tile_x":1,"tile_y":2,"needs_watering":true},{"tile_x":3,"tile_y":4,"needs_watering":false}]""",
            farmCrops: "[]");

        var decision =
            StageOneDailyMaintenancePreemptionPolicy.Evaluate(snapshot);

        Assert.True(decision.ShouldPreempt);
        Assert.Equal(
            StageOneDailyMaintenancePreemptionPolicy.PreemptionReason,
            decision.Reason);
        Assert.Equal(1, decision.WateringCandidateCount);
        Assert.Equal(
            new[] { "farm.maintain_crops" },
            StageOneDailyMaintenancePreemptionPolicy.CandidateOptionIds);
        Assert.Equal(
            "water_crop_tile",
            StageOneDailyMaintenancePreemptionPolicy.CandidateKind);
    }

    [Fact]
    public void FarmSingletonDoesNotReplaceCurrentLocationAuthority()
    {
        var snapshot = Snapshot(
            currentLocationCrops:
            """[{"tile_x":1,"tile_y":2,"needs_watering":false}]""",
            farmCrops:
            """[{"tile_x":9,"tile_y":9,"needs_watering":true}]""");

        var decision =
            StageOneDailyMaintenancePreemptionPolicy.Evaluate(snapshot);

        Assert.False(decision.ShouldPreempt);
        Assert.Equal(0, decision.WateringCandidateCount);
        Assert.Equal(string.Empty, decision.Reason);
    }

    [Fact]
    public void HarvestOnlyStateDoesNotUseWateringPreemption()
    {
        var snapshot = Snapshot(
            currentLocationCrops:
            """[{"tile_x":1,"tile_y":2,"needs_watering":false,"ready_for_harvest":true}]""",
            farmCrops: "[]");

        var decision =
            StageOneDailyMaintenancePreemptionPolicy.Evaluate(snapshot);

        Assert.False(decision.ShouldPreempt);
        Assert.Equal(0, decision.WateringCandidateCount);
    }

    private static JsonObject Snapshot(
        string currentLocationCrops,
        string farmCrops) =>
        JsonNode.Parse(
            $$"""
            {
              "state": {
                "current_location": {
                  "crops": {"value": {{currentLocationCrops}}}
                },
                "farm": {
                  "crops": {"value": {{farmCrops}}}
                }
              }
            }
            """)!.AsObject();
}
