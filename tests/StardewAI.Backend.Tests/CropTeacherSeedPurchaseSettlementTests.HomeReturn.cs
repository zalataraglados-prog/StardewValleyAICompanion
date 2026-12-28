using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void ManagedHomeReturnReviewsOnlyTheLastReachableLeg(bool multiHop, bool available, bool expected)
    {
        using var f = new OwnedRouteFixture(multiHop: multiHop, prepareSource: source =>
            ChangeState(source.Before, "current_location", node =>
            {
                var home = node["home_context"]!["value"]!;
                home["home_available"] = available;
                home["current_location_is_home"] = false;
                home["bed_tile_has_bed"] = true;
                home["bed_tile_x"] = 7;
                home["bed_tile_y"] = 7;
            }));
        var options = f.Runtime.LiveOptions;
        options.UseDailyPlan = options.UseJointDailyCalendar = options.UseManagedCropTeacher = true;
        options.RequireNativeSaveBoundary = options.ContinueGlobalDailyPlanAfterCropTeacherRun = true;
        options.Goal = "grandpa_max_score_year3";
        bool Check(CropTeacherRunStep step, bool returning = true) =>
            InvokeLive<bool>("ShouldReviewManagedClose", step, options, f.Source.Before, returning);

        Assert.True(Check(f.Step, returning: false));
        Assert.True(Check(f.Step with { Stage = CropTeacherRunStageKinds.NativeSleep }));
        Assert.False(Check(f.Step with { Stage = CropTeacherRunStageKinds.Complete }));
        Assert.False(Check(f.Step with { HomeLocationId = "Cabin", TargetLocationId = "Cabin" }));
        Assert.Equal(expected, Check(f.Step));
        options.RequireNativeSaveBoundary = false;
        Assert.False(Check(f.Step));
    }
}
