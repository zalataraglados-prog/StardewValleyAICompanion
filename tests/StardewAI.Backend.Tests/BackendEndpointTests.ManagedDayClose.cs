using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static CropTeacherRunStep CloseStep(string stage) =>
        new(stage, 0, "", "FarmHouse", "FarmHouse", "", "", 0, 0, null, "control");

    [Theory]
    [InlineData(CropTeacherRunStageKinds.RouteHome)]
    [InlineData(CropTeacherRunStageKinds.NativeSleep)]
    public async Task ManagedDayCloseUsesTheGlobalCalendarWithoutCompilingAnotherOwnersQueue(string stage)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.RequireNativeSaveBoundary = true;
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildManagedClosePlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<SelectedQueueCandidateLock?> Review(int time, params JsonObject[] excluded)
        {
            var frame = CounterRoute(time);
            app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
            var result = await (Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>)
                method.Invoke(null, [http, options, frame, CloseStep(stage), excluded, false, null, true])!;
            return result?.Lease.CandidateAt(0);
        }

        var choice = await Review(900);
        Assert.NotNull(choice);
        Assert.Equal("economy.sell_items", choice.OptionId);
        Assert.NotNull(choice.ObjectiveContinuation);
        Assert.Null(await Review(900, choice.ObjectiveContinuation));
        Assert.Null(await Review(1600)); // No remaining route fits the counter window.
        Assert.Null(await Review(2400));
    }

    [Fact]
    public void ManagedDayCloseDoesNotReopenCompletedRootsOrOverrideExplicitControl()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost") };
        var options = JointStockOptions(http);
        var step = CloseStep(CropTeacherRunStageKinds.RouteHome);
        bool Review() => CropTeacherRunPlanner.ShouldComposeDailyDispatch(step, false, options);
        Assert.False(Review());
        options.RequireNativeSaveBoundary = true;
        Assert.True(Review());
        var complete = CloseStep(CropTeacherRunStageKinds.Complete);
        Assert.False(CropTeacherRunPlanner.ShouldComposeDailyDispatch(complete, false, options));
        Assert.True(CropTeacherRunPlanner.ShouldComposeDailyDispatch(complete, true, options));
        options.UseManagedCropTeacher = false;
        Assert.False(Review());
        options.UseManagedCropTeacher = true;
        options.ContinueGlobalDailyPlanAfterCropTeacherRun = false;
        Assert.False(Review());
        options.ContinueGlobalDailyPlanAfterCropTeacherRun = true;
        options.RequireStructuredPolicy = true;
        Assert.False(Review());
        options.RequireStructuredPolicy = false;
        options.DailyPlanCandidateOptionIds = ["farm.maintain_crops"];
        Assert.False(Review());
    }
}
